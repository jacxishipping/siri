using System.Runtime.Versioning;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using JXAssistant.Core.Voice;
using JXAssistant.Windows.Voice;
using Xunit.Abstractions;

namespace JXAssistant.Tests.Integration;

[SupportedOSPlatform("windows10.0.22000")]
public sealed class SherpaWakeWordNativeTests(ITestOutputHelper output)
{
    [Fact] public async Task ReviewedProviderDetectsWakePhraseButNotUnrelatedSpeechOrSilence()
    {
        var modelDirectory = Environment.GetEnvironmentVariable("JX_ASSISTANT_WAKE_MODEL_DIR");
        if (string.IsNullOrWhiteSpace(modelDirectory))
            modelDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.artifacts/wake-eval/model"));
        if (!Directory.Exists(modelDirectory))
        {
            output.WriteLine("NOT_EXECUTED: optional verified local KWS model is absent. Set JX_ASSISTANT_WAKE_MODEL_DIR to an independently installed test model.");
            return;
        }
        using var synth = new SpeechSynthesizer();
        var voice = synth.GetInstalledVoices().FirstOrDefault(item => item.Enabled && item.VoiceInfo.Culture?.Name == "en-US");
        if (voice is null)
        {
            output.WriteLine("NOT_EXECUTED: no enabled en-US local SAPI voice for an in-memory fixture.");
            return;
        }
        var voiceName = voice.VoiceInfo.Name ?? throw new InvalidOperationException("The selected SAPI voice has no name.");
        synth.SelectVoice(voiceName);
        var provider = new SherpaWakeWordProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var reviewed = await provider.InspectAsync(modelDirectory, new WakeWordOptions("Hey JX", 50), timeout.Token);
        Assert.Equal("HH EY1 JH EY1 EH1 K S", reviewed.Phonemes);
        var positive = await Detect(provider, reviewed, synth, "Hey J X", timeout.Token);
        var negative = await Detect(provider, reviewed, synth, "The computer is ready for a new working day", timeout.Token);
        var silence = await Detect(provider, reviewed, synth, "", timeout.Token);
        Assert.True(positive);
        Assert.False(negative);
        Assert.False(silence);
        output.WriteLine("EXECUTED: pinned local sherpa provider + installed en-US SAPI generated in-memory PCM. No physical microphone, speaker, AI provider, or raw-audio file.");
        output.WriteLine("Model={0}; voice={1}; phrase={2}; unrelatedSpeech={3}; silence={4}.", reviewed.ModelId, voiceName, reviewed.Options.Phrase, negative, silence);
        output.WriteLine("This small synthetic fixture does not establish real-world false-accept rate, recognition accuracy, power use, physical audio quality, or Windows 11 device behavior.");
    }

    private static async Task<bool> Detect(SherpaWakeWordProvider provider, WakeWordModelReview reviewed, SpeechSynthesizer synth,
        string prompt, CancellationToken token)
    {
        using var generated = new MemoryStream();
        if (prompt.Length != 0)
        {
            synth.SetOutputToAudioStream(generated, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak(prompt);
        }
        Assert.InRange(generated.Length, 0, 640000);
        var speech = generated.ToArray();
        var silence = new byte[3200];
        try
        {
            using var session = await provider.CreateAsync(reviewed, token);
            for (var offset = 0; offset < 16000; offset += 3200)
                if (session.AcceptPcm16(silence.AsSpan(0, 3200), token)) return true;
            for (var offset = 0; offset < speech.Length; offset += 3200)
                if (session.AcceptPcm16(speech.AsSpan(offset, Math.Min(3200, speech.Length - offset)), token)) return true;
            for (var offset = 0; offset < 48000; offset += 3200)
                if (session.AcceptPcm16(silence.AsSpan(0, 3200), token)) return true;
            return false;
        }
        finally
        {
            Array.Clear(speech);
            Array.Clear(silence);
            if (generated.TryGetBuffer(out var buffer)) buffer.AsSpan().Clear();
        }
    }
}
