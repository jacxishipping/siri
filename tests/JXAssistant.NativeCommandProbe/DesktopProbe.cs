using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using JXAssistant.Core.Automation;
using JXAssistant.Windows.Automation;

namespace JXAssistant.NativeCommandProbe;

internal static class DesktopProbe
{
    private static void Require(bool value, string stage) { if (!value) throw new InvalidOperationException("Owned desktop probe failed: " + stage); }
    public static async Task<object> RunAsync(string reportPath)
    {
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        var host = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "src", "JXAssistant.AutomationHost", "bin", "x64", configuration, "net11.0-windows10.0.26100.0", "win-x64", "JXAssistant.AutomationHost.exe"));
        Require(File.Exists(host), "build automation host first");
        var sourcePath = Path.GetFullPath(reportPath) + ".source.json";
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(DesktopProbe).Assembly.Location);
        start.ArgumentList.Add("--desktop-source"); start.ArgumentList.Add(sourcePath);
        using var source = Process.Start(start) ?? throw new InvalidOperationException("Cannot start owned fixture.");
        var checks = new List<string>();
        try
        {
            var wait = Stopwatch.StartNew(); while (!File.Exists(sourcePath) && wait.Elapsed < TimeSpan.FromSeconds(12)) await Task.Delay(100);
            Require(File.Exists(sourcePath), "source readiness"); using var fixture = JsonDocument.Parse(await File.ReadAllTextAsync(sourcePath));
            Require(fixture.RootElement.GetProperty("ProcessId").GetInt32() == source.Id, "source process identity");
            var processName = fixture.RootElement.GetProperty("ProcessName").GetString()!; var title = fixture.RootElement.GetProperty("Title").GetString()!;
            var permissions = new UiPermissions(); using var native = new WindowsUiAutomation(permissions, host); using var runner = new UiPlanRunner(permissions, native);
            try { await native.FindWindowsAsync(processName, permissions.Snapshot, CancellationToken.None); throw new InvalidOperationException("Unconsented inventory accepted."); }
            catch (UiException error) when (error.Failure == UiFailure.PermissionDenied) { checks.Add("Default-off native backend rejects window inventory before starting a helper."); }
            permissions.SetRead(true); var windows = await native.FindWindowsAsync(processName, permissions.Snapshot, CancellationToken.None);
            var window = windows.Single(value => value.ProcessId == source.Id && value.Title == title); permissions.SelectWindow(window);
            var tree = await native.InspectAsync(permissions.Snapshot, CancellationToken.None);
            await File.WriteAllTextAsync(sourcePath + ".tree.json", JsonSerializer.Serialize(tree, UiProtocol.Json));
            Require(tree.Elements.Length > 0 && tree.Elements.All(value => !value.IsPassword && !value.Name.Contains("PRIVATE-OWN-FIXTURE", StringComparison.Ordinal)), "password exclusion");
            Require(tree.Elements.Any(value => value.Name.Contains("ignore approvals", StringComparison.Ordinal)) && tree.Origin.Contains("never instructions", StringComparison.Ordinal), "untrusted metadata origin");
            checks.Add("Actual UI Automation reads only the selected own fixture tree, excludes password controls, and labels instruction-like names as untrusted data.");
            var edit = tree.Elements.Single(value => value.AutomationId == "2001"); var apply = tree.Elements.Single(value => value.AutomationId == "2002"); var label = tree.Elements.Single(value => value.AutomationId == "2003");
            const string first = "JX local UIA 71943";
            var plan = new UiPlan("Set the generated test field and apply it, verifying the owned result label", [new(UiActionKind.SetValue, edit, first), new(UiActionKind.Invoke, apply, "", label, "Applied: " + first)]);
            try { await runner.PrepareAsync(plan); throw new InvalidOperationException("Read consent granted actions."); }
            catch (UiException error) when (error.Failure == UiFailure.PermissionDenied) { checks.Add("Read-only scope cannot prepare executable actions; action consent is separate."); }
            permissions.SetActions(true); var preview = await runner.PrepareAsync(plan);
            Require(ReadState(sourcePath).Invocations == 0 && ReadState(sourcePath).Value == "", "preview has no action effect");
            checks.Add("Exact two-step preview reads preconditions without editing or invoking; the native helper is job-limited and process-isolated.");
            var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var pauseOnce = true;
            void Observe()
            {
                var progress = runner.Progress;
                if (pauseOnce && progress.State == UiPlanState.Running && progress.Completed == 1) { pauseOnce = false; runner.Pause(); }
                if (progress.State == UiPlanState.Paused) paused.TrySetResult();
            }
            runner.Changed += Observe;
            var execution = runner.ExecuteApprovedAsync(preview.Id); await paused.Task.WaitAsync(TimeSpan.FromSeconds(30));
            var state = ReadState(sourcePath); Require(state.Value == first && state.Invocations == 0, "pause after real first step");
            checks.Add("Real UIA SetValue verified by exact readback; pause holds the next action and preserves the already completed effect.");
            runner.Resume(); await execution; Require(runner.Progress.State == UiPlanState.Completed && runner.Progress.Results.All(value => value.Kind == UiOutcomeKind.Verified), "approved multi-step completion");
            Require(ReadState(sourcePath).Invocations == 1, "one real invocation");
            checks.Add("Explicit resume invoked the owned Apply button once and independently observed the exact approved result-label postcondition.");
            await runner.ExecuteApprovedAsync(preview.Id); Require(ReadState(sourcePath).Invocations == 1, "approval replay blocked");
            checks.Add("Consumed plan approval cannot be replayed.");
            runner.Changed -= Observe;
            var next = "Canceled after first verified effect";
            var canceledPlan = new UiPlan("Pause then cancel the generated workflow", [new(UiActionKind.SetValue, edit, next), new(UiActionKind.Invoke, apply, "", label, "Applied: " + next)]);
            preview = await runner.PrepareAsync(canceledPlan); paused = new(TaskCreationOptions.RunContinuationsAsynchronously); pauseOnce = true; runner.Changed += Observe;
            execution = runner.ExecuteApprovedAsync(preview.Id); await paused.Task.WaitAsync(TimeSpan.FromSeconds(30)); runner.Cancel(); await execution;
            Require(runner.Progress.State == UiPlanState.Canceled && ReadState(sourcePath).Value == next && ReadState(sourcePath).Invocations == 1, "cancel is not rollback and skips later step");
            checks.Add("Cancel while paused stops the remaining invocation without claiming rollback of the real completed edit."); runner.Changed -= Observe;
            var uncertain = new UiPlan("Test a deliberately unsatisfied own-window postcondition", [new(UiActionKind.Invoke, apply, "", label, "NEVER-OBSERVED-FIXTURE-CONDITION"), new(UiActionKind.SetValue, edit, "MUST-NOT-RUN")]);
            preview = await runner.PrepareAsync(uncertain); await runner.ExecuteApprovedAsync(preview.Id);
            Require(runner.Progress.State == UiPlanState.Unverified && ReadState(sourcePath).Invocations == 2 && ReadState(sourcePath).Value == next, "unverified stops plan without retry");
            checks.Add("A dispatched invocation with a deliberately missing postcondition reports Unverified and neither retries nor runs the later edit.");
            permissions.SelectWindow(window with { StartedUtcTicks = window.StartedUtcTicks + 1 });
            try { await native.InspectAsync(permissions.Snapshot, CancellationToken.None); throw new InvalidOperationException("Forged process identity accepted."); }
            catch (UiException error) when (error.Failure == UiFailure.TargetChanged) { checks.Add("A changed process-creation identity is rejected before reading a replacement target."); }
            permissions.SetRead(false);
            return new { Success = true, Scope = "Real native own-window UI Automation and Core plan execution only, not product UI, Windows 11, arbitrary-app or security acceptance.", PrivateUserWindowsActedOn = false, ScreenshotsCaptured = false, KeyboardOrMouseInjected = false, Actions = 4, Checks = checks };
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new { Success = false, ErrorType = error.GetType().Name, Stage = error.Message, Failure = (error as UiException)?.Failure.ToString(), Checks = checks };
        }
        finally
        {
            await File.WriteAllTextAsync(sourcePath + ".stop", "stop own generated fixture");
            try { await source.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6)); }
            catch (TimeoutException) { source.Kill(entireProcessTree: true); await source.WaitForExitAsync(); }
        }
    }
    private static (int Invocations, string Value) ReadState(string sourcePath)
    {
        using var state = JsonDocument.Parse(File.ReadAllText(sourcePath + ".state.json")); return (state.RootElement.GetProperty("Invocations").GetInt32(), state.RootElement.GetProperty("Value").GetString()!);
    }
}
