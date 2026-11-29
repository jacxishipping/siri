using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Core.Memory;

namespace JXAssistant.Infrastructure.Memory;

internal sealed class ProtectedPersonalCodec(ISecretProtector protector)
{
    private const int ChunkSize = 32768;
    private const int MaximumPlaintext = 1048576;
    public const int MaximumCiphertext = 2097152;
    public byte[] Encode(PersonalItem item)
    {
        PersonalRules.ValidateItem(item);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(item);
        try
        {
            if (plaintext.Length > MaximumPlaintext) throw new PersonalDataException("This record exceeds the protected-storage limit.");
            var count = (plaintext.Length + ChunkSize - 1) / ChunkSize;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(1); writer.Write(plaintext.Length); writer.Write(count);
            for (var index = 0; index < count; index++)
            {
                var chunk = protector.Protect(plaintext.AsSpan(index * ChunkSize, Math.Min(ChunkSize, plaintext.Length - index * ChunkSize)), Purpose(item.Id, item.Kind, plaintext.Length, count, index));
                try
                {
                    if (chunk.Length is < 1 or > 65536) throw new CryptographicException();
                    writer.Write(chunk.Length); writer.Write(chunk);
                }
                finally { CryptographicOperations.ZeroMemory(chunk); }
            }
            return stream.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
    public PersonalItem Decode(Guid id, PersonalKind kind, byte[] ciphertext)
    {
        if (ciphertext.Length is < 16 or > MaximumCiphertext) throw new CryptographicException();
        using var stream = new MemoryStream(ciphertext, false);
        using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != 1) throw new CryptographicException();
        var length = reader.ReadInt32(); var count = reader.ReadInt32();
        if (length is < 1 or > MaximumPlaintext || count != (length + ChunkSize - 1) / ChunkSize) throw new CryptographicException();
        var plaintext = new byte[length];
        try
        {
            for (var index = 0; index < count; index++)
            {
                var protectedLength = reader.ReadInt32();
                if (protectedLength is < 1 or > 65536 || stream.Length - stream.Position < protectedLength) throw new CryptographicException();
                var chunk = reader.ReadBytes(protectedLength);
                byte[]? unlocked = null;
                try
                {
                    unlocked = protector.Unprotect(chunk, Purpose(id, kind, length, count, index));
                    var expected = Math.Min(ChunkSize, length - index * ChunkSize);
                    if (unlocked.Length != expected) throw new CryptographicException();
                    unlocked.CopyTo(plaintext, index * ChunkSize);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(chunk);
                    if (unlocked is not null) CryptographicOperations.ZeroMemory(unlocked);
                }
            }
            if (stream.Position != stream.Length) throw new CryptographicException();
            var item = JsonSerializer.Deserialize<PersonalItem>(plaintext) ?? throw new CryptographicException();
            if (item.Id != id || item.Kind != kind) throw new CryptographicException();
            PersonalRules.ValidateItem(item);
            return item;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }
    private static string Purpose(Guid id, PersonalKind kind, int length, int count, int index)
        => $"JXAssistant.Personal.v1|{id:N}|{kind}|{length}|{count}|{index}";
}
