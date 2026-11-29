using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core;
using Microsoft.Extensions.Logging;

namespace JXAssistant.App.ViewModels;

public sealed class AssistantViewModel(ISettingsStore settings, IDiagnosticsRepository database,
    ISystemInventory inventory, DataPaths paths, ILogger<AssistantViewModel> logger) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<AppPreferences>? PreferencesApplied;
    public AppPreferences ActivePreferences { get; private set; } = new();
    public bool StartupSucceeded { get; private set; }
    private TaskCompletionSource idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task WhenIdle => IsBusy ? idle.Task : Task.CompletedTask;
    private bool isBusy;
    private string status = "Starting native services…";
    private string notice = "";
    private string operatingSystem = "Reading Windows information…";
    private string runtime = "";
    private string captureDevices = "Not enumerated";
    private string playbackDevices = "Not enumerated";
    private string audioNotice = "No microphone is recording.";
    private string databaseStatus = "Not initialized";
    private string integrationStatus = "Native integrations not initialized";
    private int themeIndex;
    private bool trayEnabled = true;
    private bool closeToTray;
    private bool shortcutEnabled;
    private bool diagnosticHistoryEnabled;
    private double retentionDays = 14;
    public bool IsBusy { get => isBusy; private set { if (value) idle = new(TaskCreationOptions.RunContinuationsAsynchronously); Set(ref isBusy, value); if (!value) idle.TrySetResult(); Changed(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    public string Status { get => status; private set => Set(ref status, value); }
    public string Notice { get => notice; private set { Set(ref notice, value); Changed(nameof(HasNotice)); } }
    public bool HasNotice => !string.IsNullOrEmpty(Notice);
    public string OperatingSystem { get => operatingSystem; private set => Set(ref operatingSystem, value); }
    public string Runtime { get => runtime; private set => Set(ref runtime, value); }
    public string CaptureDevices { get => captureDevices; private set => Set(ref captureDevices, value); }
    public string PlaybackDevices { get => playbackDevices; private set => Set(ref playbackDevices, value); }
    public string AudioNotice { get => audioNotice; private set => Set(ref audioNotice, value); }
    public string DatabaseStatus { get => databaseStatus; private set => Set(ref databaseStatus, value); }
    public string IntegrationStatus { get => integrationStatus; set => Set(ref integrationStatus, value); }
    public string DataDirectory => paths.Root;
    public string LogDirectory => paths.Logs;
    public int ThemeIndex { get => themeIndex; set => Set(ref themeIndex, value); }
    public bool TrayEnabled
    {
        get => trayEnabled;
        set { Set(ref trayEnabled, value); if (!value) CloseToTray = false; }
    }
    public bool CloseToTray { get => closeToTray; set => Set(ref closeToTray, value); }
    public bool ShortcutEnabled { get => shortcutEnabled; set => Set(ref shortcutEnabled, value); }
    public bool DiagnosticHistoryEnabled { get => diagnosticHistoryEnabled; set => Set(ref diagnosticHistoryEnabled, value); }
    public double RetentionDays { get => retentionDays; set => Set(ref retentionDays, value); }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var loaded = await settings.LoadAsync(cancellationToken);
            ActivePreferences = loaded.Preferences;
            PopulatePreferences();
            await database.InitializeAsync(cancellationToken);
            await database.PruneAsync(ActivePreferences.RetentionDays, cancellationToken);
            if (ActivePreferences.DiagnosticHistoryEnabled) await database.AppendAsync(LifecycleEvent.Started, cancellationToken);
            PreferencesApplied?.Invoke(ActivePreferences);
            await RefreshCoreAsync(cancellationToken);
            StartupSucceeded = true;
            Status = "Native foundation ready";
            Notice = loaded.RecoveryNotice ?? "";
            logger.LogInformation(new EventId(100), "Application started.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogError(new EventId(200), exception, "Initialization failed.");
            Status = "Initialization needs attention";
            Notice = SafeError(exception);
        }
        finally { IsBusy = false; }
    }

    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (!double.IsFinite(RetentionDays) || RetentionDays != Math.Truncate(RetentionDays))
                throw new ArgumentException("Retention must be a whole number.");
            var preferences = new AppPreferences
            {
                Theme = (AppTheme)ThemeIndex, TrayEnabled = TrayEnabled, CloseToTray = CloseToTray,
                ShortcutEnabled = ShortcutEnabled, DiagnosticHistoryEnabled = DiagnosticHistoryEnabled,
                RetentionDays = checked((int)RetentionDays)
            };
            preferences.Validate();
            await settings.SaveAsync(preferences, cancellationToken);
            ActivePreferences = preferences;
            PreferencesApplied?.Invoke(preferences);
            await database.PruneAsync(preferences.RetentionDays, cancellationToken);
            if (preferences.DiagnosticHistoryEnabled) await database.AppendAsync(LifecycleEvent.SettingsSaved, cancellationToken);
            await RefreshDatabaseAsync(cancellationToken);
            Notice = "Preferences saved locally. Native registration results are shown below. Disabling diagnostic history stops new diagnostic records; use Clear diagnostic history to remove existing diagnostic records. Personal memory and chat history have separate controls.";
            logger.LogInformation(new EventId(101), "Preferences saved.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { logger.LogError(new EventId(201), exception, "Save failed."); Notice = SafeError(exception); }
        finally { IsBusy = false; }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await RefreshCoreAsync(cancellationToken); Notice = "Local diagnostics refreshed. No recording or network access was used."; }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { logger.LogError(new EventId(201), exception, "Refresh failed."); Notice = SafeError(exception); }
        finally { IsBusy = false; }
    }

    public async Task ClearHistoryAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await database.ClearAsync(cancellationToken);
            await RefreshDatabaseAsync(cancellationToken);
            Notice = "Diagnostic history cleared. Personal memory, opted-in conversation history and exported files were not changed; use Memory & history for those local records.";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        { logger.LogError(new EventId(201), exception, "Clear failed."); Notice = SafeError(exception); }
        finally { IsBusy = false; }
    }

    private void PopulatePreferences()
    {
        ThemeIndex = (int)ActivePreferences.Theme;
        TrayEnabled = ActivePreferences.TrayEnabled;
        CloseToTray = ActivePreferences.CloseToTray;
        ShortcutEnabled = ActivePreferences.ShortcutEnabled;
        DiagnosticHistoryEnabled = ActivePreferences.DiagnosticHistoryEnabled;
        RetentionDays = ActivePreferences.RetentionDays;
    }

    private async Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        await RefreshDatabaseAsync(cancellationToken);
        var snapshot = await inventory.GetSnapshotAsync(cancellationToken);
        OperatingSystem = snapshot.OperatingSystem;
        Runtime = snapshot.Architecture + " · " + snapshot.Framework;
        CaptureDevices = snapshot.CaptureDevices.Count == 0 ? "No capture endpoint found" : string.Join("\n", snapshot.CaptureDevices.Select(device => device.Name));
        PlaybackDevices = snapshot.PlaybackDevices.Count == 0 ? "No playback endpoint found" : string.Join("\n", snapshot.PlaybackDevices.Select(device => device.Name));
        AudioNotice = snapshot.AudioNotice;
    }

    private async Task RefreshDatabaseAsync(CancellationToken cancellationToken)
    {
        var summary = await database.GetSummaryAsync(cancellationToken);
        DatabaseStatus = $"SQLite schema {summary.SchemaVersion} · {summary.EventCount} diagnostic events";
    }

    private static string SafeError(Exception exception) => exception switch
    {
        OperationCanceledException => "The operation was canceled or timed out. No completion is claimed.",
        UnauthorizedAccessException => "Windows denied access to local app data. Check folder permissions; no elevation was requested.",
        IOException => "Local storage could not be read or written. Check disk space and file access, then retry.",
        ArgumentException or OverflowException => "A preference is invalid. Use a supported theme, whole retention days from 1 to 90, and enable the tray before close-to-tray.",
        _ => "A native service could not finish. Check local diagnostics and the documented limitations; no successful operation is claimed."
    };

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }
    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
}