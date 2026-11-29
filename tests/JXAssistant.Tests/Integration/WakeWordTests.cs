using JXAssistant.App.ViewModels;
using JXAssistant.Core.Voice;

namespace JXAssistant.Tests.Integration;

public sealed class WakeWordTests
{
    private sealed class Backend : IVoiceService, IWakeWordCaptureService
    {
        public event Action<VoiceDeviceChange>? DeviceChanged;
        public TaskCompletionSource<WakeWordDetection> Detection { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Monitoring { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource MonitorCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Capturing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Endpoint { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WakeWordInput? Input { get; private set; }
        public int Captures { get; private set; }
        public Task<VoiceInventory> InspectAsync(CancellationToken cancellationToken = default) => Task.FromResult(new VoiceInventory(
            [new("mic", "Fixture microphone")], [new("dictation", "Fixture recognizer")], [], "Fixture endpoints"));
        public Task<WakeWordModelReview> InspectWakeWordModelAsync(string directory, WakeWordOptions options, CancellationToken cancellationToken)
            => Task.FromResult(new WakeWordModelReview(directory, "fixture-kws", "fixture-sha256", options, "HH EY1 JH EY1 EH1 K S"));
        public async Task<WakeWordDetection> WaitForWakeWordAsync(WakeWordInput input, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken)
        {
            input.Validate(); Input = input; Monitoring.TrySetResult(); progress.Report(new(VoiceStage.WakeListening));
            try { return await Detection.Task.WaitAsync(cancellationToken); }
            catch (OperationCanceledException) { MonitorCanceled.TrySetResult(); throw; }
        }
        public async Task<string> TranscribeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken cancellationToken)
        {
            Captures++; Assert.Equal(VoiceCaptureMode.AutomaticEndpoint, input.Mode); progress.Report(new(VoiceStage.Calibrating)); Capturing.TrySetResult();
            await Task.WhenAny(Endpoint.Task, release).WaitAsync(cancellationToken); cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new(VoiceStage.Recognizing, Endpoint: VoiceEndpointReason.Silence)); return "review before adding";
        }
        public Task SpeakAsync(VoiceOutput output, CancellationToken cancellationToken) => Task.CompletedTask;
        public void RemoveMicrophone() => DeviceChanged?.Invoke(new("mic", false, 1));
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData("//server/share")]
    [InlineData(@"C:\Models\..\JX")]
    public async Task WakeModelRejectsNetworkModelDirectories(string directory)
    {
        var provider = new JXAssistant.Windows.Voice.SherpaWakeWordProvider();
        var error = await Assert.ThrowsAsync<VoiceException>(() => provider.InspectAsync(directory, new WakeWordOptions("Hey JX"), CancellationToken.None));
        Assert.Equal(VoiceFailure.WakeModelUnavailable, error.Failure);
    }

    [Fact] public void JxAbbreviationExpandsToEnglishLetterNames()
    {
        Assert.Equal(new[] { "HEY", "J", "X" }, new WakeWordOptions("Hey JX").Words());
        Assert.Throws<VoiceException>(() => new WakeWordOptions("Hey JX!").Words());
        Assert.Throws<VoiceException>(() => new WakeWordOptions("A B C D E F G").Words());
    }

    [Fact] public async Task WakeMonitoringRequiresVerifiedPhraseAndTwoSessionPermissionsAndOnlyTranscribesLocally()
    {
        var backend = new Backend(); using var model = new VoiceViewModel(backend); await model.RefreshAsync();
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true;
        model.WakeModelDirectory = @"C:\Models\JX"; model.WakePhrase = "Hey JX";
        await model.InspectWakeWordModelAsync();
        Assert.NotNull(model.WakeModelReview); Assert.False(model.AllowWakeListening); Assert.False(model.AllowLocalWakeModelUse); Assert.False(model.CanStartWakeListening);
        model.AllowWakeListening = true; Assert.False(model.CanStartWakeListening);
        model.AllowLocalWakeModelUse = true; Assert.True(model.CanStartWakeListening);
        var task = model.StartWakeListeningAsync(); await backend.Monitoring.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Until(() => model.Stage == VoiceStage.WakeListening);
        Assert.Contains("microphone active", model.ActivityLabel, StringComparison.OrdinalIgnoreCase);
        Assert.True(backend.Input?.MicrophoneConsent); Assert.True(backend.Input?.WakeWordConsent); Assert.True(backend.Input?.ModelTermsConsent);
        Assert.False(model.CanFinish); Assert.True(model.IsBusy);
        backend.Detection.TrySetResult(new("mic", "Hey JX", 1200));
        await backend.Capturing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, backend.Captures); backend.Endpoint.TrySetResult(); await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("review before adding", model.Transcript); Assert.True(model.IsIdle); Assert.False(model.IsWakeWordTurn);
        Assert.Contains("nothing was sent", model.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public async Task RevokingWakeConsentCancelsActiveMonitorAndPreventsTranscription()
    {
        var backend = new Backend(); using var model = new VoiceViewModel(backend); await model.RefreshAsync();
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true; model.WakeModelDirectory = @"C:\Models\JX";
        await model.InspectWakeWordModelAsync(); model.AllowLocalWakeModelUse = true; model.AllowWakeListening = true;
        var task = model.StartWakeListeningAsync(); await backend.Monitoring.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.AllowWakeListening = false; await backend.MonitorCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await task.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle);
    }

    [Fact] public async Task SelectedMicrophoneRemovalCancelsWakeSessionWithoutFallback()
    {
        var backend = new Backend(); using var model = new VoiceViewModel(backend); await model.RefreshAsync();
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true; model.WakeModelDirectory = @"C:\Models\JX";
        await model.InspectWakeWordModelAsync(); model.AllowLocalWakeModelUse = true; model.AllowWakeListening = true;
        var task = model.StartWakeListeningAsync(); await backend.Monitoring.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backend.RemoveMicrophone(); await backend.MonitorCanceled.Task.WaitAsync(TimeSpan.FromSeconds(5)); await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, backend.Captures); Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone); Assert.False(model.AllowWakeListening);
    }

    [Fact] public async Task EditingPhraseInvalidatesExactModelReviewAndConsent()
    {
        var backend = new Backend(); using var model = new VoiceViewModel(backend); await model.RefreshAsync();
        model.WakeModelDirectory = @"C:\Models\JX"; await model.InspectWakeWordModelAsync(); model.AllowWakeListening = true; model.AllowLocalWakeModelUse = true;
        model.WakePhrase = "Hey assistant";
        Assert.Null(model.WakeModelReview); Assert.False(model.AllowWakeListening); Assert.False(model.AllowLocalWakeModelUse); Assert.False(model.CanStartWakeListening);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(10);
        Assert.True(condition(), "Expected asynchronous wake-word state was not observed.");
    }
}
