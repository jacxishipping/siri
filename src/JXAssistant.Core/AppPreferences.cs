namespace JXAssistant.Core;

public enum AppTheme { System, Light, Dark }

public sealed record AppPreferences
{
    public AppTheme Theme { get; init; } = AppTheme.System;
    public bool TrayEnabled { get; init; } = true;
    public bool CloseToTray { get; init; }
    public bool ShortcutEnabled { get; init; }
    public bool DiagnosticHistoryEnabled { get; init; }
    public int RetentionDays { get; init; } = 14;

    public void Validate()
    {
        if (!Enum.IsDefined(Theme)) throw new ArgumentOutOfRangeException(nameof(Theme));
        if (CloseToTray && !TrayEnabled) throw new ArgumentException("Close-to-tray requires the notification icon.");
        if (RetentionDays is < 1 or > 90) throw new ArgumentOutOfRangeException(nameof(RetentionDays), "Retention must be between 1 and 90 days.");
    }
}

public sealed record SettingsLoadResult(AppPreferences Preferences, string? RecoveryNotice = null);

public interface ISettingsStore
{
    Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppPreferences preferences, CancellationToken cancellationToken = default);
}