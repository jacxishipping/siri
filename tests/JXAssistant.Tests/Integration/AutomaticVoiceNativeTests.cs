using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using JXAssistant.Core.Voice;
using JXAssistant.Windows;
using Xunit.Abstractions;

namespace JXAssistant.Tests.Integration;

[SupportedOSPlatform("windows10.0.22000")]
public sealed class AutomaticVoiceNativeTests(ITestOutputHelper output)
{
    private sealed class DirectProgress(Action<VoiceUpdate> report) : IProgress<VoiceUpdate>
    {
        public void Report(VoiceUpdate value) => report(value);
    }
    [Fact] public async Task RealInstalledSapiFinalizesAutomaticallyBoundedSynthesizedPcmWithoutPhysicalAudio()
    {
        var installed = SpeechRecognitionEngine.InstalledRecognizers();
        using var synthesizer = new SpeechSynthesizer();
        var match = installed.Select(engine => new
        {
            Engine = engine,
            Voice = synthesizer.GetInstalledVoices().FirstOrDefault(voice => voice.Enabled && voice.VoiceInfo.Culture?.Name == engine.Culture.Name)
        }).FirstOrDefault(candidate => candidate.Voice is not null);
        if (match?.Voice?.VoiceInfo.Name is not { } voiceName)
        {
            output.WriteLine("NOT_EXECUTED: no matching installed desktop recognizer/voice; not native-audio acceptance.");
            return;
        }
        using var generated = new MemoryStream();
        synthesizer.SelectVoice(voiceName);
        synthesizer.SetOutputToAudioStream(generated, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synthesizer.Speak(new Prompt("The computer is ready for a new working day.", SynthesisTextFormat.Text));
        Assert.InRange(generated.Length, 3200, 640000);
        var detector = new SpeechEndpointDetector();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var stream = new SapiPcmStream(timeout.Token, capacity: 960000);
        using var recognizer = new SpeechRecognitionEngine(match.Engine); recognizer.LoadGrammar(new DictationGrammar());
        var confirmed = 0;
        var progress = new DirectProgress(update =>
        {
            if (update.ConfirmedSpeech) { Interlocked.Increment(ref confirmed); detector.ConfirmSpeech(); }
        });
        var recognizing = Task.Run(() => WindowsVoiceService.RecognizeAsync(recognizer, stream, progress, timeout.Token));
        try
        {
            var prefix = SpeechEndpointTests.Pcm(300);
            detector.AcceptPcm16(prefix); Assert.True(stream.TryAppend(prefix));
            var pcm = generated.GetBuffer();
            for (var offset = 0; offset < generated.Length && detector.Reason == VoiceEndpointReason.None; offset += 640)
            {
                var count = Math.Min(640, (int)generated.Length - offset);
                detector.AcceptPcm16(pcm.AsSpan(offset, count)); Assert.True(stream.TryAppend(pcm.AsSpan(offset, count)));
            }
            var silence = SpeechEndpointTests.Pcm(20);
            while (detector.Reason == VoiceEndpointReason.None)
            {
                detector.AcceptPcm16(silence); Assert.True(stream.TryAppend(silence));
            }
            Assert.Equal(VoiceEndpointReason.Silence, detector.Reason);
            Assert.True(detector.SpeechStarted); stream.Complete();
            var text = await recognizing.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.False(string.IsNullOrWhiteSpace(text)); Assert.True(Volatile.Read(ref confirmed) > 0);
            Assert.InRange(stream.Position, 1, 960000);
            output.WriteLine("EXECUTED: real installed SAPI + synthesized in-memory PCM; no microphone, speaker, provider or audio file.");
            output.WriteLine("Recognizer={0}; Voice={1}; Endpoint={2}; AudioMilliseconds={3}; AcceptedSegments={4}; TranscriptCharacters={5}",
                match.Engine.Name, voiceName, detector.Reason, detector.ElapsedMilliseconds, confirmed, text.Length);
            output.WriteLine("This does not verify WASAPI communications initialization, physical acoustics, AEC, noise suppression, wake-word detection or duplex interruption.");
        }
        finally
        {
            timeout.Cancel(); stream.Abort();
            try { await recognizing; } catch (Exception error) when (error is not OutOfMemoryException) { }
            generated.GetBuffer().AsSpan().Clear();
        }
    }
}
