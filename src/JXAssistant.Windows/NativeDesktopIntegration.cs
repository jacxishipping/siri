using System.ComponentModel;
using System.Runtime.InteropServices;

namespace JXAssistant.Windows;

public sealed record DesktopIntegrationStatus(bool TrayAvailable, bool ShortcutAvailable, string Notice);

public sealed class NativeDesktopIntegration : IDisposable
{
    private const uint TrayMessage = 0x8001;
    private const int HotkeyId = 0x4A58;
    private readonly WindowProcedure procedure;
    private readonly string className = "JXAssistant.Notification." + Guid.NewGuid().ToString("N");
    private readonly nint module;
    private readonly nint icon;
    private readonly bool ownsIcon;
    private readonly uint taskbarCreated;
    private nint handle;
    private bool wantTray;
    private bool iconPresent;
    private bool shortcutRegistered;
    public bool IconPresent => iconPresent;
    public event Action? ActivateRequested;
    public event Action? ExitRequested;
    public event Action? StatusChanged;

    public NativeDesktopIntegration(string iconPath)
    {
        procedure = ProcessMessage;
        module = GetModuleHandleW(null);
        icon = LoadImageW(0, iconPath, 1, 32, 32, 0x10);
        ownsIcon = icon != 0;
        if (icon == 0) icon = LoadIconW(0, new nint(32512));
        var windowClass = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(), Instance = module,
            Procedure = procedure, ClassName = className
        };
        if (RegisterClassExW(ref windowClass) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        handle = CreateWindowExW(0, className, "JX Assistant notifications", 0, 0, 0, 0, 0, 0, 0, module, 0);
        if (handle == 0)
        {
            UnregisterClassW(className, module);
            if (ownsIcon) DestroyIcon(icon);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    }

    public DesktopIntegrationStatus Apply(bool enableTray, bool enableShortcut)
    {
        wantTray = enableTray;
        if (!enableTray && iconPresent)
        {
            var data = IconData();
            Shell_NotifyIconW(2, ref data);
            iconPresent = false;
        }
        if (enableTray && !iconPresent) AddIcon();
        if (!enableShortcut && shortcutRegistered)
        {
            UnregisterHotKey(handle, HotkeyId);
            shortcutRegistered = false;
        }
        if (enableShortcut && !shortcutRegistered)
            shortcutRegistered = RegisterHotKey(handle, HotkeyId, 0x4003, 0x4A);
        var notices = new List<string>();
        if (enableTray && !iconPresent) notices.Add("Windows did not add the notification icon. Closing will exit rather than hide.");
        if (enableShortcut && !shortcutRegistered) notices.Add("Ctrl+Alt+J could not be registered; another app may own it.");
        if (notices.Count == 0) notices.Add("Requested native integrations are active. Disabled integrations are unregistered.");
        return new(iconPresent, shortcutRegistered, string.Join(" ", notices));
    }

    private NotifyIconData IconData() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(), Window = handle, Id = 1,
        Flags = 1 | 2 | 4, CallbackMessage = TrayMessage, Icon = icon,
        Tip = "JX Assistant — native foundation", Info = "", InfoTitle = ""
    };

    private void AddIcon()
    {
        var data = IconData();
        iconPresent = Shell_NotifyIconW(0, ref data);
        if (iconPresent)
        {
            data.TimeoutOrVersion = 4;
            Shell_NotifyIconW(4, ref data);
        }
    }

    private nint ProcessMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        try
        {
            if (message == taskbarCreated && taskbarCreated != 0)
            {
                iconPresent = false;
                if (wantTray) AddIcon();
                StatusChanged?.Invoke();
                return 0;
            }
            if (message == 0x0312 && (int)wParam == HotkeyId) { ActivateRequested?.Invoke(); return 0; }
            if (message == TrayMessage)
            {
                var action = (uint)((long)lParam & 0xFFFF);
                if (action is 0x0202 or 0x0203 or 0x0400 or 0x0401) ActivateRequested?.Invoke();
                if (action is 0x0205 or 0x007B) ShowMenu();
                return 0;
            }
        }
        catch { return 0; }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            AppendMenuW(menu, 0, 1, "Open JX Assistant");
            AppendMenuW(menu, 0, 2, "Exit");
            GetCursorPos(out var position);
            SetForegroundWindow(handle);
            var selected = TrackPopupMenuEx(menu, 0x0102, position.X, position.Y, handle, 0);
            PostMessageW(handle, 0, 0, 0);
            if (selected == 1) ActivateRequested?.Invoke();
            if (selected == 2) ExitRequested?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (handle == 0) return;
        Apply(false, false);
        DestroyWindow(handle);
        handle = 0;
        UnregisterClassW(className, module);
        if (ownsIcon) DestroyIcon(icon);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public WindowProcedure Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClassW(string className, nint instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint extendedStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProcW(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint LoadIconW(nint instance, nint name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyIcon(nint value);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}