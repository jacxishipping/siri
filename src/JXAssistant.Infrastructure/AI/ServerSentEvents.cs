using System.Runtime.CompilerServices;
using System.Text;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

internal static class ServerSentEvents
{
    public static async IAsyncEnumerable<string> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken, int maximumCharacters = 65536)
    {
        if (maximumCharacters is not (65536 or 262144)) throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true);
        var buffer = new char[2048];
        var line = new StringBuilder();
        var data = new StringBuilder();
        var afterCarriageReturn = false;
        var firstCharacter = true;
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (count == 0) break;
            for (var index = 0; index < count; index++)
            {
                var character = buffer[index];
                if (firstCharacter) { firstCharacter = false; if (character == '\uFEFF') continue; }
                if (afterCarriageReturn && character == '\n') { afterCarriageReturn = false; continue; }
                afterCarriageReturn = false;
                if (character is '\r' or '\n')
                {
                    afterCarriageReturn = character == '\r';
                    if (line.Length == 0)
                    {
                        if (data.Length > 0)
                        {
                            var value = data.ToString(0, data.Length - 1);
                            data.Clear();
                            yield return value;
                        }
                    }
                    else if (line.ToString().StartsWith("data:", StringComparison.Ordinal))
                    {
                        var value = line.ToString(5, line.Length - 5);
                        if (value.StartsWith(' ')) value = value[1..];
                        if (data.Length + value.Length + 1 > maximumCharacters) throw new AiException(AiFailure.ResponseLimit);
                        data.Append(value).Append('\n');
                    }
                    line.Clear();
                }
                else
                {
                    if (line.Length >= maximumCharacters) throw new AiException(AiFailure.ResponseLimit);
                    line.Append(character);
                }
            }
        }
        if (line.Length != 0 || data.Length != 0) throw new AiException(AiFailure.TruncatedResponse);
    }
}
