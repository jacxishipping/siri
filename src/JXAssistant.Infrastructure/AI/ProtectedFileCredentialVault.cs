using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core;
using JXAssistant.Core.AI;

namespace JXAssistant.Infrastructure.AI;

public sealed class ProtectedFileCredentialVault(DataPaths paths, ISecretProtector protector) : ICredentialVault, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string CredentialPath(string scope)
    {
        if (scope.Length != 64 || scope.Any(character => character is not (>= 'a' and <= 'f') and not (>= '0' and <= '9')))
            throw new ArgumentException("Invalid credential scope.");
        return Path.Combine(paths.Root, "credentials", scope + ".bin");
    }
    private static string Purpose(string scope) => "JXAssistant.credentials.v1:" + scope;

    public Task<bool> HasAsync(string scope, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(File.Exists(CredentialPath(scope)));
    }

    public async Task<string?> GetAsync(string scope, CancellationToken cancellationToken = default)
    {
        var path = CredentialPath(scope);
        await gate.WaitAsync(cancellationToken);
        byte[]? encrypted = null;
        byte[]? plaintext = null;
        try
        {
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 65536) throw new AiException(AiFailure.CredentialUnavailable);
            encrypted = await File.ReadAllBytesAsync(path, cancellationToken);
            try { plaintext = protector.Unprotect(encrypted, Purpose(scope)); }
            catch (CryptographicException) { throw new AiException(AiFailure.CredentialUnavailable); }
            cancellationToken.ThrowIfCancellationRequested();
            var value = new UTF8Encoding(false, true).GetString(plaintext);
            ValidateCredential(value);
            return value;
        }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            if (encrypted is not null) CryptographicOperations.ZeroMemory(encrypted);
            gate.Release();
        }
    }

    public async Task SetAsync(string scope, string credential, CancellationToken cancellationToken = default)
    {
        var path = CredentialPath(scope);
        ValidateCredential(credential);
        await gate.WaitAsync(cancellationToken);
        byte[]? plaintext = null;
        byte[]? encrypted = null;
        string? temporary = null;
        try
        {
            plaintext = Encoding.UTF8.GetBytes(credential);
            encrypted = protector.Protect(plaintext, Purpose(scope));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(encrypted, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
            temporary = null;
        }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            if (encrypted is not null) CryptographicOperations.ZeroMemory(encrypted);
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            gate.Release();
        }
    }

    public async Task DeleteAsync(string scope, CancellationToken cancellationToken = default)
    {
        var path = CredentialPath(scope);
        await gate.WaitAsync(cancellationToken);
        try { cancellationToken.ThrowIfCancellationRequested(); File.Delete(path); }
        finally { gate.Release(); }
    }

    private static void ValidateCredential(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 4096 || value.Any(character => character < '!' || character > '~'))
            throw new ArgumentException("Use a nonempty API key of at most 4096 printable ASCII characters, without spaces or line breaks.");
    }
    public void Dispose() => gate.Dispose();
}
