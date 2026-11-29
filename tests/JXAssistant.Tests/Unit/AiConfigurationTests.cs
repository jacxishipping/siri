using System.Text.Json;
using JXAssistant.Core.AI;

namespace JXAssistant.Tests.Unit;

public sealed class AiConfigurationTests
{
    [Theory]
    [InlineData("https://api.example.test/v1/")]
    [InlineData("http://127.0.0.1:1234/v1/")]
    [InlineData("http://[::1]:1234/v1/")]
    public void SupportsHttpsOrLiteralLoopback(string url) => new AiConfiguration { BaseUrl = url }.Validate();

    [Theory]
    [InlineData("http://example.test/v1/")]
    [InlineData("http://localhost:1234/v1/")]
    [InlineData("http://192.168.1.1/v1/")]
    [InlineData("file:///C:/secrets")]
    [InlineData("https://user:password@example.test/v1/")]
    [InlineData("https://example.test/v1/?key=secret")]
    [InlineData("https://example.test/v1/#fragment")]
    [InlineData("")]
    public void RejectsUntrustedEndpointForms(string url) => Assert.Throws<ArgumentException>(() => new AiConfiguration { BaseUrl = url }.Validate());

    [Fact] public void ConsentIsRequiredBeforeSending()
        => Assert.Equal(AiFailure.ConsentRequired, Assert.Throws<AiException>(() => new AiConfiguration { Model = "model" }.Validate(true)).Failure);
    [Fact] public void EnabledConfigurationStillRequiresModel()
        => Assert.Throws<ArgumentException>(() => new AiConfiguration { Enabled = true }.Validate(true));
    [Fact] public void CredentialScopeIsEndpointAndProtocolBound()
    {
        var configuration = AiTestSupport.Configuration;
        Assert.Equal(configuration.CredentialScope, (configuration with { BaseUrl = configuration.BaseUrl.TrimEnd('/') }).CredentialScope);
        Assert.NotEqual(configuration.CredentialScope, (configuration with { BaseUrl = "http://127.0.0.1:1235/v1/" }).CredentialScope);
        Assert.NotEqual(configuration.CredentialScope, (configuration with { BaseUrl = "http://127.0.0.1:1234/other/" }).CredentialScope);
        Assert.NotEqual(configuration.CredentialScope, (configuration with { Protocol = AiProtocol.OpenAi }).CredentialScope);
        Assert.Equal("http://127.0.0.1:1234/v1/chat/completions", configuration.Endpoint.AbsoluteUri);
    }
    [Fact] public void ComputedPropertiesAreNotPersisted()
    {
        var json = JsonSerializer.Serialize(AiTestSupport.Configuration);
        Assert.DoesNotContain("CredentialScope", json);
        Assert.DoesNotContain("Endpoint", json);
        Assert.DoesNotContain("ApiKey", json);
    }
    [Theory] [InlineData(double.NaN)] [InlineData(double.PositiveInfinity)] [InlineData(-0.1)] [InlineData(2.1)]
    public void InvalidTemperatureIsRejected(double temperature)
        => Assert.Throws<ArgumentException>(() => (AiTestSupport.Configuration with { Temperature = temperature }).Validate());
    [Theory] [InlineData(0)] [InlineData(32769)]
    public void OutputTokenBoundsAreEnforced(int value)
        => Assert.Throws<ArgumentException>(() => (AiTestSupport.Configuration with { MaxOutputTokens = value }).Validate());

    [Fact] public void ContextDropsOldestCompletePairs()
    {
        var context = new ConversationContext();
        context.AppendCompleted(new string('a', 900), new string('b', 900));
        context.AppendCompleted("keep user", "keep answer");
        var request = context.Build("current", 2000);
        Assert.Equal(4, request.Count);
        Assert.Equal(ChatRole.System, request[0].Role);
        Assert.Equal("keep user", request[1].Content);
        Assert.Equal("keep answer", request[2].Content);
        Assert.Equal("current", request[^1].Content);
    }
    [Fact] public void ContextClearDoesNotRetainPriorTurns()
    {
        var context = new ConversationContext();
        context.AppendCompleted("old", "answer"); context.Clear();
        Assert.Equal(2, context.Build("new", 2000).Count);
    }
    [Fact] public void OversizePromptIsRejectedBeforeTransport()
        => Assert.Throws<ArgumentException>(() => new ConversationContext().Build(new string('x', 16001), 100000));

    [Fact] public void ProposalsRequireKnownToolsAndObjectArguments()
    {
        IReadOnlySet<string> tools = new HashSet<string> { "app.launch" };
        Assert.True(new ToolCallProposal("call-1", "app.launch", "{\"app\":\"notepad\"}").IsValidFor(tools));
        Assert.False(new ToolCallProposal("call-1", "shell.run", "{}").IsValidFor(tools));
        Assert.False(new ToolCallProposal("call-1", "app.launch", "[]").IsValidFor(tools));
        Assert.False(new ToolCallProposal("call-1", "app.launch", "not-json").IsValidFor(tools));
        Assert.False(new ToolCallProposal("call-1", "app.launch", "{}").IsValidFor(new HashSet<string>()));
    }
}
