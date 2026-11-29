using System.Buffers.Binary;

namespace JXAssistant.Core.Voice;

public enum VoiceCaptureMode { PushToTalk, AutomaticEndpoint }
public enum VoiceEndpointReason { None, Silence, InitialSilence, MaximumDuration }
public enum VoiceProcessing { Unspecified, CommunicationsRequested, AecReferenceAvailable, AecReferenceUnavailable }
public sealed record VoiceEndpointOptions(int InitialSilenceMilliseconds = 8000, int EndSilenceMilliseconds = 1200,
    int MinimumSpeechMilliseconds = 200, int CalibrationMilliseconds = 300, int MaximumMilliseconds = 30000)
{
    public void Validate()
    {
        if (InitialSilenceMilliseconds is < 2000 or > 15000 || EndSilenceMilliseconds is < 600 or > 2500
            || MinimumSpeechMilliseconds is < 100 or > 500 || CalibrationMilliseconds is < 100 or > 500
            || MaximumMilliseconds is < 3000 or > 30000 || InitialSilenceMilliseconds >= MaximumMilliseconds)
            throw new VoiceException(VoiceFailure.InputLimit);
    }
}

public sealed class SpeechEndpointDetector
{
    private const int SamplesPerMillisecond = 16;
    private const int FrameSamples = 320;
    private readonly object synchronization = new();
    private readonly VoiceEndpointOptions options;
    private readonly double[] calibration;
    private int calibrationCount, frameCount, candidateSamples, candidateQuiet;
    private long samples, lastSpeech;
    private double sumSquares, noiseFloor = -60;
    private bool speechStarted, calibrated;
    private VoiceEndpointReason reason;
    public SpeechEndpointDetector(VoiceEndpointOptions? options = null)
    {
        this.options = options ?? new(); this.options.Validate();
        calibration = new double[(this.options.CalibrationMilliseconds + 19) / 20];
    }
    public VoiceEndpointReason Reason { get { lock (synchronization) return reason; } }
    public bool SpeechStarted { get { lock (synchronization) return speechStarted; } }
    public bool IsCalibrated { get { lock (synchronization) return calibrated; } }
    public double NoiseFloorDb { get { lock (synchronization) return noiseFloor; } }
    public long ElapsedMilliseconds { get { lock (synchronization) return samples / SamplesPerMillisecond; } }
    public void ConfirmSpeech()
    {
        lock (synchronization)
        {
            if (reason != VoiceEndpointReason.None) return;
            speechStarted = true; lastSpeech = samples;
        }
    }
    public VoiceEndpointReason AcceptPcm16(ReadOnlySpan<byte> pcm)
    {
        if ((pcm.Length & 1) != 0) throw new VoiceException(VoiceFailure.InputLimit);
        lock (synchronization)
        {
            if (reason != VoiceEndpointReason.None) return reason;
            for (var index = 0; index < pcm.Length; index += 2)
            {
                var sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(index, 2)) / 32768.0;
                samples++; frameCount++; sumSquares += sample * sample;
                if (frameCount == FrameSamples) ProcessFrame();
                if (reason != VoiceEndpointReason.None) break;
            }
            return reason;
        }
    }
    private void ProcessFrame()
    {
        var level = 20 * Math.Log10(Math.Max(1.0 / 32768, Math.Sqrt(sumSquares / FrameSamples)));
        frameCount = 0; sumSquares = 0;
        if (!calibrated)
        {
            calibration[calibrationCount++] = level;
            if (calibrationCount == calibration.Length)
            {
                Array.Sort(calibration);
                noiseFloor = Math.Clamp(calibration[(calibrationCount - 1) / 5], -80, -25);
                Array.Clear(calibration); calibrated = true;
            }
        }
        else
        {
            var active = level >= Math.Max(-48, noiseFloor + 10);
            if (active)
            {
                candidateSamples += FrameSamples; candidateQuiet = 0;
                if (candidateSamples >= options.MinimumSpeechMilliseconds * SamplesPerMillisecond) speechStarted = true;
                if (speechStarted) lastSpeech = samples;
            }
            else
            {
                candidateQuiet += FrameSamples;
                if (candidateQuiet > 100 * SamplesPerMillisecond) candidateSamples = 0;
                noiseFloor = Math.Clamp(noiseFloor * 0.98 + level * 0.02, -80, -25);
            }
        }
        if (samples >= options.MaximumMilliseconds * SamplesPerMillisecond) reason = VoiceEndpointReason.MaximumDuration;
        else if (!speechStarted && samples >= options.InitialSilenceMilliseconds * SamplesPerMillisecond) reason = VoiceEndpointReason.InitialSilence;
        else if (speechStarted && samples - lastSpeech >= options.EndSilenceMilliseconds * SamplesPerMillisecond) reason = VoiceEndpointReason.Silence;
    }
}
