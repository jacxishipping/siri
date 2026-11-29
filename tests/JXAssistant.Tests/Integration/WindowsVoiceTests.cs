using System.Runtime.Versioning;
using System.Speech.Synthesis;
using System.Speech.Recognition;
using System.Speech.AudioFormat;
using System.Text.Json;
using JXAssistant.Core.Voice;
using JXAssistant.Windows;

namespace JXAssistant.Tests.Integration;

[SupportedOSPlatform("windows10.0.22000")]
public sealed class WindowsVoiceTests
{
    [Fact] public async Task NativeServiceRejectsUnconsentedInputBeforeOpeningDevices()
    {
        using var service = new WindowsVoiceService();
        var error = await Assert.ThrowsAsync<VoiceException>(async () => await service.TranscribeAsync(new("not-a-device", "not-a-recognizer", false),
            Task.CompletedTask, new Progress<VoiceUpdate>(), CancellationToken.None));
        Assert.Equal(VoiceFailure.PermissionDenied, error.Failure);
        var playbackError = await Assert.ThrowsAsync<VoiceException>(() => service.SpeakAsync(new("not-a-voice", "test", 0, false), CancellationToken.None));
        Assert.Equal(VoiceFailure.PermissionDenied, playbackError.Failure);
    }
    [Fact] public async Task PreCanceledVoiceRequestsNeverStartNativeAudio()
    {
        using var service = new WindowsVoiceService();
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.TranscribeAsync(new("not-a-device", "not-a-recognizer", true),
            new TaskCompletionSource().Task, new Progress<VoiceUpdate>(), canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.SpeakAsync(new("not-a-voice", "test", 0, true), canceled.Token));
    }
    [Fact] public async Task ReleasingBeforeNativeSetupNeverOpensAMicrophone()
    {
        using var service = new WindowsVoiceService();
        var error = await Assert.ThrowsAsync<VoiceException>(() => service.TranscribeAsync(new("not-a-device", "not-a-recognizer", true),
            Task.CompletedTask, new Progress<VoiceUpdate>(), CancellationToken.None));
        Assert.Equal(VoiceFailure.NoSpeech, error.Failure);
    }
    [Fact] public async Task NonexistentSelectedMicrophoneDoesNotFallBackToADefaultDevice()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0) return;
        using var service = new WindowsVoiceService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsAsync<VoiceException>(() => service.TranscribeAsync(new("jx-test-invalid-endpoint", installed[0].Id, true),
            new TaskCompletionSource().Task, new Progress<VoiceUpdate>(), timeout.Token));
        Assert.Equal(VoiceFailure.DeviceUnavailable, error.Failure);
    }
    [Fact] public async Task RealSapiRecognizerProcessesSyntheticSilenceWithoutOpeningAMicrophone()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0) return;
        using var recognizer = new SpeechRecognitionEngine(installed[0]);
        recognizer.LoadGrammar(new DictationGrammar());
        using var silence = new MemoryStream(new byte[32000]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var error = await Assert.ThrowsAsync<VoiceException>(() => WindowsVoiceService.RecognizeAsync(recognizer, silence,
            new Progress<VoiceUpdate>(), timeout.Token));
        Assert.Equal(VoiceFailure.NoSpeech, error.Failure);
    }
    [Fact] public async Task RealSapiReadsLivePcmBeforeProducerCompletesWithoutOpeningAMicrophone()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0) return;
        using var recognizer = new SpeechRecognitionEngine(installed[0]); recognizer.LoadGrammar(new DictationGrammar());

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var stream = new SapiPcmStream(timeout.Token);
        var recognizing = Task.Run(() => WindowsVoiceService.RecognizeAsync(recognizer, stream, new Progress<VoiceUpdate>(), timeout.Token));
        Assert.True(stream.TryAppend(new byte[32000]));
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (stream.Position == 0 && !recognizing.IsCompleted && wait.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
        Assert.True(stream.Position > 0, "The real SAPI engine did not consume live PCM before completion.");
        if (recognizing.IsCompleted) await recognizing;
        Assert.False(recognizing.IsCompleted);
        stream.Complete();
        var error = await Assert.ThrowsAsync<VoiceException>(() => recognizing);
        Assert.Equal(VoiceFailure.NoSpeech, error.Failure);
    }
    [Fact] public async Task RealSapiProducesPartialTextBeforeLiveInputEndsUsingGeneratedPcmOnly()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        if (installed.Count == 0) return;
        using var synthesizer = new SpeechSynthesizer();
        var voice = synthesizer.GetInstalledVoices().FirstOrDefault(item => item.Enabled && item.VoiceInfo.Culture?.Name == installed[0].Culture.Name);
        if (voice?.VoiceInfo.Name is not { } name) return;
        using var source = new MemoryStream();
        synthesizer.SelectVoice(name);
        synthesizer.SetOutputToAudioStream(source, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synthesizer.Speak(new Prompt("Speech recognition lets people talk to their computer.", SynthesisTextFormat.Text));
        using var recognizer = new SpeechRecognitionEngine(installed[0]); recognizer.LoadGrammar(new DictationGrammar());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var stream = new SapiPcmStream(timeout.Token, 960000);
        var partial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<VoiceUpdate>(update => { if (!string.IsNullOrWhiteSpace(update.PartialText)) partial.TrySetResult(); });
        var recognizing = Task.Run(() => WindowsVoiceService.RecognizeAsync(recognizer, stream, progress, timeout.Token));
        Assert.True(stream.TryAppend(source.GetBuffer().AsSpan(0, (int)source.Length)));
        Assert.True(stream.TryAppend(new byte[128000]));
        await partial.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(recognizing.IsCompleted);
        var consumedBeforeEnd = stream.Position;
        stream.Complete();
        var text = await recognizing;
        Assert.False(string.IsNullOrWhiteSpace(text));
        source.GetBuffer().AsSpan().Clear();
        var directory = Path.GetFullPath("../../../../../.artifacts/voice", AppContext.BaseDirectory);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "live-pcm-proof.json"), JsonSerializer.Serialize(new
        {
            TimestampUtc = DateTimeOffset.UtcNow, Host = Environment.OSVersion.VersionString,
            Scope = "Actual SAPI recognizes generated PCM speech while producer remains open; no microphone or audible playback",
            BytesConsumedBeforeEnd = consumedBeforeEnd, PartialBeforeEnd = true, FinalTextCharacters = text.Length,
            MicrophoneCaptureTested = false, PhysicalAcousticsTested = false, Windows11Acceptance = false
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
    [Fact] public async Task NativeInventoryAndMemoryOnlySynthesisReportTheirLimitedScope()
    {
        using var service = new WindowsVoiceService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var inventory = await service.InspectAsync(timeout.Token);
        Assert.All(inventory.Microphones, item => Assert.False(string.IsNullOrWhiteSpace(item.Id)));
        Assert.All(inventory.Recognizers, item => Assert.False(string.IsNullOrWhiteSpace(item.Id)));
        var waveBytes = 0L;
        if (inventory.Voices.Count > 0)
        {
            using var synthesizer = new SpeechSynthesizer();
            var voice = synthesizer.GetInstalledVoices().Single(item => item.Enabled && item.VoiceInfo.Id == inventory.Voices[0].Id);
            synthesizer.SelectVoice(Assert.IsType<string>(voice.VoiceInfo.Name));
            using var wave = new MemoryStream();
            synthesizer.SetOutputToWaveStream(wave);
            await Task.Run(() => synthesizer.Speak(new Prompt("J X voice capability check.", SynthesisTextFormat.Text)), timeout.Token);
            waveBytes = wave.Length; Assert.True(waveBytes > 44);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wave.GetBuffer(), 0, 4));
            wave.GetBuffer().AsSpan().Clear();
        }
        var directory = Path.GetFullPath("../../../../../.artifacts/voice", AppContext.BaseDirectory);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "native-capabilities.json"), JsonSerializer.Serialize(new
        {
            Scope = "Real Windows inventory and optional in-memory WAV synthesis only; no recording or audible playback",
            MicrophoneCount = inventory.Microphones.Count, RecognizerCount = inventory.Recognizers.Count,
            VoiceCount = inventory.Voices.Count, MemoryWaveBytes = waveBytes, inventory.Notice, inventory.DeviceNotificationsAvailable,
            MicrophoneCaptureTested = false, SpeakerPlaybackTested = false, RecognitionQualityTested = false,
            Windows11Acceptance = false
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
