using System.Text;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;

namespace JXAssistant.Tests.Integration;

public sealed class PersonalImportReaderTests : IDisposable
{
    private readonly TemporaryWorkspace data=new();
    private readonly TemporaryWorkspace source=new();
    public void Dispose(){source.Dispose();data.Dispose();}
    [Fact] public async Task OnlyExplicitSelectedLocalJsonIsReadWithoutChangingTheFile()
    {
        var path=Path.Combine(source.Paths.Root,"chosen.json");var bytes=Encoding.UTF8.GetBytes("owned Unicode \u4F60\u597D");await File.WriteAllBytesAsync(path,bytes);
        var reader=new PersonalImportReader(data.Paths);Assert.Equal(bytes,await reader.ReadAsync(path));Assert.Equal(bytes,await File.ReadAllBytesAsync(path));Assert.Single(Directory.GetFiles(source.Paths.Root));
    }
    [Theory] [InlineData("relative.json")] [InlineData("wrong.txt")] [InlineData("private")] [InlineData("network")]
    public async Task UnapprovedPathClassesAreRejectedBeforeReading(string input)
    {
        var path=input switch {"wrong.txt"=>Path.Combine(source.Paths.Root,input),"private"=>Path.Combine(data.Paths.Root,"private.json"),"network"=>@"\\127.0.0.1\owned\source.json",_=>input};
        await Assert.ThrowsAsync<PersonalDataException>(()=>new PersonalImportReader(data.Paths).ReadAsync(path));
    }
    [Theory] [InlineData(0L)] [InlineData(33554433L)]
    public async Task EmptyAndOversizedFilesAreRejectedWithoutReadingPayload(long length)
    {
        var path=Path.Combine(source.Paths.Root,"bounded.json");await using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write)){stream.SetLength(length);}
        await Assert.ThrowsAsync<PersonalDataException>(()=>new PersonalImportReader(data.Paths).ReadAsync(path));Assert.Equal(length,new FileInfo(path).Length);
    }
    [Fact] public async Task CancellationDoesNotModifyTheSelectedFile()
    {
        var path=Path.Combine(source.Paths.Root,"chosen.json");await File.WriteAllTextAsync(path,"owned source");using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new PersonalImportReader(data.Paths).ReadAsync(path,cancellation.Token));Assert.Equal("owned source",await File.ReadAllTextAsync(path));
    }
}
