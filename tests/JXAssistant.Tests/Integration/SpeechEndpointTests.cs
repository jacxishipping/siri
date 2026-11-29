using System.Buffers.Binary;
using JXAssistant.Core.Voice;

namespace JXAssistant.Tests.Integration;

public sealed class SpeechEndpointTests
{
    internal static byte[] Pcm(int milliseconds, double amplitude = 0, double frequency = 220)
    {
        var data = new byte[milliseconds * 32];
        for (var sample = 0; sample < milliseconds * 16; sample++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(sample * 2, 2), (short)(Math.Sin(2 * Math.PI * frequency * sample / 16000) * amplitude * 32767));
        return data;
    }
    [Fact] public void SilenceEndsWithoutClaimingSpeech()
    {
        var detector = new SpeechEndpointDetector(); Assert.Equal(VoiceEndpointReason.InitialSilence, detector.AcceptPcm16(Pcm(8000))); Assert.False(detector.SpeechStarted); Assert.Equal(8000, detector.ElapsedMilliseconds);
    }
    [Fact] public void SpeechThenTailSilenceAutomaticallyEnds()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300)); Assert.True(detector.IsCalibrated);
        detector.AcceptPcm16(Pcm(600, 0.3)); Assert.True(detector.SpeechStarted); Assert.Equal(VoiceEndpointReason.None, detector.AcceptPcm16(Pcm(1180)));
        Assert.Equal(VoiceEndpointReason.Silence, detector.AcceptPcm16(Pcm(20))); Assert.Equal(2100, detector.ElapsedMilliseconds);
    }
    [Fact] public void BriefPausesDoNotTruncateAContinuingUtterance()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300)); detector.AcceptPcm16(Pcm(400, 0.3)); detector.AcceptPcm16(Pcm(800));
        Assert.Equal(VoiceEndpointReason.None, detector.AcceptPcm16(Pcm(400, 0.3))); Assert.Equal(VoiceEndpointReason.Silence, detector.AcceptPcm16(Pcm(1200)));
    }
    [Fact] public void ShortImpulseDoesNotBecomeAnUtterance()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300));
        for (var index = 0; index < 10; index++) { detector.AcceptPcm16(Pcm(40, 0.8)); detector.AcceptPcm16(Pcm(240)); }
        Assert.False(detector.SpeechStarted); Assert.Equal(VoiceEndpointReason.None, detector.Reason);
    }
    [Fact] public void StationaryCalibrationNoiseDoesNotCountAsSpeech()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300, 0.02));
        Assert.Equal(VoiceEndpointReason.InitialSilence, detector.AcceptPcm16(Pcm(7700, 0.02))); Assert.False(detector.SpeechStarted); Assert.InRange(detector.NoiseFloorDb, -39, -35);
    }
    [Fact] public void SpeechAboveMeasuredNoiseEndsAfterNoiseReturns()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300, 0.01)); detector.AcceptPcm16(Pcm(800, 0.3));
        Assert.True(detector.SpeechStarted); Assert.Equal(VoiceEndpointReason.Silence, detector.AcceptPcm16(Pcm(1200, 0.01)));
    }
    [Fact] public void ConfirmedRecognitionCanMarkQuietSpeechWithoutChangingAuthority()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300)); detector.AcceptPcm16(Pcm(500, 0.001)); Assert.False(detector.SpeechStarted);
        detector.ConfirmSpeech(); Assert.True(detector.SpeechStarted); detector.AcceptPcm16(Pcm(800)); detector.ConfirmSpeech();
        Assert.Equal(VoiceEndpointReason.None, detector.AcceptPcm16(Pcm(1180))); Assert.Equal(VoiceEndpointReason.Silence, detector.AcceptPcm16(Pcm(20)));
    }
    [Fact] public void MaximumDurationIsAHardBoundNotSuccessfulSilence()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(300));
        Assert.Equal(VoiceEndpointReason.MaximumDuration, detector.AcceptPcm16(Pcm(31000, 0.3))); Assert.Equal(30000, detector.ElapsedMilliseconds);
    }
    [Fact] public void TerminalDecisionCannotBeRevivedByLateRecognitionOrMoreAudio()
    {
        var detector = new SpeechEndpointDetector(); detector.AcceptPcm16(Pcm(8000)); detector.ConfirmSpeech(); detector.AcceptPcm16(Pcm(1000, 0.9));
        Assert.False(detector.SpeechStarted); Assert.Equal(8000, detector.ElapsedMilliseconds); Assert.Equal(VoiceEndpointReason.InitialSilence, detector.Reason);
    }
    [Theory] [InlineData(2)] [InlineData(34)] [InlineData(640)] [InlineData(2046)]
    public void PacketBoundariesDoNotChangeDecisions(int bytes)
    {
        var detector = new SpeechEndpointDetector(); var data = Pcm(300).Concat(Pcm(500, 0.3)).Concat(Pcm(1200)).ToArray();
        for (var offset = 0; offset < data.Length; offset += bytes) detector.AcceptPcm16(data.AsSpan(offset, Math.Min(bytes, data.Length - offset)));
        Assert.Equal(VoiceEndpointReason.Silence, detector.Reason); Assert.Equal(2000, detector.ElapsedMilliseconds);
    }
    [Fact] public void OddPcmPacketFailsBeforeChangingDetector()
    {
        var detector = new SpeechEndpointDetector(); var error = Assert.Throws<VoiceException>(() => detector.AcceptPcm16(new byte[3])); Assert.Equal(VoiceFailure.InputLimit, error.Failure); Assert.Equal(0, detector.ElapsedMilliseconds);
    }
    [Theory] [InlineData(0)] [InlineData(1999)] [InlineData(15001)]
    public void InvalidInitialTimeoutIsRejected(int milliseconds) => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(InitialSilenceMilliseconds: milliseconds)));
    [Theory] [InlineData(0)] [InlineData(599)] [InlineData(2501)]
    public void InvalidTailIsRejected(int milliseconds) => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(EndSilenceMilliseconds: milliseconds)));
    [Theory] [InlineData(99)] [InlineData(501)]
    public void InvalidMinimumSpeechIsRejected(int milliseconds) => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(MinimumSpeechMilliseconds: milliseconds)));
    [Theory] [InlineData(99)] [InlineData(501)]
    public void InvalidCalibrationIsRejected(int milliseconds) => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(CalibrationMilliseconds: milliseconds)));
    [Theory] [InlineData(2999)] [InlineData(30001)] [InlineData(int.MaxValue)]
    public void InvalidDurationIsRejected(int milliseconds) => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(MaximumMilliseconds: milliseconds)));
    [Fact] public void InitialWaitMustFitInsideMaximumDuration() => Assert.Throws<VoiceException>(() => new SpeechEndpointDetector(new(InitialSilenceMilliseconds: 8000, MaximumMilliseconds: 8000)));
    [Fact] public void ConsentStillPrecedesAutomaticCaptureValidation()
    {
        var error = Assert.Throws<VoiceException>(() => new VoiceInput("mic", "engine", false, VoiceCaptureMode.AutomaticEndpoint).Validate()); Assert.Equal(VoiceFailure.PermissionDenied, error.Failure);
    }
    [Fact] public void UnknownModesAndHiddenManualOptionsAreRejected()
    {
        Assert.Throws<VoiceException>(() => new VoiceInput("mic", "engine", true, (VoiceCaptureMode)77).Validate());
        Assert.Throws<VoiceException>(() => new VoiceInput("mic", "engine", true, Endpoint: new()).Validate());
    }
    [Fact] public void ExistingPushToTalkContractIsUnchangedAndValid()
    {
        var input = new VoiceInput("mic", "engine", true); input.Validate(); Assert.Equal(VoiceCaptureMode.PushToTalk, input.Mode); Assert.Null(input.Endpoint);
    }
}
