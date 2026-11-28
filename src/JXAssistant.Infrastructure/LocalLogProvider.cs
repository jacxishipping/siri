using System.Text.Json;
using System.Threading.Channels;
using JXAssistant.Core;
using Microsoft.Extensions.Logging;

namespace JXAssistant.Infrastructure;

public sealed class LocalLogProvider : ILoggerProvider, IAsyncDisposable
{
    private readonly DataPaths paths;
    private readonly Channel<LogEntry> entries = Channel.CreateBounded<LogEntry>(new BoundedChannelOptions(256)
    { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly Task writer;
    private long writeFailures;
    public long WriteFailures => Interlocked.Read(ref writeFailures);

    public LocalLogProvider(DataPaths paths)
    {
        this.paths = paths;
        writer = Task.Run(WriteAsync);
    }

    public ILogger CreateLogger(string categoryName) => new LocalLogger(this, categoryName);
    public void Dispose() => entries.Writer.TryComplete();

    public async ValueTask DisposeAsync()
    {
        entries.Writer.TryComplete();
        await writer;
    }

    private async Task WriteAsync()
    {
        await foreach (var entry in entries.Reader.ReadAllAsync())
        {
            try
            {
                Directory.CreateDirectory(paths.Logs);
                var path = Path.Combine(paths.Logs, $"jx-{DateTime.UtcNow:yyyyMMdd}.jsonl");
                if (File.Exists(path) && new FileInfo(path).Length > 1_048_576)
                    File.Move(path, Path.Combine(paths.Logs, $"jx-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}.jsonl"));
                await File.AppendAllTextAsync(path, JsonSerializer.Serialize(entry) + Environment.NewLine);
                foreach (var expired in new DirectoryInfo(paths.Logs).EnumerateFiles("jx-*.jsonl")
                    .OrderByDescending(file => file.LastWriteTimeUtc).Skip(7)) expired.Delete();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            { Interlocked.Increment(ref writeFailures); }
        }
    }

    private sealed record LogEntry(DateTimeOffset Timestamp, string Level, string Category,
        int EventId, string EventName, string? ExceptionType, int? HResult);

    private sealed class LocalLogger(LocalLogProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && logLevel != LogLevel.None;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var safeName = eventId.Id switch
            {
                100 => "ApplicationStarted", 101 => "PreferencesSaved", 102 => "ApplicationStopped",
                200 => "InitializationFailed", 201 => "OperationFailed", 202 => "UnhandledUiException",
                _ => "OperationalEvent"
            };
            provider.entries.Writer.TryWrite(new(DateTimeOffset.UtcNow, logLevel.ToString(),
                category is "JXAssistant.App.App" or "JXAssistant.App.ViewModels.AssistantViewModel" ? category : "External",
                eventId.Id, safeName, exception?.GetType().Name, exception?.HResult));
        }
    }
}