using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.Memory;

namespace JXAssistant.Tests.Support;

internal sealed class PersonalClock : TimeProvider
{
    public DateTimeOffset Utc { get; set; } = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Utc;
}
internal sealed class PersonalProtector : ISecretProtector, IDisposable
{
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    public bool Fail { get; set; }
    public Action? BeforeProtect { get; set; }
    public List<int> PlaintextSizes { get; } = [];
    public byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose)
    {
        BeforeProtect?.Invoke();
        if (Fail || plaintext.Length > 65536) throw new CryptographicException("synthetic secret must not escape");
        PlaintextSizes.Add(plaintext.Length);
        var result = new byte[28 + plaintext.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(result.AsSpan(0, 12), plaintext, result.AsSpan(28), result.AsSpan(12, 16), Encoding.UTF8.GetBytes(purpose));
        return result;
    }
    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose)
    {
        if (Fail || protectedData.Length < 28) throw new CryptographicException("synthetic secret must not escape");
        var result = new byte[protectedData.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(protectedData[..12], protectedData[28..], protectedData.Slice(12, 16), result, Encoding.UTF8.GetBytes(purpose));
        return result;
    }
    public void Dispose() => CryptographicOperations.ZeroMemory(key);
}
internal sealed class PersonalFixture : IDisposable
{
    public TemporaryWorkspace Workspace { get; } = new();
    public PersonalProtector Protector { get; } = new();
    public PersonalClock Clock { get; } = new();
    public SqlitePersonalStore Store { get; }
    public string DatabasePath => Path.Combine(Workspace.Paths.Root, "personal.db");
    public PersonalFixture() => Store = new(Workspace.Paths, Protector, Clock);
    public void Dispose() { Store.Dispose(); Protector.Dispose(); Workspace.Dispose(); }
}
