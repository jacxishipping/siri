using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class AiConfigurationStoreTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    [Fact] public async Task DefaultConfigurationIsDisabledAndDoesNotCreateFiles()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        Assert.False((await store.LoadAsync()).Configuration.Enabled);
        Assert.False(File.Exists(Path.Combine(workspace.Paths.Root, "ai-settings.json")));
    }
    [Fact] public async Task ConfigurationRoundTripsWithoutSecretProperties()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        var configuration = AiTestSupport.Configuration with { MaxRetries = 2, IncludeTemperature = true, Streaming = false };
        await store.SaveAsync(configuration);
        Assert.Equal(configuration, (await store.LoadAsync()).Configuration);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Root, "ai-settings.json")));
        Assert.False(json.RootElement.TryGetProperty("CredentialScope", out _));
        Assert.False(json.RootElement.TryGetProperty("Endpoint", out _));
        Assert.Empty(Directory.GetFiles(workspace.Paths.Root, "*.tmp"));
    }
    [Fact] public async Task CorruptConfigurationIsPreservedAndSendingDisabled()
    {
        using var store = new JsonAiConfigurationStore(workspace.Paths);
        Directory.CreateDirectory(workspace.Paths.Root);
        var path = Path.Combine(workspace.Paths.Root, "ai-settings.json");
        await File.WriteAllTextAsync(path, "{broken configuration");
        var loaded = await store.LoadAsync();
        Assert.False(loaded.Configuration.Enabled);
        Assert.NotNull(loaded.RecoveryNotice);
        var original = Directory.GetFiles(workspace.Paths.Root, "ai-settings.json.corrupt-*").Single();
        Assert.Equal("{broken configuration", await File.ReadAllTextAsync(original));
    }
}
