using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using JXAssistant.Core.Automation;

namespace JXAssistant.AutomationHost;

internal sealed class UiWorker(int ownerProcessId)
{
    private readonly Stopwatch budget = Stopwatch.StartNew();
    private static readonly TreeWalker Walker = TreeWalker.ControlViewWalker;
    private void Deadline() { if (budget.Elapsed > TimeSpan.FromSeconds(8)) throw new UiException(UiFailure.Unavailable); }
    public ImmutableArray<UiWindow> FindWindows(string processName)
    {
        if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) processName = processName[..^4];
        if (!UiRules.ValidText(processName, 128) || string.IsNullOrWhiteSpace(processName) || processName.Any(character => !(char.IsLetterOrDigit(character) || character is '.' or '_' or '-' or ' '))) throw new UiException(UiFailure.InvalidRequest);
        var windows = ImmutableArray.CreateBuilder<UiWindow>(); var inspected = 0;
        EnumWindows((window, _) =>
        {
            if (++inspected > 2048 || windows.Count >= 32 || budget.Elapsed > TimeSpan.FromSeconds(6)) return false;
            try
            {
                if (!IsWindowVisible(window) || GetAncestor(window, 2) != window || window == GetShellWindow() || window == GetDesktopWindow()) return true;
                var thread = GetWindowThreadProcessId(window, out var processId);
                if (processId == 0 || processId == ownerProcessId || processId == Environment.ProcessId || thread == 0) return true;
                using var process = Process.GetProcessById((int)processId);
                if (!process.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase) || process.SessionId != Process.GetCurrentProcess().SessionId) return true;
                if (DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) < 0 || cloaked != 0 || !DefaultDesktop(thread)) return true;
                var title = Caption(window); if (string.IsNullOrWhiteSpace(title)) return true;
                windows.Add(new(window, process.Id, process.StartTime.ToUniversalTime().Ticks, thread, UiRules.Label(title), UiRules.Hash(title), process.ProcessName));
            }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            return true;
        }, 0);
        return windows.ToImmutable();
    }
    private void VerifyWindow(UiWindow window)
    {
        UiRules.Validate(window); Deadline(); var handle = (nint)window.Handle;
        var thread = GetWindowThreadProcessId(handle, out var processId);
        if (!IsWindow(handle) || !IsWindowVisible(handle) || GetAncestor(handle, 2) != handle || processId != window.ProcessId || thread != window.ThreadId
            || processId == ownerProcessId || processId == Environment.ProcessId || !DefaultDesktop(thread)) throw new UiException(UiFailure.TargetChanged);
        using var process = Process.GetProcessById(window.ProcessId);
        if (process.StartTime.ToUniversalTime().Ticks != window.StartedUtcTicks || process.SessionId != Process.GetCurrentProcess().SessionId
            || !process.ProcessName.Equals(window.ProcessName, StringComparison.Ordinal) || UiRules.Hash(Caption(handle)) != window.TitleHash) throw new UiException(UiFailure.TargetChanged);
    }
    private static string Caption(nint window)
    {
        var length = GetWindowTextLengthW(window); if (length > 1024) throw new UiException(UiFailure.Limit);
        var text = new StringBuilder(length + 1); GetWindowTextW(window, text, text.Capacity); return text.ToString();
    }
    private static bool DefaultDesktop(uint thread)
    {
        var desktop = GetThreadDesktop(thread); if (desktop == 0) return false;
        var text = new StringBuilder(64);
        return GetUserObjectInformationW(desktop, 2, text, text.Capacity * 2, out _) && text.ToString().Equals("Default", StringComparison.OrdinalIgnoreCase);
    }
    private static string StringProperty(AutomationElement element, AutomationProperty property, int maximum)
    {
        var value = element.GetCurrentPropertyValue(property);
        if (value is not string text || text.Length > maximum || text.Contains('\0')) throw new UiException(UiFailure.Unsupported);
        return text;
    }
    private static bool BooleanProperty(AutomationElement element, AutomationProperty property) => element.GetCurrentPropertyValue(property, true) is true;
    private static bool Safe(AutomationElement element) => element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty) is false;
    private UiElement Describe(AutomationElement element, UiWindow window)
    {
        Deadline(); if (!Safe(element)) throw new UiException(UiFailure.SensitiveElement);
        if (element.GetCurrentPropertyValue(AutomationElement.ProcessIdProperty, true) is not int process || process != window.ProcessId) throw new UiException(UiFailure.Unsupported);
        var runtime = element.GetRuntimeId(); if (runtime is null || runtime.Length is < 2 or > 32) throw new UiException(UiFailure.Unsupported);
        var name = StringProperty(element, AutomationElement.NameProperty, 512); var automationId = StringProperty(element, AutomationElement.AutomationIdProperty, 256);
        if (element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, true) is not ControlType type) throw new UiException(UiFailure.Unsupported);
        var enabled = BooleanProperty(element, AutomationElement.IsEnabledProperty); var visible = !BooleanProperty(element, AutomationElement.IsOffscreenProperty);
        return new(window.Key, runtime.ToImmutableArray(), type.Id, UiRules.Label(name), UiRules.Hash(name), UiRules.Label(automationId, 128), UiRules.Hash(automationId), false, enabled,
            enabled && visible && type == ControlType.Edit && BooleanProperty(element, AutomationElement.IsValuePatternAvailableProperty),
            enabled && visible && BooleanProperty(element, AutomationElement.IsInvokePatternAvailableProperty));
    }
    private IEnumerable<AutomationElement> Walk(UiWindow window, Action<bool>? truncation = null)
    {
        var root = AutomationElement.FromHandle((nint)window.Handle); var stack = new Stack<(AutomationElement Element, int Depth)>(); stack.Push((root, 0)); var seen = 0;
        while (stack.Count > 0)
        {
            Deadline(); if (seen++ >= UiRules.MaximumElements) { truncation?.Invoke(true); yield break; }
            var (element, depth) = stack.Pop(); if (!Safe(element)) continue;
            yield return element;
            if (depth >= 8) { if (Walker.GetFirstChild(element) is not null) truncation?.Invoke(true); continue; }
            var children = new List<AutomationElement>(); var child = Walker.GetFirstChild(element);
            while (child is not null)
            {
                Deadline(); if (children.Count + seen + stack.Count >= UiRules.MaximumElements) { truncation?.Invoke(true); break; }
                children.Add(child); child = Walker.GetNextSibling(child);
            }
            for (var index = children.Count - 1; index >= 0; index--) stack.Push((children[index], depth + 1));
        }
    }
    public UiTree Inspect(UiWindow window)
    {
        VerifyWindow(window); var nodes = ImmutableArray.CreateBuilder<UiElement>(); var truncated = false;
        foreach (var element in Walk(window, value => truncated |= value))
        {
            try { nodes.Add(Describe(element, window)); }
            catch (UiException) { }
        }
        VerifyWindow(window); return new(window, nodes.ToImmutable(), truncated);
    }
    private AutomationElement Resolve(UiWindow window, UiElement reference, bool compareName = true)
    {
        UiRules.Validate(reference, window);
        foreach (var element in Walk(window))
        {
            var runtime = element.GetRuntimeId(); if (runtime is null || !runtime.SequenceEqual(reference.RuntimeId)) continue;
            var current = Describe(element, window);
            if (current.ControlType != reference.ControlType || current.AutomationIdHash != reference.AutomationIdHash || (compareName && current.NameHash != reference.NameHash)
                || current.IsPassword || !current.IsEnabled) throw new UiException(UiFailure.TargetChanged);
            if (BooleanProperty(element, AutomationElement.IsOffscreenProperty)) throw new UiException(UiFailure.Unavailable);
            return element;
        }
        throw new UiException(UiFailure.TargetChanged);
    }
    private static ValuePattern Editable(AutomationElement element)
    {
        if (!Safe(element)) throw new UiException(UiFailure.SensitiveElement);
        if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out var raw) || raw is not ValuePattern value || value.Current.IsReadOnly) throw new UiException(UiFailure.Unsupported);
        return value;
    }
    private static string ValueHash(ValuePattern value)
    { var text = value.Current.Value; if (text.Length > 4096) throw new UiException(UiFailure.Limit); return UiRules.Hash(text); }
    public ImmutableArray<UiStepState> Prepare(UiWindow window, UiPlan plan)
    {
        UiRules.Validate(plan, window); VerifyWindow(window); var states = ImmutableArray.CreateBuilder<UiStepState>();
        foreach (var step in plan.Steps)
        {
            var target = Resolve(window, step.Target);
            if (step.Kind == UiActionKind.SetValue) states.Add(new(ValueHash(Editable(target)), ""));
            else
            {
                if (!target.TryGetCurrentPattern(InvokePattern.Pattern, out _)) throw new UiException(UiFailure.Unsupported);
                var check = Resolve(window, step.Check!, false); states.Add(new("", UiRules.Hash(StringProperty(check, AutomationElement.NameProperty, 4096))));
            }
        }
        VerifyWindow(window); return states.ToImmutable();
    }
    public UiOutcome Execute(UiWindow window, UiPreparedStep prepared)
    {
        var dispatched = false;
        try
        {
            UiRules.Validate(new UiPlan("Approved step", [prepared.Draft]), window); VerifyWindow(window); var step = prepared.Draft; var target = Resolve(window, step.Target);
            if (step.Kind == UiActionKind.SetValue)
            {
                var value = Editable(target); if (!UiRules.IsHash(prepared.BeforeValueHash) || ValueHash(value) != prepared.BeforeValueHash) throw new UiException(UiFailure.StateChanged);
                Deadline(); VerifyWindow(window); dispatched = true; value.SetValue(step.Value);
                var expected = UiRules.Hash(step.Value); var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromSeconds(2))
                { VerifyWindow(window); if (ValueHash(Editable(Resolve(window, step.Target))) == expected) return new(UiOutcomeKind.Verified, "Exact value readback verified in the approved control."); Thread.Sleep(80); }
            }
            else
            {
                var check = Resolve(window, step.Check!, false);
                if (!UiRules.IsHash(prepared.BeforeCheckNameHash) || UiRules.Hash(StringProperty(check, AutomationElement.NameProperty, 4096)) != prepared.BeforeCheckNameHash) throw new UiException(UiFailure.StateChanged);
                if (!target.TryGetCurrentPattern(InvokePattern.Pattern, out var raw) || raw is not InvokePattern invoke) throw new UiException(UiFailure.Unsupported);
                Deadline(); VerifyWindow(window); dispatched = true; invoke.Invoke(); var expected = UiRules.Hash(step.ExpectedName); var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromSeconds(2))
                { VerifyWindow(window); if (UiRules.Hash(StringProperty(Resolve(window, step.Check!, false), AutomationElement.NameProperty, 4096)) == expected) return new(UiOutcomeKind.Verified, "Invocation returned and the explicitly approved exact control-name postcondition was observed. This is not proof of unrelated/external effects."); Thread.Sleep(80); }
            }
            return new(UiOutcomeKind.Unverified, "An action was dispatched but its exact postcondition was not verified. No retry or later step is permitted.");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return dispatched ? new(UiOutcomeKind.Unverified, "The action may have taken effect but could not be verified. No retry or later step is permitted.")
                : new(UiOutcomeKind.Rejected, error is UiException failure ? UiRules.Explain(failure.Failure) : "The target/precondition could not be verified before dispatch. No action was sent.");
        }
    }
    private delegate bool WindowVisitor(nint window, nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor visitor, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder text, int maximum);
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformationW(nint handle, int field, StringBuilder text, int maximum, out int needed);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
