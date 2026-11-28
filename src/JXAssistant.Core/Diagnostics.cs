namespace JXAssistant.Core;

public enum LifecycleEvent { Started, SettingsSaved, Stopped }
public sealed record DatabaseSummary(int SchemaVersion, long EventCount);
public sealed record DeviceInfo(string Name, string Id);
public sealed record SystemSnapshot(string OperatingSystem, string Architecture, string Framework,
    IReadOnlyList<DeviceInfo> CaptureDevices, IReadOnlyList<DeviceInfo> PlaybackDevices, string AudioNotice);

public interface IDiagnosticsRepository
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<DatabaseSummary> GetSummaryAsync(CancellationToken cancellationToken = default);
    Task AppendAsync(LifecycleEvent kind, CancellationToken cancellationToken = default);
    Task PruneAsync(int retentionDays, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public interface ISystemInventory
{
    Task<SystemSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
}