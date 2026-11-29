using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace JXAssistant.Core.AI;

public enum AiProtocol { OpenAiCompatible, OpenAi, Anthropic, Gemini }

public sealed record AiConfiguration
{
    public bool Enabled { get; init; }
    public AiProtocol Protocol { get; init; }
    public string BaseUrl { get; init; } = "http://127.0.0.1:1234/v1/";
    public string Model { get; init; } = "";
    public string AnthropicWorkspaceId { get; init; } = "";
    public bool Streaming { get; init; } = true;
    public bool IncludeTemperature { get; init; }
    public double Temperature { get; init; } = 0.7;
    public int MaxOutputTokens { get; init; } = 1024;
    public int MaxContextCharacters { get; init; } = 24000;
    public int TimeoutSeconds { get; init; } = 90;
    public int MaxRetries { get; init; }

    public void Validate(bool requireReady = false)
    {
        if (!Enum.IsDefined(Protocol)) throw new ArgumentException("Choose a supported provider protocol.");
        if (BaseUrl is null || BaseUrl.Length > 2048 || !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri))
            throw new ArgumentException("Enter an absolute provider base URL.");
        var loopback = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && loopback))
            throw new ArgumentException("Use HTTPS, or HTTP with a literal loopback address such as 127.0.0.1.");
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || BaseUrl.Any(char.IsControl)) throw new ArgumentException("The base URL must not contain credentials, a query or a fragment.");
        if (Model is null || Model.Length > 200 || Model.Any(char.IsControl)) throw new ArgumentException("The model name is invalid.");
        if (AnthropicWorkspaceId is null || AnthropicWorkspaceId.Length > 128 || AnthropicWorkspaceId.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not '_' and not '-'))
            throw new ArgumentException("The Anthropic workspace identifier is invalid.");
        if (MaxOutputTokens is < 1 or > 32768) throw new ArgumentException("Output tokens must be between 1 and 32768.");
        if (MaxContextCharacters is < 2000 or > 100000) throw new ArgumentException("Context characters must be between 2000 and 100000.");
        if (TimeoutSeconds is < 5 or > 600 || MaxRetries is < 0 or > 2) throw new ArgumentException("Use a timeout of 5 to 600 seconds and 0 to 2 retries.");
        if (!double.IsFinite(Temperature) || Temperature is < 0 or > 2) throw new ArgumentException("Temperature must be between 0 and 2.");
        if (requireReady && !Enabled) throw new AiException(AiFailure.ConsentRequired);
        if (requireReady && string.IsNullOrWhiteSpace(Model)) throw new ArgumentException("Choose the model served by this endpoint, then save configuration.");
    }

    [JsonIgnore]
    public Uri Endpoint
    {
        get
        {
            Validate();
            var modelId = Model.StartsWith("models/", StringComparison.Ordinal) ? Model[7..] : Model;
            var path = Protocol switch
            {
                AiProtocol.Anthropic => "messages",
                AiProtocol.Gemini => "models/" + Uri.EscapeDataString(modelId) + (Streaming ? ":streamGenerateContent?alt=sse" : ":generateContent"),
                _ => "chat/completions"
            };
            return new Uri(new Uri(BaseUrl.TrimEnd('/') + "/"), path);
        }
    }

    [JsonIgnore]
    public string CredentialScope
    {
        get
        {
            Validate();
            var canonical = ((int)Protocol).ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + new Uri(BaseUrl).AbsoluteUri.TrimEnd('/');
            if (Protocol == AiProtocol.Anthropic && AnthropicWorkspaceId.Length > 0) canonical += "|workspace:" + AnthropicWorkspaceId;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        }
    }
}

public sealed record AiConfigurationLoadResult(AiConfiguration Configuration, string? RecoveryNotice = null);

public interface IAiConfigurationStore
{
    Task<AiConfigurationLoadResult> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AiConfiguration configuration, CancellationToken cancellationToken = default);
}

public interface ICredentialVault
{
    Task<bool> HasAsync(string scope, CancellationToken cancellationToken = default);
    Task<string?> GetAsync(string scope, CancellationToken cancellationToken = default);
    Task SetAsync(string scope, string credential, CancellationToken cancellationToken = default);
    Task DeleteAsync(string scope, CancellationToken cancellationToken = default);
}

public interface ISecretProtector
{
    byte[] Protect(ReadOnlySpan<byte> plaintext, string purpose);
    byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purpose);
}
