using JXAssistant.App.ViewModels;
using JXAssistant.Core.AI;
using JXAssistant.Core.Voice;
using JXAssistant.Infrastructure.AI;

namespace JXAssistant.Tests.Integration;

public sealed class VoiceViewModelTests
{
    private sealed class VoiceBackend : IVoiceService
    {
        public event Action<VoiceDeviceChange>? DeviceChanged;
        private long deviceSequence;
        public void PublishDeviceChange(string id, bool available, long? sequence = null)
            => DeviceChanged?.Invoke(new(id, available, sequence ?? ++deviceSequence));
        public int DeviceSubscribers => DeviceChanged?.GetInvocationList().Length ?? 0;
        public VoiceInventory Inventory { get; set; } = new([new("mic-a", "Test microphone A"), new("mic-b", "Test microphone B")],
            [new("en", "Test recognizer")], [new("voice", "Test voice")], "Test fixture, not physical audio");
        public int Captures { get; private set; }
        public int Playback { get; private set; }
        public string Result { get; set; } = "review this transcript";
        public Exception? Failure { get; set; }
        public bool BlockSpeech { get; set; }
        public bool DelaySpeechCleanup { get; set; }
        public bool SpeechActive { get; private set; }
        public bool CaptureOverlappedSpeech { get; private set; }
        public TaskCompletionSource SpeechCanceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowSpeechCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public VoiceInput? LastInput { get; private set; }
        public VoiceOutput? LastOutput { get; private set; }
        public IProgress<VoiceUpdate>? Progress { get; private set; }
        public TaskCompletionSource Capturing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Speaking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<VoiceInventory> InspectAsync(CancellationToken cancellationToken = default) => Task.FromResult(Inventory);
        public async Task<string> TranscribeAsync(VoiceInput input, Task release, IProgress<VoiceUpdate> progress, CancellationToken token)
        {
            Captures++; LastInput = input; Progress = progress; CaptureOverlappedSpeech |= SpeechActive;
            progress.Report(new(VoiceStage.Capturing)); Capturing.TrySetResult();
            await release.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (Failure is not null) throw Failure;
            return Result;
        }
        public async Task SpeakAsync(VoiceOutput output, CancellationToken token)
        {
            Playback++; LastOutput = output; SpeechActive = true; Speaking.TrySetResult();
            try { if (BlockSpeech) await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException)
            {
                SpeechCanceled.TrySetResult();
                if (DelaySpeechCleanup) await AllowSpeechCleanup.Task;
                throw;
            }
            finally { SpeechActive = false; }
        }
    }
    private static async Task<VoiceViewModel> Ready(VoiceBackend backend)
    {
        var model = new VoiceViewModel(backend);
        await model.RefreshAsync();
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true;
        return model;
    }
    private sealed class NeverProvider : IChatProvider
    {
        public IAsyncEnumerable<ChatUpdate> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Adding a transcript must not contact AI.");
    }

    [Fact] public async Task InventoryNeverRecordsPlaysOrSelectsAMicrophone()
    {
        var backend = new VoiceBackend(); using var model = new VoiceViewModel(backend);
        await model.RefreshAsync();
        Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone); Assert.False(model.SpeakReplies);
        Assert.False(model.CanStart); Assert.False(model.CanSpeak);
        Assert.Equal(0, backend.Captures); Assert.Equal(0, backend.Playback);
    }
    [Fact] public async Task RecordingRequiresBothSelectionAndConsentEvenForDirectCalls()
    {
        var backend = new VoiceBackend(); using var model = new VoiceViewModel(backend);
        await model.RefreshAsync(); await model.StartRecordingAsync();
        model.AllowMicrophone = true; await model.StartRecordingAsync();
        model.SelectedMicrophone = model.Microphones[0]; await model.StartRecordingAsync();
        Assert.False(model.AllowMicrophone); Assert.Equal(0, backend.Captures);
    }
    [Fact] public async Task ReleaseProducesReviewableTranscriptWithoutSending()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        Assert.True(model.IsBusy); Assert.Equal("mic-a", backend.LastInput?.MicrophoneId);
        model.FinishRecording(); await recording;
        Assert.Equal(backend.Result, model.Transcript); Assert.True(model.IsIdle); Assert.Equal(0, backend.Playback);
        Assert.Contains("Nothing has been sent", model.Status);
    }
    [Fact] public async Task NewTranscriptionAppendsInsteadOfOverwritingUnsentWords()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.Transcript = "existing words";
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.FinishRecording(); await recording;
        Assert.Equal("existing words" + Environment.NewLine + backend.Result, model.Transcript);
    }
    [Fact] public async Task StopDiscardsCurrentTurnAndPreservesEarlierTranscript()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.Transcript = "keep me";
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.Cancel(); await recording;
        Assert.Equal("keep me", model.Transcript); Assert.Equal("", model.Partial); Assert.True(model.IsIdle);
        Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task RevokingConsentStopsRecording()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.AllowMicrophone = false; await recording;
        Assert.Equal("", model.Transcript); Assert.False(model.CanStart);
    }
    [Fact] public async Task SwitchingMicrophonesRevokesConsentAndDoesNotSwitchAnActiveCapture()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        model.SelectedMicrophone = model.Microphones[1]; await recording;
        Assert.False(model.AllowMicrophone); Assert.Equal(1, backend.Captures); Assert.Equal("mic-a", backend.LastInput?.MicrophoneId);
    }
    [Fact] public async Task DeviceFailureDiscardsTurnWithoutRetryOrFallback()
    {
        var backend = new VoiceBackend { Failure = new VoiceException(VoiceFailure.DeviceUnavailable) };
        using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.FinishRecording(); await recording;
        Assert.Equal("", model.Transcript); Assert.Equal(1, backend.Captures); Assert.Contains("no fallback", model.Status);
        backend.Inventory = backend.Inventory with { Microphones = [backend.Inventory.Microphones[1]] };
        await model.RefreshAsync(); Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone);
    }
    [Fact] public async Task LateProgressCannotReopenACompletedOrCanceledTurn()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.Cancel(); await recording;
        backend.Progress!.Report(new(VoiceStage.Capturing, "late sensitive hypothesis"));
        await Task.Delay(30);
        Assert.True(model.IsIdle); Assert.Empty(model.Partial); Assert.Empty(model.Transcript);
    }
    [Fact] public async Task LifetimeCancellationStopsAndWhenIdleWaitsForCleanup()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); using var lifetime = new CancellationTokenSource();
        var recording = model.StartRecordingAsync(lifetime.Token); await backend.Capturing.Task;
        var idle = model.WhenIdle; Assert.False(idle.IsCompleted); lifetime.Cancel(); await recording; await idle;
        Assert.True(model.IsIdle); Assert.Empty(model.Transcript);
    }
    [Fact] public async Task RepeatedStartDoesNotOpenAnotherCapture()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        await model.StartRecordingAsync(); Assert.Equal(1, backend.Captures); model.Cancel(); await recording;
    }
    [Fact] public async Task AddingTranscriptAppendsDraftAndNeverCallsAi()
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        using var chat = new ConversationViewModel(store, new TestCredentialVault(), new NeverProvider());
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        chat.Draft = "existing message"; model.Transcript = "reviewed transcript";
        Assert.True(model.AddToConversation(chat));
        Assert.Equal("existing message" + Environment.NewLine + "reviewed transcript", chat.Draft);
        Assert.Empty(model.Transcript); Assert.Empty(chat.Messages);
    }
    [Fact] public async Task AddingOversizedTranscriptDoesNotLoseEitherDraft()
    {
        using var workspace = new TemporaryWorkspace(); using var store = new JsonAiConfigurationStore(workspace.Paths);
        using var chat = new ConversationViewModel(store, new TestCredentialVault(), new NeverProvider());
        using var model = await Ready(new VoiceBackend()); chat.Draft = new string('x', 16000); model.Transcript = "keep transcript";
        Assert.False(model.AddToConversation(chat)); Assert.Equal(16000, chat.Draft.Length); Assert.Equal("keep transcript", model.Transcript);
    }
    [Fact] public async Task PlaybackRequiresSeparateConsentAndNeverOpensMicrophone()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        await model.SpeakAsync("not consented"); Assert.Equal(0, backend.Playback);
        model.SpeakReplies = true; await model.SpeakAsync("<speak>literal plain text</speak>");
        Assert.Equal(1, backend.Playback); Assert.Equal(0, backend.Captures);
        Assert.Equal("<speak>literal plain text</speak>", backend.LastOutput?.Text);
    }
    [Fact] public async Task RevokingSpeechConsentCancelsPlayback()
    {
        var backend = new VoiceBackend { BlockSpeech = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var playback = model.SpeakAsync("completed answer"); await backend.Speaking.Task;
        model.SpeakReplies = false; await playback; Assert.True(model.IsIdle); Assert.Equal(0, backend.Captures);
    }
    [Theory] [InlineData(0.5)] [InlineData(-6)] [InlineData(6)] [InlineData(double.NaN)]
    public async Task InvalidSpeechRateNeverReachesBackend(double rate)
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.SpeakReplies = true; model.Rate = rate;
        await model.SpeakAsync("answer"); Assert.Equal(0, backend.Playback);
    }
    [Fact] public async Task LongRepliesNeverReachPlaybackBackend()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.SpeakReplies = true;
        await model.SpeakAsync(new string('x', 4001)); Assert.Equal(0, backend.Playback);
    }
    [Fact] public async Task RawErrorsNeverLeakIntoStatus()
    {
        var backend = new VoiceBackend { Failure = new IOException("private transcript and key") };
        using var model = await Ready(backend); var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        model.FinishRecording(); await recording; Assert.DoesNotContain("private transcript", model.Status);
    }
    [Theory]
    [InlineData("JX", "Receiving")]
    [InlineData("JX", "Incomplete")]
    [InlineData("JX", "Provider declined")]
    [InlineData("JX", "Action blocked")]
    [InlineData("JX", "Stopped early")]
    [InlineData("You", "Complete")]
    public async Task OnlySuccessfulAssistantRepliesCanEnterAutomaticPlayback(string sender, string state)
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.SpeakReplies = true;
        await model.SpeakCompletedReplyAsync(new(sender, "must not speak", state), model.InterruptionVersion);
        Assert.Equal(0, backend.Playback);
    }
    [Fact] public async Task CompletedAssistantReplyCanBeSpokenWithCurrentConsent()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.SpeakReplies = true;
        await model.SpeakCompletedReplyAsync(new("JX", "approved completed text", "Complete"), model.InterruptionVersion);
        Assert.Equal(1, backend.Playback); Assert.Equal("approved completed text", backend.LastOutput?.Text);
    }
    [Fact] public async Task NavigationOrDeactivationInvalidatesAReplyEvenWhenVoiceWasIdle()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.SpeakReplies = true;
        var pendingReadback = model.InterruptionVersion;
        model.Cancel();
        await model.SpeakCompletedReplyAsync(new("JX", "late reply must not speak", "Complete"), pendingReadback);
        Assert.Equal(0, backend.Playback);
        await model.SpeakCompletedReplyAsync(new("JX", "explicit read with fresh consent", "Complete"), model.InterruptionVersion);
        Assert.Equal(1, backend.Playback);
    }
    [Fact] public async Task PushToTalkInterruptsPlaybackButWaitsUntilSpeechHasStopped()
    {
        var backend = new VoiceBackend { BlockSpeech = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("completed reply"); await backend.Speaking.Task;
        Assert.True(model.CanStart);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        Assert.False(backend.CaptureOverlappedSpeech); Assert.False(backend.SpeechActive);
        model.FinishRecording(); await recording; await speaking;
        Assert.Equal(1, backend.Captures); Assert.Equal(backend.Result, model.Transcript);
    }
    [Fact] public async Task ReleaseDuringPlaybackShutdownDoesNotOpenMicrophoneLater()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(); await backend.SpeechCanceled.Task;
        Assert.True(model.CanFinish); model.FinishRecording(); backend.AllowSpeechCleanup.TrySetResult();
        await recording; await speaking; Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle);
    }
    [Fact] public async Task StopDuringPlaybackShutdownDiscardsPendingMicrophoneRequest()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(); await backend.SpeechCanceled.Task;
        model.Cancel(); backend.AllowSpeechCleanup.TrySetResult(); await recording; await speaking;
        Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle);
    }
    [Fact] public async Task LifetimeCancellationDuringInterruptionStillAwaitsPlaybackCleanup()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        using var lifetime = new CancellationTokenSource(); var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(lifetime.Token); await backend.SpeechCanceled.Task;
        var idle = model.WhenIdle; lifetime.Cancel(); await Task.Delay(20); Assert.False(idle.IsCompleted);
        backend.AllowSpeechCleanup.TrySetResult(); await recording; await speaking; await idle;
        Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle);
    }
    [Fact] public async Task DuplicateStartDuringInterruptionCannotOpenTwoCaptures()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(); await backend.SpeechCanceled.Task;
        await model.StartRecordingAsync(); backend.AllowSpeechCleanup.TrySetResult(); await backend.Capturing.Task;
        model.FinishRecording(); await recording; await speaking; Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task RevokingMicConsentDuringInterruptionPreventsFutureCapture()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(); await backend.SpeechCanceled.Task;
        model.AllowMicrophone = false; backend.AllowSpeechCleanup.TrySetResult(); await recording; await speaking;
        Assert.Equal(0, backend.Captures); Assert.False(model.CanStart);
    }
    [Fact] public async Task LivePartialTextNeverBecomesReviewedTranscriptBeforeRelease()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.Transcript = "keep reviewed words";
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        backend.Progress!.Report(new(VoiceStage.Capturing, "provisional words"));
        for (var attempt = 0; attempt < 100 && model.Partial != "provisional words"; attempt++) await Task.Delay(10);
        Assert.Equal("provisional words", model.Partial); Assert.Equal("keep reviewed words", model.Transcript);
        model.FinishRecording(); await recording; Assert.Empty(model.Partial);
    }
    [Fact] public async Task LateCaptureProgressCannotReopenMicrophoneIndicatorAfterCaptureEnds()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        backend.Progress!.Report(new(VoiceStage.Recognizing));
        for (var attempt = 0; attempt < 100 && model.Stage != VoiceStage.Recognizing; attempt++) await Task.Delay(10);
        Assert.Equal(VoiceStage.Recognizing, model.Stage);
        backend.Progress.Report(new(VoiceStage.Capturing, "late queued hypothesis")); await Task.Delay(30);
        Assert.Equal(VoiceStage.Recognizing, model.Stage); model.Cancel(); await recording;
    }
    [Fact] public async Task AudioOverrunDiscardsTurnWithoutRetryOrTranscriptLoss()
    {
        var backend = new VoiceBackend { Failure = new VoiceException(VoiceFailure.AudioOverrun) }; using var model = await Ready(backend); model.Transcript = "keep reviewed words";
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.FinishRecording(); await recording;
        Assert.Equal("keep reviewed words", model.Transcript); Assert.Equal(1, backend.Captures); Assert.Contains("could not keep up", model.Status);
    }
    [Fact] public async Task DeviceLossNotificationCancelsTurnAndRevokesSelectionAndConsent()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend); model.Transcript = "keep reviewed words";
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        backend.PublishDeviceChange("mic-a", false); await recording.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone); Assert.False(model.CanStart);
        Assert.DoesNotContain(model.Microphones, choice => choice.Id == "mic-a"); Assert.Equal("keep reviewed words", model.Transcript);
        Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task ReconnectionRequiresExplicitRefreshSelectionAndConsent()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        backend.PublishDeviceChange("mic-a", false);
        for (var attempt = 0; attempt < 100 && model.SelectedMicrophone is not null; attempt++) await Task.Delay(10);
        backend.PublishDeviceChange("mic-a", true); await Task.Delay(30);
        Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone); Assert.Equal(0, backend.Captures);
        await model.RefreshAsync(); Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone);
        model.SelectedMicrophone = model.Microphones[0]; model.AllowMicrophone = true;
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        model.FinishRecording(); await recording; Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task UnrelatedDeviceOrDefaultChangesDoNotSwitchOrStopSelectedMicrophone()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task;
        backend.PublishDeviceChange("mic-b", false); backend.PublishDeviceChange("new-default-endpoint", true); await Task.Delay(30);
        Assert.Equal("mic-a", model.SelectedMicrophone?.Id); Assert.True(model.AllowMicrophone); Assert.True(model.IsBusy);
        model.FinishRecording(); await recording; Assert.Equal(1, backend.Captures);
    }
    [Fact] public async Task LateDisconnectStillInvalidatesSelectedMicrophoneAfterRapidReconnect()
    {
        var backend = new VoiceBackend(); using var model = await Ready(backend);
        backend.PublishDeviceChange("mic-a", true, 10); await Task.Delay(30);
        backend.PublishDeviceChange("mic-a", false, 9); await Task.Delay(30);
        Assert.Null(model.SelectedMicrophone); Assert.False(model.AllowMicrophone); Assert.Equal(0, backend.Captures);
    }
    [Fact] public async Task DeviceLossDuringPlaybackInterruptionPreventsPendingCapture()
    {
        var backend = new VoiceBackend { BlockSpeech = true, DelaySpeechCleanup = true }; using var model = await Ready(backend); model.SpeakReplies = true;
        var speaking = model.SpeakAsync("reply"); await backend.Speaking.Task;
        var recording = model.StartRecordingAsync(); await backend.SpeechCanceled.Task;
        backend.PublishDeviceChange("mic-a", false);
        for (var attempt = 0; attempt < 100 && model.SelectedMicrophone is not null; attempt++) await Task.Delay(10);
        Assert.Null(model.SelectedMicrophone); backend.AllowSpeechCleanup.TrySetResult(); await recording; await speaking;
        Assert.Equal(0, backend.Captures); Assert.True(model.IsIdle);
    }
    [Fact] public async Task DisposalUnsubscribesDeviceNotificationsAndIgnoresQueuedEvents()
    {
        var backend = new VoiceBackend(); var model = await Ready(backend); Assert.Equal(1, backend.DeviceSubscribers);
        model.Dispose(); Assert.Equal(0, backend.DeviceSubscribers);
        backend.PublishDeviceChange("mic-a", false); await Task.Delay(20);
        Assert.Equal(0, backend.Captures); Assert.False(model.CanStart);
    }
    [Fact] public async Task DisposeCancelsAndPreventsAnyFurtherRecording()
    {
        var backend = new VoiceBackend(); var model = await Ready(backend);
        var recording = model.StartRecordingAsync(); await backend.Capturing.Task; model.Dispose(); await recording;
        await model.StartRecordingAsync(); Assert.Equal(1, backend.Captures); Assert.False(model.CanStart);
    }
}
