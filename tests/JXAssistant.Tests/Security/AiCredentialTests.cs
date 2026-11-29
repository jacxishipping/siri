using System.Security.Cryptography;
using System.Text;
using JXAssistant.Core.AI;
using JXAssistant.Infrastructure.AI;
using JXAssistant.Windows;

namespace JXAssistant.Tests.Security;

public sealed class AiCredentialTests : IDisposable
{
    private readonly TemporaryWorkspace workspace = new();
    public void Dispose() => workspace.Dispose();
    private ProtectedFileCredentialVault CreateVault() => new(workspace.Paths, new WindowsSecretProtector());

    [Fact] public async Task ActualWindowsDpapiProtectsTheSavedCredential()
    {
        using var vault = CreateVault();
        const string secret = "test-sentinel-not-a-real-api-key-885704";
        var scope = AiTestSupport.Configuration.CredentialScope;
        await vault.SetAsync(scope, secret);
        Assert.True(await vault.HasAsync(scope));
        Assert.Equal(secret, await vault.GetAsync(scope));
        var file = Directory.GetFiles(Path.Combine(workspace.Paths.Root, "credentials"), "*.bin").Single();
        Assert.DoesNotContain(secret, Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));
        await vault.DeleteAsync(scope);
        Assert.False(await vault.HasAsync(scope));
        Assert.Null(await vault.GetAsync(scope));
    }

    [Fact] public async Task CopyingCiphertextToAnotherEndpointCannotUnlockIt()
    {
        using var vault = CreateVault();
        var first = AiTestSupport.Configuration.CredentialScope;
        var second = (AiTestSupport.Configuration with { BaseUrl = "http://127.0.0.1:9900/v1/" }).CredentialScope;
        await vault.SetAsync(first, "test-secret-value");
        var root = Path.Combine(workspace.Paths.Root, "credentials");
        File.Copy(Path.Combine(root, first + ".bin"), Path.Combine(root, second + ".bin"));
        Assert.Equal(AiFailure.CredentialUnavailable, (await Assert.ThrowsAsync<AiException>(() => vault.GetAsync(second))).Failure);
        Assert.Equal("test-secret-value", await vault.GetAsync(first));
    }

    [Fact] public void DpapiRejectsTamperingAndWrongPurpose()
    {
        var protector = new WindowsSecretProtector();
        var data = protector.Protect(Encoding.UTF8.GetBytes("test-private-data"), "purpose-one");
        Assert.Throws<CryptographicException>(() => protector.Unprotect(data, "purpose-two"));
        data[^1] ^= 0xFF;
        Assert.Throws<CryptographicException>(() => protector.Unprotect(data, "purpose-one"));
    }

    [Theory] [InlineData("../../escape")] [InlineData("")] [InlineData("abcdef")]
    public async Task ScopeCannotEscapeCredentialDirectory(string scope)
    {
        using var vault = CreateVault();
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SetAsync(scope, "test-key"));
    }
    [Theory] [InlineData("")] [InlineData("bad\r\nAuthorization: injected")] [InlineData("key with spaces")]
    public async Task InvalidKeysCannotBecomeHeaders(string key)
    {
        using var vault = CreateVault();
        await Assert.ThrowsAsync<ArgumentException>(() => vault.SetAsync(AiTestSupport.Configuration.CredentialScope, key));
    }
}
