using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Voice;

namespace JXAssistant.App.ViewModels;

public sealed class VoiceViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IVoiceService service;
    private readonly IWakeWordCaptureService? wakeService;
    private readonly IProgress<VoiceDeviceChange> deviceUpdates;
    private readonly Dictionary<string, long> deviceRevisions = new(StringComparer.Ordinal);
    public VoiceViewModel(IVoiceService service)
    {
        this.service = service;
        wakeService = service as IWakeWordCaptureService;
        deviceUpdates = new Progress<VoiceDeviceChange>(ApplyDeviceChange);
        service.DeviceChanged += QueueDeviceChange;
    }
    private void QueueDeviceChange(VoiceDeviceChange change) => deviceUpdates.Report(change);
    private void ApplyDeviceChange(VoiceDeviceChange change)
    {
        if (disposed || change.Sequence <= 0 || change.DeviceId.Length > 2048) return;
        if (deviceRevisions.TryGetValue(change.DeviceId, out var previous) && previous >= change.Sequence
            && (change.Available || SelectedMicrophone?.Id != change.DeviceId)) return;
        if (deviceRevisions.Count >= 128) deviceRevisions.Clear();
        deviceRevisions[change.DeviceId] = Math.Max(previous, change.Sequence);
        if (!change.Available)
        {
            var wasSelected = SelectedMicrophone?.Id == change.DeviceId;
            if (wasSelected)
            {
                Cancel(); AllowWakeListening = false; SelectedMicrophone = null; AllowMicrophone = false;
                Notice = "The selected microphone disconnected or was disabled. This turn was discarded. Refresh and explicitly reselect; recording never resumes automatically.";
                Status = Notice;
            }
            var removed = Microphones.FirstOrDefault(choice => choice.Id == change.DeviceId);
            if (removed is not null) Microphones.Remove(removed);
            if (wasSelected) return;
        }
        Notice = "Audio endpoints changed. Refresh devices to review available inputs. No microphone was switched or started automatically.";
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<VoiceChoice> Microphones { get; } = [];
    public ObservableCollection<VoiceChoice> Recognizers { get; } = [];
    public ObservableCollection<VoiceChoice> Voices { get; } = [];
    private VoiceChoice? microphone;
    private VoiceChoice? recognizer;
    private VoiceChoice? voice;
    private bool microphoneConsent;
    private bool speechConsent;
    private bool disposed;
    private string transcript = "";
    private string partial = "";
    private string notice = "Refresh lists installed audio endpoints and desktop speech engines without recording.";
    private string status = "Microphone off. Voice permissions are session-only.";
    private double rate;
    private VoiceStage stage;
    private int generation;
    private CancellationTokenSource? cancellation;
    private TaskCompletionSource? release;
    private TaskCompletionSource? idle;
    private TaskCompletionSource? recordingIdle;
    private bool interruptingPlayback;
    private bool automaticCapture;
    private bool wakeTurn;
    private bool wakeConsent;
    private bool wakeModelTermsConsent;
    private string wakeModelDirectory = "";
    private string wakePhrase = "Hey JX";
    private double wakeSensitivity = 50;
    private WakeWordModelReview? wakeModelReview;
    private string audioProcessing = "Automatic utterance capture requests Windows communications processing. Effect availability and acoustic quality depend on the endpoint; nothing is listening now.";
    public bool IsAutomaticCapture => automaticCapture;
    public bool HasWakeWordProvider => wakeService is not null;
    public bool IsWakeWordTurn => wakeTurn;
    public bool AllowLocalWakeModelUse
    {
        get => wakeModelTermsConsent;
        set { if (Set(ref wakeModelTermsConsent, value) && !value && wakeTurn) Cancel(); RefreshCommands(); }
    }
    public bool AllowWakeListening
    {
        get => wakeConsent;
        set { if (Set(ref wakeConsent, value) && !value && wakeTurn) Cancel(); RefreshCommands(); }
    }
    public string WakeModelDirectory
    {
        get => wakeModelDirectory;
        set { if (Set(ref wakeModelDirectory, value ?? "")) InvalidateWakeReview(); }
    }
    public string WakePhrase
    {
        get => wakePhrase;
        set { if (Set(ref wakePhrase, value ?? "")) InvalidateWakeReview(); }
    }
    public double WakeSensitivity
    {
        get => wakeSensitivity;
        set { if (!double.IsFinite(value)) return; var normalized = Math.Clamp(Math.Round(value), 0, 100); if (Set(ref wakeSensitivity, normalized)) InvalidateWakeReview(); }
    }
    public WakeWordModelReview? WakeModelReview { get => wakeModelReview; private set { if (Set(ref wakeModelReview, value)) RefreshCommands(); } }
    public string WakeModelDisclosure => WakeModelReview is null ? "No local wake model has been verified. Choose a model folder and inspect it; model weights are not downloaded automatically." : $"Verified local {WakeModelReview.ModelId}; phrase: {WakeModelReview.Options.Phrase}; sensitivity: {WakeModelReview.Options.Sensitivity}; verified file SHA-256 hashes: {WakeModelReview.Fingerprint}. Review model terms separately.";
    public bool CanInspectWakeModel => IsIdle && wakeService is not null && WakeModelDirectory.Length is > 0 and <= 180;
    public bool CanStartWakeListening => IsIdle && wakeService is not null && AllowMicrophone && AllowWakeListening && AllowLocalWakeModelUse && SelectedMicrophone is not null && SelectedRecognizer is not null && WakeModelReview is { } review && review.Options == CurrentWakeOptions();
    public string AudioProcessingNotice { get => audioProcessing; private set => Set(ref audioProcessing, value); }
    public Task WhenIdle => recordingIdle?.Task ?? idle?.Task ?? Task.CompletedTask;
    public long InterruptionVersion { get; private set; }
    public VoiceStage Stage { get => stage; private set { if (Set(ref stage, value)) RefreshCommands(); } }
    public bool IsIdle => Stage == VoiceStage.Idle && recordingIdle is null && !disposed;
    public bool IsBusy => Stage != VoiceStage.Idle || recordingIdle is not null;
    public string ActivityLabel => Stage switch
    {
        VoiceStage.Starting => "Opening selected microphone",
        VoiceStage.WakeListening => "Wake phrase monitoring; microphone active; local processing; maximum 15 minutes",
        VoiceStage.Calibrating => "Microphone active: measuring ambient audio",
        VoiceStage.Capturing => automaticCapture ? "Microphone recording; automatic pause detection (maximum 30 seconds)" : "Microphone recording (maximum 30 seconds)",
        VoiceStage.Recognizing => "Recognizing; microphone capture ended",
        VoiceStage.Speaking => "Speaking; microphone off",
        VoiceStage.Inspecting => "Checking speech devices; microphone off",
        _ => interruptingPlayback ? "Finishing playback before microphone capture" : "Microphone off"
    };
    public bool CanStart => !disposed && recordingIdle is null && (Stage is VoiceStage.Idle or VoiceStage.Speaking) && AllowMicrophone && SelectedMicrophone is not null && SelectedRecognizer is not null;
    public bool CanFinish => interruptingPlayback || Stage is VoiceStage.Starting or VoiceStage.Capturing or VoiceStage.Calibrating;
    public bool CanHold => !automaticCapture && (CanStart || CanFinish);
    public bool CanSpeak => IsIdle && SpeakReplies && SelectedVoice is not null;
    public string Transcript { get => transcript; set { Set(ref transcript, value); } }
    public string Partial { get => partial; private set => Set(ref partial, value); }
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public double Rate { get => rate; set => Set(ref rate, value); }
    public VoiceChoice? SelectedMicrophone
    {
        get => microphone;
        set { if (Set(ref microphone, value)) { AudioProcessingNotice = "Processing has not been checked for this microphone. A new capture requires explicit selection, session consent and Start."; AllowMicrophone = false; if (CanFinish || Stage == VoiceStage.Recognizing || wakeTurn) Cancel(); RefreshCommands(); } }
    }
    public VoiceChoice? SelectedRecognizer
    {
        get => recognizer;
        set { if (Set(ref recognizer, value)) { if (CanFinish || Stage == VoiceStage.Recognizing || wakeTurn) Cancel(); RefreshCommands(); } }
    }
    public VoiceChoice? SelectedVoice
    {
        get => voice;
        set { if (Set(ref voice, value)) { if (Stage == VoiceStage.Speaking) Cancel(); RefreshCommands(); } }
    }
    public bool AllowMicrophone
    {
        get => microphoneConsent;
        set { if (Set(ref microphoneConsent, value)) { if (!value && (CanFinish || Stage == VoiceStage.Recognizing || wakeTurn)) Cancel(); RefreshCommands(); } }
    }
    public bool SpeakReplies
    {
        get => speechConsent;
        set { if (Set(ref speechConsent, value)) { if (!value && Stage == VoiceStage.Speaking) Cancel(); RefreshCommands(); } }
    }

    private WakeWordOptions CurrentWakeOptions() => new(WakePhrase, double.IsFinite(WakeSensitivity) ? (int)Math.Clamp(WakeSensitivity, 0, 100) : 50);
    private void InvalidateWakeReview()
    {
        WakeModelReview = null; AllowWakeListening = false; AllowLocalWakeModelUse = false;
        if (wakeTurn) Cancel();
    }

    public async Task InspectWakeWordModelAsync(CancellationToken token = default)
    {
        if (!CanInspectWakeModel || wakeService is null) return;
        AllowWakeListening = false; AllowLocalWakeModelUse = false; WakeModelReview = null;
        using var request = Begin(VoiceStage.Inspecting, token);
        try
        {
            var options = CurrentWakeOptions();
            WakeModelReview = await wakeService.InspectWakeWordModelAsync(WakeModelDirectory, options, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Status = "Local wake model verified for this exact phrase and sensitivity. Microphone remains off until model terms and the separate session permissions are accepted and monitoring is started.";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { WakeModelReview = null; Status = SafeStatus(error); }
        finally { End(); }
    }
    public Task StartWakeListeningAsync(CancellationToken token = default)
    {
        if (!CanStartWakeListening || WakeModelReview is null)
        { Status = "Choose the microphone and dictation engine, verify a local wake model, and enable microphone, wake-word and model-use permissions for this session."; return Task.CompletedTask; }
        return StartInputAsync(true, token, WakeModelReview);
    }

    public async Task RefreshAsync(CancellationToken token = default)
    {
        if (!IsIdle) return;
        using var request = Begin(VoiceStage.Inspecting, token);
        try
        {
            var inventory = await service.InspectAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            var previousMicrophone = microphone?.Id;
            var previousRecognizer = recognizer?.Id;
            var previousVoice = voice?.Id;
            AllowMicrophone = false; AllowWakeListening = false;
            Microphones.Clear(); Recognizers.Clear(); Voices.Clear();
            foreach (var choice in inventory.Microphones) Microphones.Add(choice);
            foreach (var choice in inventory.Recognizers) Recognizers.Add(choice);
            foreach (var choice in inventory.Voices) Voices.Add(choice);
            SelectedMicrophone = Microphones.FirstOrDefault(choice => choice.Id == previousMicrophone);
            SelectedRecognizer = Recognizers.FirstOrDefault(choice => choice.Id == previousRecognizer) ?? Recognizers.FirstOrDefault();
            SelectedVoice = Voices.FirstOrDefault(choice => choice.Id == previousVoice) ?? Voices.FirstOrDefault();
            Notice = inventory.Notice;
            Status = "Inventory refreshed without recording. Select a microphone, then allow access for this session.";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status = SafeStatus(error); }
        finally { End(); }
    }

    public Task StartRecordingAsync(CancellationToken token = default) => StartInputAsync(false, token);
    public Task StartUtteranceAsync(CancellationToken token = default) => StartInputAsync(true, token);
    private async Task StartInputAsync(bool automatic, CancellationToken token, WakeWordModelReview? wakeModel = null)
    {
        if (wakeModel is null ? !CanStart : !CanStartWakeListening) { Status = "Select the requested devices and explicitly enable the required session permissions first. Wait if another voice operation is stopping."; return; }
        var previousIdle = idle?.Task ?? Task.CompletedTask;
        var wasSpeaking = Stage == VoiceStage.Speaking;
        var recordingCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recordingIdle = recordingCompletion;
        automaticCapture = automatic; RefreshCommands();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        release = finish;
        CancellationTokenSource? request = null;
        var ownsOperation = false;
        try
        {
            if (wasSpeaking)
            {
                interruptingPlayback = true;
                var interruption = ++InterruptionVersion;
                cancellation?.Cancel();
                Status = "Stopping playback before opening the microphone. Release cancels this pending capture.";
                RefreshCommands();
                await previousIdle.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (disposed || interruption != InterruptionVersion) return;
            }
            token.ThrowIfCancellationRequested();
            if (finish.Task.IsCompleted)
            { Status = "Released before microphone capture began. No recording was started."; return; }
            if (disposed || !AllowMicrophone || SelectedMicrophone is null || SelectedRecognizer is null) return;
            var input = new VoiceInput(SelectedMicrophone.Id, SelectedRecognizer.Id, AllowMicrophone,
                automatic ? VoiceCaptureMode.AutomaticEndpoint : VoiceCaptureMode.PushToTalk);
            input.Validate();
            wakeTurn = wakeModel is not null; RefreshCommands();
            request = Begin(wakeModel is null ? VoiceStage.Starting : VoiceStage.WakeListening, token);
            ownsOperation = true; interruptingPlayback = false; RefreshCommands();
            var currentGeneration = generation;
            Partial = "";
            Status = wakeModel is null ? "Opening the selected microphone. Release or Finish ends capture; Stop discards it." : "Opening the selected microphone for local-only wake detection. No audio is sent or recorded to disk.";
            var captureEnded = false;
            var calibrationEnded = false;
            var endpointReason = VoiceEndpointReason.None;
            AudioProcessingNotice = wakeModel is null
                ? automatic ? "Requesting Windows communications capture. No unprocessed fallback is used if initialization fails." : "Manual push-to-talk capture. No automatic endpoint or communications processing was requested."
                : "Wake phrase detection is local-only. A match starts one utterance with the selected Windows dictation engine; verify its processing terms. Nothing is sent, and the mic closes at the endpoint.";
            IProgress<VoiceUpdate> CreateProgress(int expectedGeneration, CancellationTokenSource activeRequest)
                => new Progress<VoiceUpdate>(update =>
                {
                    if (disposed || generation != expectedGeneration || activeRequest.IsCancellationRequested || Stage == VoiceStage.Idle) return;
                    if (update.Stage is not (VoiceStage.WakeListening or VoiceStage.Calibrating or VoiceStage.Capturing or VoiceStage.Recognizing)) return;
                    if (update.PartialText is null || update.PartialText.Length > 16000 || !Enum.IsDefined(update.Processing) || !Enum.IsDefined(update.Endpoint)) { Cancel(); return; }
                    if (update.Stage == VoiceStage.Recognizing) captureEnded = true;
                    if (update.Stage == VoiceStage.Capturing) calibrationEnded = true;
                    if (update.Endpoint != VoiceEndpointReason.None && Enum.IsDefined(update.Endpoint)) endpointReason = update.Endpoint;
                    Stage = captureEnded ? VoiceStage.Recognizing : calibrationEnded && update.Stage == VoiceStage.Calibrating ? VoiceStage.Capturing : update.Stage;
                    Partial = update.PartialText;
                    if (automatic && update.Stage != VoiceStage.WakeListening && update.Processing != VoiceProcessing.Unspecified) AudioProcessingNotice = update.Processing switch
                    {
                        VoiceProcessing.AecReferenceAvailable => "Last automatic capture: Windows communications processing was requested; that endpoint exposes an AEC reference control. Noise/echo suppression and acoustic quality are not verified. Playback is stopped before capture; this is not duplex barge-in.",
                        VoiceProcessing.AecReferenceUnavailable => "Last automatic capture: Windows communications processing was requested; no AEC reference control is exposed by that endpoint. This does not prove that all echo/noise effects are absent or enabled. No acoustic quality claim or duplex barge-in.",
                        _ => "Last automatic capture: Windows communications processing was requested. Actual noise/echo effect availability and acoustic quality are unverified; no unprocessed fallback or duplex barge-in is offered."
                    };
                    Status = Stage switch
                    {
                        VoiceStage.WakeListening => "Wake phrase listening; the detector processes audio locally. After a match, the selected Windows dictation engine receives one utterance; verify its processing terms. Review before adding; Stop or leave this page to cancel.",
                        VoiceStage.Calibrating => "Microphone active: measuring the ambient level briefly. Speak after calibration; audio remains local and is not sent.",
                        VoiceStage.Capturing when automatic => "Recording one utterance. A pause ends capture automatically; no-speech timeout is 8 seconds and the hard limit is 30 seconds. Finish can end sooner; Stop discards this turn.",
                        VoiceStage.Capturing => "Recording and recognizing the selected microphone (maximum 30 seconds). Live text is provisional. Release or Finish to finalize.",
                        _ => "Microphone capture ended. Finalizing recognition; provisional text is not sent."
                    };
                });
            var progress = CreateProgress(currentGeneration, request);
            if (wakeModel is not null)
            {
                if (wakeService is null) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
                var selectedMicrophoneId = input.MicrophoneId;
                var selectedRecognizerId = input.RecognizerId;
                var detection = await wakeService.WaitForWakeWordAsync(new(selectedMicrophoneId, wakeModel, AllowMicrophone, AllowWakeListening, AllowLocalWakeModelUse), progress, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (!AllowMicrophone || !AllowWakeListening || !AllowLocalWakeModelUse || SelectedMicrophone?.Id != selectedMicrophoneId
                    || SelectedRecognizer?.Id != selectedRecognizerId || WakeModelReview != wakeModel)
                    throw new OperationCanceledException(request.Token);
                Status = $"Wake phrase “{detection.Phrase}” detected locally. Starting one utterance with the selected Windows dictation engine; verify its processing terms. Review before adding. Nothing will be sent to JX.";
                End(); request.Dispose();
                request = Begin(VoiceStage.Starting, token);
                currentGeneration = generation; progress = CreateProgress(currentGeneration, request);
                captureEnded = false; calibrationEnded = false; endpointReason = VoiceEndpointReason.None;
            }
            var result = await service.TranscribeAsync(input, finish.Task, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(result)) throw new VoiceException(VoiceFailure.NoSpeech);
            var combined = string.IsNullOrWhiteSpace(Transcript) ? result : Transcript + Environment.NewLine + result;
            if (combined.Length > 16000) throw new VoiceException(VoiceFailure.InputLimit);
            Transcript = combined;
            Status = wakeModel is not null
                ? "Wake phrase recognized and one transcript is ready. Review it before adding it to Message; nothing was sent to JX."
                : endpointReason == VoiceEndpointReason.Silence
                ? "Transcription ready after the detected pause. The microphone is off. Review it, then add it to Message; nothing was sent to AI."
                : "Transcription ready. Review it, then add it to Message. Nothing has been sent to AI.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is VoiceException { Failure: VoiceFailure.DeviceUnavailable }) { AllowMicrophone = false; SelectedMicrophone = null; }
            if (error is VoiceException { Failure: VoiceFailure.RecognitionUnavailable }) SelectedRecognizer = null;
            Status = wakeModel is not null && error is VoiceException { Failure: VoiceFailure.InputLimit }
                ? "The wake monitor or one-utterance dictation reached its time bound. Monitoring stopped and this turn was discarded; nothing was sent."
                : automatic && error is VoiceException { Failure: VoiceFailure.InputLimit }
                    ? "Automatic utterance capture reached its time or input bound. This turn was discarded rather than accepting a clipped utterance. Shorten it and explicitly try again; nothing was sent."
                    : SafeStatus(error);
        }
        finally
        {
            if (ownsOperation) End();
            else if (wasSpeaking) await previousIdle;
            request?.Dispose();
            Partial = ""; release = null; interruptingPlayback = false;
            recordingIdle = null; automaticCapture = false; wakeTurn = false; recordingCompletion.TrySetResult(); RefreshCommands();
        }
    }

    public void FinishRecording() => release?.TrySetResult();

    public async Task SpeakAsync(string text, CancellationToken token = default)
    {
        if (!CanSpeak) return;
        using var request = Begin(VoiceStage.Speaking, token);
        try
        {
            if (!double.IsFinite(Rate) || Rate != Math.Truncate(Rate) || Rate is < -5 or > 5)
                throw new VoiceException(VoiceFailure.InputLimit);
            Status = "Speaking through the Windows default playback device. Stop ends playback.";
            var output = new VoiceOutput(SelectedVoice!.Id, text, (int)Rate, SpeakReplies);
            output.Validate();
            await service.SpeakAsync(output, request.Token);
            request.Token.ThrowIfCancellationRequested();
            Status = "Playback complete. The microphone is off.";
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Status = SafeStatus(error); }
        finally { End(); }
    }

    public Task SpeakCompletedReplyAsync(ConversationEntry? reply, long interruptionVersion, CancellationToken token = default)
    {
        if (interruptionVersion != InterruptionVersion || reply is not { Sender: "JX", State: "Complete" }) return Task.CompletedTask;
        return SpeakAsync(reply.Content, token);
    }

    public bool AddToConversation(ConversationViewModel conversation)
    {
        if (!IsIdle || !conversation.IsIdle || string.IsNullOrWhiteSpace(Transcript)) return false;
        var combined = string.IsNullOrEmpty(conversation.Draft) ? Transcript : conversation.Draft + Environment.NewLine + Transcript;
        if (combined.Length > 16000) { Status = "The combined Message exceeds 16,000 characters. Shorten it before adding the transcript."; return false; }
        conversation.Draft = combined;
        Transcript = "";
        Status = "Transcript added to Message without sending. Review the destination and press Send when ready.";
        return true;
    }

    public void Cancel()
    {
        InterruptionVersion++;
        release?.TrySetCanceled();
        if (cancellation is null) return;
        cancellation.Cancel();
        Partial = "";
        Status = "Stopping voice. The current recording or playback will not be resumed automatically.";
    }

    private CancellationTokenSource Begin(VoiceStage next, CancellationToken token)
    {
        generation++;
        idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Stage = next;
        return cancellation;
    }
    private void End()
    {
        generation++;
        cancellation = null;
        Stage = VoiceStage.Idle;
        idle?.TrySetResult();
        idle = null;
    }
    private static string SafeStatus(Exception error) => error switch
    {
        OperationCanceledException => "Voice stopped. This attempt's audio/transcription was discarded; no automatic retry or sending.",
        VoiceException { Failure: VoiceFailure.PermissionDenied } => "Microphone access was not allowed. Check session consent and Windows Settings > Privacy & security > Microphone > desktop app access.",
        VoiceException { Failure: VoiceFailure.DeviceUnavailable } => "The selected microphone is unavailable or disconnected. This turn was discarded. Refresh and explicitly select a device; no fallback microphone was opened.",
        VoiceException { Failure: VoiceFailure.RecognitionUnavailable } => "The selected desktop dictation recognizer is unavailable. Refresh and choose an installed language/engine. No language pack is installed automatically.",
        VoiceException { Failure: VoiceFailure.SpeechUnavailable } => "The selected desktop speech voice or playback endpoint is unavailable. Check Windows audio settings, then refresh voices.",
        VoiceException { Failure: VoiceFailure.NoSpeech } => "No sufficiently clear speech was recognized. Check microphone/language, allow a brief quiet calibration in automatic mode, and explicitly try again.",
        VoiceException { Failure: VoiceFailure.InputLimit } => "The voice input or playback limit was exceeded. Keep transcripts within 16,000 characters and spoken replies within 4,000; speech rate must be a whole number from -5 to 5.",
        VoiceException { Failure: VoiceFailure.AudioOverrun } => "Speech recognition could not keep up with capture. The turn was discarded rather than dropping audio. Stop other heavy work and try a shorter turn.",
        VoiceException { Failure: VoiceFailure.WakeModelUnavailable } => "The local wake model is missing, changed, inaccessible, or outside the supported local folder. Nothing was downloaded. Verify the folder and inspect it again.",
        VoiceException { Failure: VoiceFailure.WakePhraseUnsupported } => "The local English pronunciation dictionary does not support part of this phrase. Choose a supported English phrase or spelling; no microphone was opened.",
        VoiceException { Failure: VoiceFailure.ProcessingUnavailable } => "Automatic capture could not initialize the requested Windows communications pipeline. No unprocessed fallback was opened. Check the endpoint/settings or explicitly choose manual push-to-talk.",
        VoiceException { Failure: VoiceFailure.Busy } => "Another voice operation is still stopping. Wait before trying again.",
        _ => "Voice could not complete. Check the selected devices and installed Windows desktop speech engines. No raw error details or audio were saved."
    };
    private void RefreshCommands()
    {
        foreach (var name in new[] { nameof(IsIdle), nameof(IsBusy), nameof(ActivityLabel), nameof(CanStart), nameof(CanStartWakeListening), nameof(CanInspectWakeModel), nameof(AllowLocalWakeModelUse), nameof(CanFinish), nameof(CanHold), nameof(CanSpeak), nameof(IsAutomaticCapture), nameof(IsWakeWordTurn), nameof(WakeModelDisclosure) })
            PropertyChanged?.Invoke(this, new(name));
    }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; PropertyChanged?.Invoke(this, new(name)); return true;
    }
    public void Dispose() { if (disposed) return; Cancel(); disposed = true; service.DeviceChanged -= QueueDeviceChange; RefreshCommands(); }
}
