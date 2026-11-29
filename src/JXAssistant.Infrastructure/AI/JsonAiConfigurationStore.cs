using System.Text.Json;
using System.Text.Json.Serialization;
using JXAssistant.Core;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

public sealed class JsonAiConfigurationStore(DataPaths paths) : IAiConfigurationStore, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string path = Path.Combine(paths.Root, "ai-settings.json");
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 8, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter<AiProtocol>() }
    };

    public async Task<AiConfigurationLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path)) return new(new AiConfiguration());
            try
            {
                if (new FileInfo(path).Length > 65536) throw new InvalidDataException();
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
                var configuration = await JsonSerializer.DeserializeAsync<AiConfiguration>(stream, Options, cancellationToken)
                    ?? throw new InvalidDataException();
                configuration.Validate();
                return new(configuration);
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidDataException)
            {
                File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
                return new(new AiConfiguration(), "Invalid AI configuration was preserved separately. Sending remains disabled; review and save a valid configuration.");
            }
        }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(AiConfiguration configuration, CancellationToken cancellationToken = default)
    {
        configuration.Validate();
        await gate.WaitAsync(cancellationToken);
        string? temporary = null;
        try
        {
            Directory.CreateDirectory(paths.Root);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, configuration, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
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
