using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.AI;

namespace JXAssistant.Windows;

public sealed class WindowsSecretProtector : ISecretProtector
{
    public byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose) => Transform(plaintext, purpose, true);
    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose) => Transform(protectedData, purpose, false);

    private static byte[] Transform(ReadOnlySpan<byte> data, string purpose, bool protect)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Credential protection requires Windows.");
        if (data.Length is < 1 or > 65536 || string.IsNullOrEmpty(purpose) || purpose.Length > 256)
            throw new CryptographicException("Invalid protected credential data.");
        var inputBytes = data.ToArray();
        var entropyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(purpose));
        var input = new DataBlob { Length = inputBytes.Length };
        var entropy = new DataBlob { Length = entropyBytes.Length };
        var output = new DataBlob();
        try
        {
            input.Data = Marshal.AllocHGlobal(input.Length);
            entropy.Data = Marshal.AllocHGlobal(entropy.Length);
            Marshal.Copy(inputBytes, 0, input.Data, input.Length);
            Marshal.Copy(entropyBytes, 0, entropy.Data, entropy.Length);
            var success = protect
                ? CryptProtectData(ref input, null, ref entropy, 0, 0, 1, out output)
                : CryptUnprotectData(ref input, 0, ref entropy, 0, 0, 1, out output);
            if (!success || output.Length is < 1 or > 65536)
                throw new CryptographicException("Windows could not protect or unlock this credential for the current user and scope.");
            var result = new byte[output.Length];
            Marshal.Copy(output.Data, result, 0, result.Length);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
            CryptographicOperations.ZeroMemory(entropyBytes);
            ClearAndFree(input, false);
            ClearAndFree(entropy, false);
            ClearAndFree(output, true);
        }
    }

    private static void ClearAndFree(DataBlob blob, bool local)
    {
        if (blob.Data == 0) return;
        if (blob.Length is > 0 and <= 65536) Marshal.Copy(new byte[blob.Length], 0, blob.Data, blob.Length);
        if (local) _ = LocalFree(blob.Data);
        else Marshal.FreeHGlobal(blob.Data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Length; public nint Data; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, ref DataBlob entropy,
        nint reserved, nint prompt, uint flags, out DataBlob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, nint description, ref DataBlob entropy,
        nint reserved, nint prompt, uint flags, out DataBlob output);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
