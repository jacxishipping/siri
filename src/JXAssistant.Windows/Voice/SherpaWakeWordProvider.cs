using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.Voice;
using SherpaOnnx;

namespace JXAssistant.Windows.Voice;

public sealed class SherpaWakeWordProvider : ILocalWakeWordProvider
{
    public const string ModelId = "sherpa-kws-zh-en-3M-2025-12-20-int8-chunk16";
    private sealed record ModelFile(string Name, int Bytes, string Sha256);
    private static readonly ModelFile[] Files =
    [
        new("encoder-epoch-13-avg-2-chunk-16-left-64.int8.onnx",4599656,"408bbd740838c42d5bf6d1c5b80b3c88b616c7860b92d980328b5b068c76ae48"),
        new("decoder-epoch-13-avg-2-chunk-16-left-64.onnx",759829,"63a22dd60f40fff082ac3e09afa507f6787da36df76ded2fbe145fa233e22c21"),
        new("joiner-epoch-13-avg-2-chunk-16-left-64.int8.onnx",86629,"190d4067b4cc20b72a42a1916e69d92052000fb7051a427ebb1bc72a69207dc1"),
        new("tokens.txt",1928,"2d3f32311f9b692b964da3c90e830258d3e78e013cb0c992dbfb15cd5a1a71b0"),
        new("en.phone",3330061,"f7000ec3a90544c0c7c16090d8951779c2b322e14dad5006290f498567d439ea")
    ];
    public Task<WakeWordModelReview> InspectAsync(string directory, WakeWordOptions options, CancellationToken cancellationToken)
        => Task.Run(() => Inspect(directory, options, cancellationToken), cancellationToken);
    private static WakeWordModelReview Inspect(string directory, WakeWordOptions options, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(options);
        var words = options.Words(); token.ThrowIfCancellationRequested();
        try
        {
            directory = ValidateDirectory(directory);
            foreach (var file in Files)
            {
                token.ThrowIfCancellationRequested(); var path = Path.Combine(directory, file.Name);
                var info = new FileInfo(path); info.Refresh();
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length != file.Bytes)
                    throw new VoiceException(VoiceFailure.WakeModelUnavailable);
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!Convert.ToHexString(SHA256.HashData(input)).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new VoiceException(VoiceFailure.WakeModelUnavailable);
            }
            var requested = words.ToHashSet(StringComparer.Ordinal); var pronunciation = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var line in File.ReadLines(Path.Combine(directory,"en.phone"), new UTF8Encoding(false,true)))
            {
                token.ThrowIfCancellationRequested(); var split = line.IndexOf(' ');
                if (split > 0 && requested.Contains(line[..split]) && !pronunciation.ContainsKey(line[..split]))
                    pronunciation.Add(line[..split], line[(split+1)..].Trim());
            }
            if (words.Any(word => !pronunciation.ContainsKey(word))) throw new VoiceException(VoiceFailure.WakePhraseUnsupported);
            var phones = string.Join(" ",words.Select(word => pronunciation[word]));
            var allowed = File.ReadLines(Path.Combine(directory,"tokens.txt"), new UTF8Encoding(false,true))
                .Select(line => line.Split(' ',StringSplitOptions.RemoveEmptyEntries)[0]).ToHashSet(StringComparer.Ordinal);
            if (phones.Length is < 1 or > 512 || phones.Split(' ').Any(phone => !allowed.Contains(phone)))
                throw new VoiceException(VoiceFailure.WakePhraseUnsupported);
            return new(directory,ModelId,string.Join(":",Files.Select(file => file.Sha256)),options,phones);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DecoderFallbackException)
        { throw new VoiceException(VoiceFailure.WakeModelUnavailable); }
    }
    private static string ValidateDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || directory.Length > 180 || !Path.IsPathFullyQualified(directory)
            || directory.StartsWith(new string(Path.DirectorySeparatorChar,2),StringComparison.Ordinal) || directory.StartsWith(new string(Path.AltDirectorySeparatorChar,2),StringComparison.Ordinal)
            || directory.Any(char.IsControl) || directory.Contains('"')) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        var requestedRoot = Path.GetPathRoot(directory) ?? throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        var requestedComponents = directory[requestedRoot.Length..].TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
            .Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.None);
        if (requestedComponents.Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
            throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        directory = Path.GetFullPath(directory);
        var root = Path.GetPathRoot(directory) ?? throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        if (new DriveInfo(root).DriveType != DriveType.Fixed) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        var remainder = directory[root.Length..].TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        var components = remainder.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.None);
        if (components.Any(part => part is "" or "." or ".." || part.EndsWith('.') || part.EndsWith(' ') || part.Contains(':')))
            throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        var current = root;
        foreach (var part in new[] { "" }.Concat(components))
        {
            if (part.Length != 0) current = Path.Combine(current,part);
            var info = new DirectoryInfo(current); info.Refresh();
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    }
    public Task<ILocalWakeWordSession> CreateAsync(WakeWordModelReview reviewedModel, CancellationToken cancellationToken)
        => Task.Run<ILocalWakeWordSession>(() =>
        {
            ArgumentNullException.ThrowIfNull(reviewedModel);
            var current = Inspect(reviewedModel.Directory,reviewedModel.Options,cancellationToken);
            if (current != reviewedModel) throw new VoiceException(VoiceFailure.WakeModelUnavailable);
            cancellationToken.ThrowIfCancellationRequested();
            var config = new KeywordSpotterConfig(); config.FeatConfig.SampleRate = 16000; config.FeatConfig.FeatureDim = 80;
            config.ModelConfig.Transducer.Encoder = Path.Combine(current.Directory,Files[0].Name);
            config.ModelConfig.Transducer.Decoder = Path.Combine(current.Directory,Files[1].Name);
            config.ModelConfig.Transducer.Joiner = Path.Combine(current.Directory,Files[2].Name);
            config.ModelConfig.Tokens = Path.Combine(current.Directory,"tokens.txt");
            config.ModelConfig.ModelType = "zipformer2"; config.ModelConfig.NumThreads = 1; config.ModelConfig.Provider = "cpu"; config.ModelConfig.Debug = 0;
            var keywords = current.Phonemes + " @JX_WAKE";
            config.KeywordsBuf = keywords; config.KeywordsBufSize = Encoding.UTF8.GetByteCount(keywords);
            config.KeywordsThreshold = 0.8f - current.Options.Sensitivity * 0.006f; config.KeywordsScore = 1.5f; config.NumTrailingBlanks = 2;
            var session = new Session(new KeywordSpotter(config));
            if (cancellationToken.IsCancellationRequested) { session.Dispose(); cancellationToken.ThrowIfCancellationRequested(); }
            return session;
        },cancellationToken);
    private sealed class Session : ILocalWakeWordSession
    {
        private readonly KeywordSpotter spotter;
        private readonly OnlineStream stream;
        private int owned;
        private bool disposed;
        private int accepted;
        public Session(KeywordSpotter spotter)
        {
            this.spotter = spotter;
            try { stream = spotter.CreateStream(); }
            catch { spotter.Dispose(); throw; }
        }
        public bool AcceptPcm16(ReadOnlySpan<byte> pcm, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(disposed,this); token.ThrowIfCancellationRequested();
            if (pcm.Length is < 2 or > 3200 || (pcm.Length & 1) != 0 || pcm.Length > 28_800_000-accepted)
                throw new VoiceException(VoiceFailure.InputLimit);
            if (Interlocked.Exchange(ref owned,1) != 0) throw new VoiceException(VoiceFailure.Busy);
            var samples = new float[pcm.Length/2];
            try
            {
                accepted += pcm.Length;
                for (var index=0;index<samples.Length;index++) samples[index] = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(index*2,2))/32768f;
                stream.AcceptWaveform(16000,samples); var steps=0;
                while (spotter.IsReady(stream))
                {
                    token.ThrowIfCancellationRequested(); if (++steps>64) throw new VoiceException(VoiceFailure.InputLimit);
                    spotter.Decode(stream); var keyword = spotter.GetResult(stream).Keyword;
                    if (keyword.Length == 0) continue;
                    if (keyword != "JX_WAKE") throw new VoiceException(VoiceFailure.Failed);
                    spotter.Reset(stream); return true;
                }
                return false;
            }
            finally { Array.Clear(samples); Volatile.Write(ref owned,0); }
        }
        public void Dispose()
        {
            if (disposed) return;
            if (Interlocked.Exchange(ref owned,1) != 0) throw new VoiceException(VoiceFailure.Busy);
            disposed=true; try { stream.Dispose(); } finally { spotter.Dispose(); }
        }
    }
}
