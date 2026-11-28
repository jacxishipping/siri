using JXAssistant.Infrastructure;
using Microsoft.Extensions.Logging;

namespace JXAssistant.Tests.Security;

public sealed class LoggingPrivacyTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();

    [Fact] public async Task SecretsAreNotWrittenThroughStateExceptionCategoryOrEventName()
    {
        const string secret = "test-only-sensitive-token-DO-NOT-LOG";
        await using (var provider = new LocalLogProvider(workspace.Paths))
        {
            var logger = provider.CreateLogger("JXAssistant." + secret);
            logger.LogError(new EventId(201, secret), new InvalidOperationException(secret), "Credential: {Secret}", secret);
        }
        var log = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(workspace.Paths.Logs)));
        Assert.DoesNotContain(secret, log);
        Assert.Contains("OperationFailed", log);
        Assert.Contains("InvalidOperationException", log);
        Assert.Contains("External", log);
    }
    [Fact] public async Task FormatterIsNeverInvoked()
    {
        var invoked = false;
        await using (var provider = new LocalLogProvider(workspace.Paths))
            provider.CreateLogger("test").Log(LogLevel.Information, new EventId(100), "private", null,
                (state, exception) => { invoked = true; return state; });
        Assert.False(invoked);
    }
    [Fact] public async Task LogRotationAndRetentionAreBounded()
    {
        Directory.CreateDirectory(workspace.Paths.Logs);
        await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Logs, $"jx-{DateTime.UtcNow:yyyyMMdd}.jsonl"), new string('x', 1_048_577));
        for (var index = 0; index < 9; index++)
            await File.WriteAllTextAsync(Path.Combine(workspace.Paths.Logs, $"jx-old-{index}.jsonl"), "old");
        await using (var provider = new LocalLogProvider(workspace.Paths))
            provider.CreateLogger("test").LogInformation(new EventId(100), "fixed");
        Assert.InRange(Directory.GetFiles(workspace.Paths.Logs, "jx-*.jsonl").Length, 1, 7);
        Assert.Contains("ApplicationStarted", await File.ReadAllTextAsync(Path.Combine(workspace.Paths.Logs, $"jx-{DateTime.UtcNow:yyyyMMdd}.jsonl")));
    }
    [Fact] public async Task IoFailureIsCountedWithoutCrashingLogger()
    {
        await File.WriteAllTextAsync(workspace.Paths.Logs, "blocks directory creation");
        var provider = new LocalLogProvider(workspace.Paths);
        provider.CreateLogger("test").LogInformation(new EventId(100), "fixed");
        await provider.DisposeAsync();
        Assert.Equal(1, provider.WriteFailures);
    }
}