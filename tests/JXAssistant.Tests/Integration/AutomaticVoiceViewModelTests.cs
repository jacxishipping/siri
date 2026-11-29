using JXAssistant.App.ViewModels;
using JXAssistant.Core.Voice;

namespace JXAssistant.Tests.Integration;

public sealed class AutomaticVoiceViewModelTests
{
    private sealed class Backend : IVoiceService
    {
        public event Action<VoiceDeviceChange>? DeviceChanged;
        public VoiceInput? Input { get; private set; }
        public IProgress<VoiceUpdate>? Progress { get; private set; }
        public int Captures { get; private set; }
        public int Playback { get; private set; }
        public bool SpeechActive { get; private set; }
        public bool Overlap { get; private set; }
        public bool DelayCaptureCleanup { get; set; }
        public bool DelaySpeechCleanup { get; set; }
        public VoiceFailure? Failure { get; set; }
        public TaskCompletionSource Capturing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Endpoint { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CaptureCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CaptureCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Speaking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SpeechCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SpeechCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<VoiceInventory> InspectAsync(CancellationToken cancellationToken = default) => Task.FromResult(new VoiceInventory(
            [new("mic-a", "Fixture microphone A"), new("mic-b", "Fixture microphone B")],
            [new("recognizer", "Fixture recognizer")], [new("voice", "Fixture voice")], "No physical audio"));
        public void RemoveMicrophone() => DeviceChanged?.Invoke(new("mic-a", false, 1));
        public async Task<string> TranscribeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken token)
        {
            Captures++; Input = input; Progress = progress; Overlap |= SpeechActive;
            progress.Report(new(input.Mode == VoiceCaptureMode.AutomaticEndpoint ? VoiceStage.Calibrating : VoiceStage.Capturing));
            Capturing.TrySetResult();
            try
            {
                await Task.WhenAny(release, Endpoint.Task).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (Failure is { } failure) throw new VoiceException(failure);
                progress.Report(new(VoiceStage.Recognizing, Endpoint: VoiceEndpointReason.Silence));
                return "reviewable local utterance";
            }
            catch (OperationCanceledException)
            {
                CaptureCanceled.TrySetResult();
                if (DelayCaptureCleanup) await CaptureCleanup.Task;
                throw;
            }
        }
        public async Task SpeakAsync(VoiceOutput output, CancellationToken token)
        {
            Playback++; SpeechActive = true; Speaking.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException)
            {
                SpeechCanceled.TrySetResult();
                if (DelaySpeechCleanup) await SpeechCleanup.Task;
                throw;
            }
            finally { SpeechActive = false; }
        }
    }
    private static async Task<VoiceViewModel> Ready(Backend backend)
    {
        var model = new VoiceViewModel(backend); await model.RefreshAsync();
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true; return model;
    }
    private static async Task Until(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(10);
        Assert.True(condition(), "Expected asynchronous voice state was not observed.");
    }
    [Fact] public async Task AutomaticModeStillRequiresExplicitSelectionAndSessionConsent()
    {
        var backend = new Backend(); using var model = new VoiceViewModel(backend); await model.RefreshAsync();
        await model.StartUtteranceAsync(); model.AllowMicrophone = true; await model.StartUtteranceAsync();
        model.SelectedMicrophone = model.Microphones[0]; await model.StartUtteranceAsync();
        Assert.Equal(0, backend.Captures); Assert.False(model.AllowMicrophone); Assert.True(model.IsIdle);
    }
    [Fact] public async Task ExplicitAutomaticStartShowsLiveCalibrationAndEndsWithoutManualRelease()
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Until(() => model.Stage == VoiceStage.Calibrating);
        Assert.True(model.IsBusy); Assert.True(model.IsAutomaticCapture); Assert.True(model.CanFinish); Assert.False(model.CanHold); Assert.False(model.CanStart);
        Assert.Contains("Microphone active", model.ActivityLabel); Assert.Equal(VoiceCaptureMode.AutomaticEndpoint, backend.Input?.Mode);
        Assert.Equal("mic-a", backend.Input?.MicrophoneId); Assert.True(backend.Input?.MicrophoneConsent);
        backend.Endpoint.TrySetResult(); await capture.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("reviewable local utterance", model.Transcript); Assert.True(model.IsIdle); Assert.False(model.IsAutomaticCapture);
        Assert.Equal(1, backend.Captures); Assert.Equal(0, backend.Playback); Assert.Empty(model.Partial);
        await Task.Delay(30); Assert.Equal(1, backend.Captures); Assert.Contains("Microphone off", model.ActivityLabel);
    }
    [Fact] public async Task ManualPushToTalkKeepsItsOriginalBackendMode()
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartRecordingAsync(); await backend.Capturing.Task;
        Assert.Equal(VoiceCaptureMode.PushToTalk, backend.Input?.Mode); Assert.Null(backend.Input?.Endpoint);
        Assert.False(model.IsAutomaticCapture); model.FinishRecording(); await capture;
        Assert.Equal("reviewable local utterance", model.Transcript);
    }
    [Fact] public async Task CalibrationCannotRegressCaptureOrFinalizationWhenProgressArrivesLate()
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task; await Until(() => model.Stage == VoiceStage.Calibrating);
        backend.Progress!.Report(new(VoiceStage.Capturing, "first")); await Until(() => model.Partial == "first");
        backend.Progress.Report(new(VoiceStage.Calibrating, "late calibration")); await Until(() => model.Partial == "late calibration");
        Assert.Equal(VoiceStage.Capturing, model.Stage);
        backend.Progress.Report(new(VoiceStage.Recognizing, "finalizing")); await Until(() => model.Stage == VoiceStage.Recognizing);
        backend.Progress.Report(new(VoiceStage.Capturing, "late capture")); await Until(() => model.Partial == "late capture");
        Assert.Equal(VoiceStage.Recognizing, model.Stage); Assert.Contains("capture ended", model.ActivityLabel);
        model.Cancel(); await capture; Assert.Empty(model.Transcript);
    }
    [Theory] [InlineData("consent")] [InlineData("microphone")] [InlineData("recognizer")] [InlineData("device")] [InlineData("stop")] [InlineData("dispose")]
    public async Task RevocationOrLifecycleStopDiscardsOnlyThisTurnAndNeverRearms(string action)
    {
        var backend = new Backend(); using var model = await Ready(backend); model.Transcript = "previous reviewed text";
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task; await Until(() => model.Stage == VoiceStage.Calibrating);
        switch (action)
        {
            case "consent": model.AllowMicrophone = false; break;
            case "microphone": model.SelectedMicrophone = model.Microphones[1]; break;
            case "recognizer": model.SelectedRecognizer = null; break;
            case "device": backend.RemoveMicrophone(); break;
            case "dispose": model.Dispose(); break;
            default: model.Cancel(); break;
        }
        await capture.WaitAsync(TimeSpan.FromSeconds(5));
        backend.Progress!.Report(new(VoiceStage.Capturing, "late private words")); backend.Endpoint.TrySetResult(); await Task.Delay(30);
        Assert.Equal("previous reviewed text", model.Transcript); Assert.Empty(model.Partial); Assert.Equal(1, backend.Captures);
        Assert.False(model.IsAutomaticCapture); if (action != "dispose") Assert.True(model.IsIdle);
        if (action is "consent" or "microphone" or "device") Assert.False(model.AllowMicrophone);
    }
    [Fact] public async Task CallerCancellationAlsoDiscardsAutomaticCapture()
    {
        var backend = new Backend(); using var model = await Ready(backend); using var cancellation = new CancellationTokenSource();
        var capture = model.StartUtteranceAsync(cancellation.Token); await backend.Capturing.Task; cancellation.Cancel(); await capture;
        Assert.Empty(model.Transcript); Assert.True(model.IsIdle); Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task StopWaitsForRecorderCleanupBeforeAllowingAnyOtherCapture()
    {
        var backend = new Backend { DelayCaptureCleanup = true }; using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task; model.Cancel(); await backend.CaptureCanceled.Task;
        Assert.True(model.IsBusy); Assert.False(model.CanStart); await model.StartRecordingAsync(); Assert.Equal(1, backend.Captures);
        backend.CaptureCleanup.TrySetResult(); await capture; Assert.True(model.IsIdle); Assert.Empty(model.Transcript);
    }
    [Fact] public async Task AutomaticStartWaitsForPlaybackCleanupRatherThanClaimingDuplexInterruption()
    {
        var backend = new Backend { DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("local answer"); await backend.Speaking.Task;
        var capture = model.StartUtteranceAsync(); await backend.SpeechCanceled.Task;
        Assert.Equal(0, backend.Captures); Assert.True(model.IsBusy); Assert.True(model.CanFinish);
        backend.SpeechCleanup.TrySetResult(); await backend.Capturing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        backend.Endpoint.TrySetResult(); await capture; await speaking;
        Assert.False(backend.Overlap); Assert.Equal(1, backend.Captures); Assert.Equal(1, backend.Playback);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task FinishOrStopDuringPlaybackCleanupNeverOpensALateMicrophone(bool stop)
    {
        var backend = new Backend { DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("local answer"); await backend.Speaking.Task;
        var capture = model.StartUtteranceAsync(); await backend.SpeechCanceled.Task;
        if (stop) model.Cancel(); else model.FinishRecording();
        backend.SpeechCleanup.TrySetResult(); await capture; await speaking;
        Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle); Assert.Empty(model.Transcript);
    }
    [Theory] [InlineData(VoiceFailure.NoSpeech, "No sufficiently clear speech")] [InlineData(VoiceFailure.InputLimit, "discarded")]
    [InlineData(VoiceFailure.ProcessingUnavailable, "No unprocessed fallback")]
    [InlineData(VoiceFailure.PermissionDenied, "not allowed")] [InlineData(VoiceFailure.DeviceUnavailable, "no fallback microphone")]
    public async Task FailureDoesNotRetryOrAcceptAClippedOrUnavailableTurn(VoiceFailure failure, string statusFragment)
    {
        var backend = new Backend { Failure = failure }; using var model = await Ready(backend); model.Transcript = "keep this";
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task; backend.Endpoint.TrySetResult(); await capture;
        Assert.Equal("keep this", model.Transcript); Assert.Equal(1, backend.Captures); Assert.True(model.IsIdle);
        Assert.Contains(statusFragment, model.Status, StringComparison.OrdinalIgnoreCase); Assert.Equal(0, backend.Playback);
    }
    [Theory] [InlineData(VoiceProcessing.CommunicationsRequested)] [InlineData(VoiceProcessing.AecReferenceAvailable)] [InlineData(VoiceProcessing.AecReferenceUnavailable)]
    public async Task ProcessingInformationNeverClaimsMeasuredAcousticQualityAndResetsForAnotherDevice(VoiceProcessing processing)
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task;
        backend.Progress!.Report(new(VoiceStage.Capturing, Processing: processing)); await Until(() => model.AudioProcessingNotice.Contains("Last automatic capture"));
        Assert.Contains("requested", model.AudioProcessingNotice); Assert.Contains("quality", model.AudioProcessingNotice);
        model.Cancel(); await capture; model.SelectedMicrophone = model.Microphones[1];
        Assert.Contains("not been checked", model.AudioProcessingNotice); Assert.False(model.AllowMicrophone);
    }
    [Theory] [InlineData("processing")] [InlineData("endpoint")] [InlineData("oversize")] [InlineData("null")]
    public async Task MalformedProgressCancelsRatherThanExposingOrAcceptingAnUnboundedTurn(string field)
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task;
        backend.Progress!.Report(field switch
        {
            "processing" => new(VoiceStage.Capturing, Processing: (VoiceProcessing)999),
            "endpoint" => new(VoiceStage.Capturing, Endpoint: (VoiceEndpointReason)999),
            "oversize" => new(VoiceStage.Capturing, new string('x', 16001)),
            _ => new(VoiceStage.Capturing, null!)
        });
        await capture.WaitAsync(TimeSpan.FromSeconds(5)); Assert.Empty(model.Transcript); Assert.Empty(model.Partial); Assert.True(model.IsIdle);
    }
    [Fact] public async Task FinishCanStillEndOneUtteranceEarlyWithoutAutomaticRearm()
    {
        var backend = new Backend(); using var model = await Ready(backend);
        var capture = model.StartUtteranceAsync(); await backend.Capturing.Task; model.FinishRecording(); await capture;
        Assert.Equal(1, backend.Captures); Assert.True(model.IsIdle); Assert.Equal("reviewable local utterance", model.Transcript);
    }
}
