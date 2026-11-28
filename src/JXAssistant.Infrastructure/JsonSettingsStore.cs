using System.Text.Json;
using System.Text.Json.Serialization;
using JXAssistant.Core;

namespace JXAssistant.Infrastructure;

public sealed class JsonSettingsStore(DataPaths paths) : ISettingsStore, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<AppTheme>(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(paths.Root);
            if (!File.Exists(paths.Settings)) return new(new());
            try
            {
                await using var stream = File.OpenRead(paths.Settings);
                if (stream.Length > 65536) throw new JsonException("Configuration exceeds size limit.");
                var preferences = await JsonSerializer.DeserializeAsync<AppPreferences>(stream, Options, cancellationToken)
                    ?? throw new JsonException("Empty configuration.");
                preferences.Validate();
                return new(preferences);
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException)
            {
                var backup = paths.Settings + "." + Guid.NewGuid().ToString("N") + ".corrupt";
                File.Move(paths.Settings, backup);
                return new(new(), "Invalid preferences were preserved in a .corrupt backup. Defaults are active; save to create new preferences.");
            }
        }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(AppPreferences preferences, CancellationToken cancellationToken = default)
    {
        preferences.Validate();
        await gate.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(paths.Root);
            temporary = paths.Settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, preferences, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(paths.Settings)) File.Replace(temporary, paths.Settings, null);
            else File.Move(temporary, paths.Settings);
            temporary = null;
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();
}