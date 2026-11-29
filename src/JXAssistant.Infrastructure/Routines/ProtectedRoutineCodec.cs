using System.Security.Cryptography;
using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Core.Routines;

namespace JXAssistant.Infrastructure.Routines;

internal sealed class ProtectedRoutineCodec(ISecretProtector protector)
{
    public const int MaximumCiphertext = 1048576;
    private const int ChunkSize = 32768;
    private static string Purpose(Guid id, int kind, int total, int index, int count) => $"JXAssistant.Routine.v1|{id:N}|{kind}|{total}|{index}|{count}";
    public byte[] Encode<T>(T item, Guid id, int kind)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(item);
        try
        {
            if (plain.Length is < 1 or > 524288) throw new RoutineException("The routine record exceeds 512 KiB. Shorten its action text.");
            var count = (plain.Length + ChunkSize - 1) / ChunkSize;
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            writer.Write(1); writer.Write(plain.Length); writer.Write(count);
            for (var index = 0; index < count; index++)
            {
                var value = protector.Protect(plain.AsSpan(index * ChunkSize, Math.Min(ChunkSize, plain.Length - index * ChunkSize)), Purpose(id, kind, plain.Length, index, count));
                try { if (value.Length is < 1 or > 65536) throw new RoutineException("Protected routine content exceeds its limit."); writer.Write(value.Length); writer.Write(value); }
                finally { CryptographicOperations.ZeroMemory(value); }
            }
            if (stream.Length > MaximumCiphertext) throw new RoutineException("Protected routine content exceeds its limit.");
            return stream.ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
    public T Decode<T>(byte[] value, Guid id, int kind)
    {
        if (value.Length is < 17 or > MaximumCiphertext) throw new RoutineException("A protected routine record is invalid.");
        using var stream = new MemoryStream(value, false); using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != 1) throw new RoutineException("This protected routine version is unsupported.");
        var total = reader.ReadInt32(); var count = reader.ReadInt32();
        if (total is < 1 or > 524288 || count != (total + ChunkSize - 1) / ChunkSize) throw new RoutineException("A protected routine record is invalid.");
        var plain = new byte[total];
        try
        {
            for (var index = 0; index < count; index++)
            {
                var length = reader.ReadInt32();
                if (length is < 1 or > 65536 || length > stream.Length - stream.Position) throw new RoutineException("A protected routine chunk is invalid.");
                var chunk = reader.ReadBytes(length);
                byte[]? decoded = null;
                try
                {
                    decoded = protector.Unprotect(chunk, Purpose(id, kind, total, index, count));
                    if (decoded.Length != Math.Min(ChunkSize, total - index * ChunkSize)) throw new RoutineException("A protected routine chunk is incomplete.");
                    decoded.CopyTo(plain, index * ChunkSize);
                }
                finally { CryptographicOperations.ZeroMemory(chunk); if (decoded is not null) CryptographicOperations.ZeroMemory(decoded); }
            }
            if (stream.Position != stream.Length) throw new RoutineException("A protected routine record has trailing data.");
            return JsonSerializer.Deserialize<T>(plain) ?? throw new RoutineException("A routine record is empty.");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
