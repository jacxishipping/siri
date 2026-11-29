using System.Text;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;

namespace JXAssistant.Tests.Integration;

public sealed class PersonalExportTests : IDisposable
{
    private readonly TemporaryWorkspace data = new();
    private readonly TemporaryWorkspace exports = new();
    public void Dispose() { exports.Dispose(); data.Dispose(); }
    [Fact] public async Task ExportWritesOnlyExplicitJsonDestinationAndReplacesChosenExistingFile()
    {
        var writer = new PersonalFileExporter(data.Paths); var path = Path.Combine(exports.Paths.Root, "chosen.json");
        await writer.WriteAsync(path, Encoding.UTF8.GetBytes("{\"fixture\":true}"));
        Assert.Equal("{\"fixture\":true}", await File.ReadAllTextAsync(path));
        await writer.WriteAsync(path, Encoding.UTF8.GetBytes("{}")); Assert.Equal("{}", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(exports.Paths.Root));
    }
    [Fact] public async Task ExportCannotOverwritePrivateApplicationData()
    {
        var writer = new PersonalFileExporter(data.Paths); var path = Path.Combine(data.Paths.Root, "settings.json"); await File.WriteAllTextAsync(path, "preserve");
        await Assert.ThrowsAsync<PersonalDataException>(() => writer.WriteAsync(path, Encoding.UTF8.GetBytes("{}")));
        Assert.Equal("preserve", await File.ReadAllTextAsync(path));
    }
    [Theory] [InlineData("relative.json")] [InlineData("not-json.txt")]
    public async Task InvalidDestinationDoesNotCreateFiles(string path)
    {
        var writer = new PersonalFileExporter(data.Paths);
        if (path.EndsWith(".txt", StringComparison.Ordinal)) path = Path.Combine(exports.Paths.Root, path);
        await Assert.ThrowsAsync<PersonalDataException>(() => writer.WriteAsync(path, Encoding.UTF8.GetBytes("{}"))); Assert.Empty(Directory.GetFiles(exports.Paths.Root));
    }
    [Fact] public async Task CancelledExportDoesNotReplaceExistingFileOrLeaveTemporaryPlaintext()
    {
        var writer = new PersonalFileExporter(data.Paths); var path = Path.Combine(exports.Paths.Root, "chosen.json"); await File.WriteAllTextAsync(path, "preserve");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.WriteAsync(path, Encoding.UTF8.GetBytes("{}"), cancellation.Token));
        Assert.Equal("preserve", await File.ReadAllTextAsync(path)); Assert.Single(Directory.GetFiles(exports.Paths.Root));
    }
}
