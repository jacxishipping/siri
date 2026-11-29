using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using JXAssistant.Core.Voice;

namespace JXAssistant.App.ViewModels;

public sealed class VoiceViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IVoiceService service;
    private readonly IProgress<VoiceDeviceChange> deviceUpdates;
    private readonly Dictionary<string, long> deviceRevisions = new(StringComparer.Ordinal);
    public VoiceViewModel(IVoiceService service)
    {
        this.service = service;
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
                Cancel(); SelectedMicrophone = null; AllowMicrophone = false;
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
    public Task WhenIdle => recordingIdle?.Task ?? idle?.Task ?? Task.CompletedTask;
    public long InterruptionVersion { get; private set; }
    public VoiceStage Stage { get => stage; private set { if (Set(ref stage, value)) RefreshCommands(); } }
    public bool IsIdle => Stage == VoiceStage.Idle && recordingIdle is null && !disposed;
    public bool IsBusy => Stage != VoiceStage.Idle || recordingIdle is not null;
    public string ActivityLabel => Stage switch
    {
        VoiceStage.Starting => "Opening selected microphone",
        VoiceStage.Capturing => "Microphone recording (maximum 30 seconds)",
        VoiceStage.Recognizing => "Recognizing; microphone capture ended",
        VoiceStage.Speaking => "Speaking; microphone off",
        VoiceStage.Inspecting => "Checking speech devices; microphone off",
        _ => interruptingPlayback ? "Finishing playback before microphone capture" : "Microphone off"
    };
    public bool CanStart => !disposed && recordingIdle is null && (Stage is VoiceStage.Idle or VoiceStage.Speaking) && AllowMicrophone && SelectedMicrophone is not null && SelectedRecognizer is not null;
    public bool CanFinish => interruptingPlayback || Stage is VoiceStage.Starting or VoiceStage.Capturing;
    public bool CanHold => CanStart || CanFinish;
    public bool CanSpeak => IsIdle && SpeakReplies && SelectedVoice is not null;
    public string Transcript { get => transcript; set { Set(ref transcript, value); } }
    public string Partial { get => partial; private set => Set(ref partial, value); }
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public double Rate { get => rate; set => Set(ref rate, value); }
    public VoiceChoice? SelectedMicrophone
    {
        get => microphone;
        set { if (Set(ref microphone, value)) { AllowMicrophone = false; if (CanFinish || Stage == VoiceStage.Recognizing) Cancel(); RefreshCommands(); } }
    }
    public VoiceChoice? SelectedRecognizer
    {
        get => recognizer;
        set { if (Set(ref recognizer, value)) { if (CanFinish || Stage == VoiceStage.Recognizing) Cancel(); RefreshCommands(); } }
    }
    public VoiceChoice? SelectedVoice
    {
        get => voice;
        set { if (Set(ref voice, value)) { if (Stage == VoiceStage.Speaking) Cancel(); RefreshCommands(); } }
    }
    public bool AllowMicrophone
    {
        get => microphoneConsent;
        set { if (Set(ref microphoneConsent, value)) { if (!value && (CanFinish || Stage == VoiceStage.Recognizing)) Cancel(); RefreshCommands(); } }
    }
    public bool SpeakReplies
    {
        get => speechConsent;
        set { if (Set(ref speechConsent, value)) { if (!value && Stage == VoiceStage.Speaking) Cancel(); RefreshCommands(); } }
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
            AllowMicrophone = false;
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

    public async Task StartRecordingAsync(CancellationToken token = default)
    {
        if (!CanStart) { Status = "Select a microphone and installed recognizer, and enable microphone access first. Wait if another recording is stopping."; return; }
        var previousIdle = idle?.Task ?? Task.CompletedTask;
        var wasSpeaking = Stage == VoiceStage.Speaking;
        var recordingCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recordingIdle = recordingCompletion;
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
            var input = new VoiceInput(SelectedMicrophone.Id, SelectedRecognizer.Id, AllowMicrophone);
            input.Validate();
            request = Begin(VoiceStage.Starting, token);
            ownsOperation = true; interruptingPlayback = false; RefreshCommands();
            var currentGeneration = generation;
            Partial = "";
            Status = "Opening the selected microphone. Release or Finish ends capture; Stop discards it.";
            var captureEnded = false;
            var progress = new Progress<VoiceUpdate>(update =>
            {
                if (disposed || generation != currentGeneration || request.IsCancellationRequested || Stage == VoiceStage.Idle) return;
                if (update.Stage == VoiceStage.Recognizing) captureEnded = true;
                Stage = captureEnded ? VoiceStage.Recognizing : update.Stage;
                Partial = update.PartialText;
                Status = Stage == VoiceStage.Capturing
                    ? "Recording and recognizing the selected microphone (maximum 30 seconds). Live text is provisional. Release or Finish to finalize."
                    : "Microphone capture ended. Finalizing recognition; provisional text is not sent.";
            });
            var result = await service.TranscribeAsync(input, finish.Task, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(result)) throw new VoiceException(VoiceFailure.NoSpeech);
            var combined = string.IsNullOrWhiteSpace(Transcript) ? result : Transcript + Environment.NewLine + result;
            if (combined.Length > 16000) throw new VoiceException(VoiceFailure.InputLimit);
            Transcript = combined;
            Status = "Transcription ready. Review it, then add it to Message. Nothing has been sent to AI.";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (error is VoiceException { Failure: VoiceFailure.DeviceUnavailable }) { AllowMicrophone = false; SelectedMicrophone = null; }
            if (error is VoiceException { Failure: VoiceFailure.RecognitionUnavailable }) SelectedRecognizer = null;
            Status = SafeStatus(error);
        }
        finally
        {
            if (ownsOperation) End();
            else if (wasSpeaking) await previousIdle;
            request?.Dispose();
            Partial = ""; release = null; interruptingPlayback = false;
            recordingIdle = null; recordingCompletion.TrySetResult(); RefreshCommands();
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
        VoiceException { Failure: VoiceFailure.NoSpeech } => "No sufficiently clear speech was recognized. Check microphone/language, hold longer and try again.",
        VoiceException { Failure: VoiceFailure.InputLimit } => "The voice input or playback limit was exceeded. Keep transcripts within 16,000 characters and spoken replies within 4,000; speech rate must be a whole number from -5 to 5.",
        VoiceException { Failure: VoiceFailure.AudioOverrun } => "Speech recognition could not keep up with capture. The turn was discarded rather than dropping audio. Stop other heavy work and try a shorter turn.",
        VoiceException { Failure: VoiceFailure.Busy } => "Another voice operation is still stopping. Wait before trying again.",
        _ => "Voice could not complete. Check the selected devices and installed Windows desktop speech engines. No raw error details or audio were saved."
    };
    private void RefreshCommands()
    {
        foreach (var name in new[] { nameof(IsIdle), nameof(IsBusy), nameof(ActivityLabel), nameof(CanStart), nameof(CanFinish), nameof(CanHold), nameof(CanSpeak) })
            PropertyChanged?.Invoke(this, new(name));
    }
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; PropertyChanged?.Invoke(this, new(name)); return true;
    }
    public void Dispose() { if (disposed) return; Cancel(); disposed = true; service.DeviceChanged -= QueueDeviceChange; RefreshCommands(); }
}
