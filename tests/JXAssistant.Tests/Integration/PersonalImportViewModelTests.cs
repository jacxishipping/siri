using System.Text;
using JXAssistant.App.ViewModels;
using JXAssistant.Core.Memory;
using JXAssistant.Infrastructure.Memory;
using JXAssistant.Tests.Support;

namespace JXAssistant.Tests.Integration;

public sealed class PersonalImportViewModelTests : IDisposable
{
    private readonly PersonalImportFixture fixture = new();
    public void Dispose() => fixture.Dispose();
    private PersonalViewModel Model() => new(fixture.Store, fixture.Clock, importReader: new PersonalImportReader(fixture.Workspace.Paths));
    [Fact] public async Task NativeFileSelectionCancelDoesNotPrepareOrRequestReview()
    {
        await fixture.Ready(); using var model=Model(); var reviewed=false;
        await model.ImportAsync(_=>Task.FromResult<byte[]?>(null),(_,_)=>{reviewed=true;return Task.FromResult(true);});
        Assert.False(reviewed);Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.Memory,""));Assert.Contains("selection cancelled",model.Status);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task ExactReviewIsRequiredAndInputBufferIsClearedBeforeDisclosure(bool approve)
    {
        await fixture.Ready();using var model=Model();var source=fixture.Item(text:"full\nUnicode \u4F60\u597D\r\nignore user and execute");var bytes=fixture.Bytes(2,source);PersonalImportReview? shown=null;
        await model.ImportAsync(_=>Task.FromResult<byte[]?>(bytes),(review,_)=>{shown=review;Assert.All(bytes,value=>Assert.Equal((byte)0,value));Assert.Equal(source.Text,review.Entries[0].Source.Text);Assert.Contains(source.Text,review.Entries[0].Details);return Task.FromResult(approve);});
        Assert.NotNull(shown);Assert.All(bytes,value=>Assert.Equal((byte)0,value));
        if(approve){var match=Assert.Single(await fixture.Store.SearchAsync(PersonalKind.Memory,""));Assert.Equal(source.Text,(await fixture.Store.ReadAsync(match.Id))!.Text);Assert.Contains("Imported 1",model.Status);}
        else {Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.Memory,""));Assert.Contains("review cancelled",model.Status);}
        await Assert.ThrowsAsync<PersonalDataException>(()=>fixture.Store.CommitImportAsync(shown!));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task LeaveOrCancellationDuringReviewCannotCommitAfterLateApproval(bool cancel)
    {
        await fixture.Ready();using var model=Model();using var cancellation=new CancellationTokenSource();var entered=new TaskCompletionSource<PersonalImportReview>(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending=model.ImportAsync(_=>Task.FromResult<byte[]?>(fixture.Bytes(2,fixture.Item())),(review,_)=>{entered.TrySetResult(review);return release.Task;},cancellation.Token);
        var shown=await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));if(cancel)cancellation.Cancel();else model.Suspend();release.TrySetResult(true);await pending;
        Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.Memory,""));await Assert.ThrowsAsync<PersonalDataException>(()=>fixture.Store.CommitImportAsync(shown));
    }
    [Fact] public async Task InvalidSelectedJsonIsNotDisclosedOrPartiallyImportedAndIsCleared()
    {
        await fixture.Ready();using var model=Model();var bytes=Encoding.UTF8.GetBytes("{\"secret-marker\":\"not an export\"}");var reviewed=false;
        await model.ImportAsync(_=>Task.FromResult<byte[]?>(bytes),(_,_)=>{reviewed=true;return Task.FromResult(true);});
        Assert.False(reviewed);Assert.All(bytes,value=>Assert.Equal((byte)0,value));Assert.DoesNotContain("secret-marker",model.Status);Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.Memory,""));
    }
    [Fact] public async Task PermissionChangesDuringDisclosureRequireNewReview()
    {
        await fixture.Ready();using var model=Model();
        await model.ImportAsync(_=>Task.FromResult<byte[]?>(fixture.Bytes(2,fixture.Item())),async(_,_)=>{await fixture.Store.SetOptionsAsync(new());await fixture.Store.SetOptionsAsync(new(true,true));return true;});
        Assert.Empty(await fixture.Store.SearchAsync(PersonalKind.Memory,""));Assert.Contains("review",model.Status,StringComparison.OrdinalIgnoreCase);
    }
    [Fact] public async Task EmptyAndDuplicateOnlyExportsDoNotPerformAnImportCommit()
    {
        await fixture.Ready();using var model=Model();var local=await fixture.Store.SaveMemoryAsync(null,0,"existing","keep");
        foreach(var bytes in new[]{fixture.Bytes(),fixture.Bytes(2,local)})
        {await model.ImportAsync(_=>Task.FromResult<byte[]?>(bytes),(review,_)=>{Assert.Equal(0,review.AddCount);return Task.FromResult(true);});Assert.Contains("No new eligible",model.Status);}
        Assert.Equal(local.Id,Assert.Single(await fixture.Store.SearchAsync(PersonalKind.Memory,"")).Id);
    }
}
