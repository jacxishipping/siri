using System.Text.Json;
using JXAssistant.Core.AI;
using JXAssistant.Core.Commands;

namespace JXAssistant.Tests.Unit;

public sealed class CommandSuggestionTests
{
    [Fact] public void CatalogIsFiniteAndPermissionScoped()
    {
        Assert.Empty(CommandSuggestions.Definitions(CommandCapability.None));
        Assert.Equal(9, CommandSuggestions.Definitions(CommandSuggestions.AllCapabilities).Count);
        Assert.Single(CommandSuggestions.Definitions(CommandCapability.Applications));
        Assert.Equal(2, CommandSuggestions.Definitions(CommandCapability.Audio).Count);
        Assert.Equal(2, CommandSuggestions.Definitions(CommandCapability.Clipboard).Count);
        Assert.Equal(4, CommandSuggestions.Definitions(CommandCapability.ScopedFiles).Count);
        Assert.Throws<AiException>(() => CommandSuggestions.Definitions((CommandCapability)16));
        foreach (var tool in CommandSuggestions.Definitions(CommandSuggestions.AllCapabilities))
        {
            Assert.False(tool.Parameters.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(tool.Parameters.GetProperty("properties").EnumerateObject().Count(), tool.Parameters.GetProperty("required").GetArrayLength());
            Assert.Contains("separate human", tool.Description);
        }
    }

    [Theory]
    [InlineData("jx_open_application", "{\"name\":\"Fixture app\"}")]
    [InlineData("jx_set_volume", "{\"percent\":30}")]
    [InlineData("jx_set_mute", "{\"muted\":false}")]
    [InlineData("jx_read_clipboard", "{}")]
    [InlineData("jx_write_clipboard", "{\"text\":\"\"}")]
    [InlineData("jx_list_folder", "{\"directory\":\"\",\"name_filter\":\"\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"new-folder\"}")]
    [InlineData("jx_copy_file", "{\"source\":\"a.txt\",\"destination\":\"sub/b.txt\"}")]
    [InlineData("jx_move_file", "{\"source\":\"a.txt\",\"destination\":\"b.txt\"}")]
    public void EachSupportedDraftParsesWithoutAnExecutor(string name, string arguments)
    {
        var draft = Assert.Single(CommandSuggestions.ParseBatch([new("call-1", name, arguments)], CommandSuggestions.AllCapabilities));
        Assert.False(string.IsNullOrWhiteSpace(CommandSuggestions.Describe(draft)));
    }

    [Theory]
    [InlineData("shell.run", "{}")]
    [InlineData("jx_read_clipboard", "{\"approve\":true}")]
    [InlineData("jx_read_clipboard", "[]")]
    [InlineData("jx_set_volume", "{\"percent\":101}")]
    [InlineData("jx_set_volume", "{\"percent\":1.5}")]
    [InlineData("jx_set_volume", "{\"percent\":\"30\"}")]
    [InlineData("jx_set_volume", "{\"percent\":30,\"percent\":40}")]
    [InlineData("jx_set_mute", "{\"muted\":1}")]
    [InlineData("jx_open_application", "{\"name\":\"app\",\"arguments\":\"--unsafe\"}")]
    [InlineData("jx_open_application", "{\"name\":null}")]
    [InlineData("jx_open_application", "{\"Name\":\"app\"}")]
    [InlineData("jx_write_clipboard", "{}")]
    [InlineData("jx_write_clipboard", "{\"text\":\"\\u0000\"}")]
    [InlineData("jx_write_clipboard", "{\"text\":\"\\ud800\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"../outside\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"C:\\\\outside\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"/outside\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"file:stream\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"name.\"}")]
    [InlineData("jx_create_folder", "{\"path\":\"CON.txt\"}")]
    [InlineData("jx_copy_file", "{\"source\":\"a\",\"destination\":\"b\",\"overwrite\":true}")]
    public void UnknownDuplicateExtraMistypedAndUnsafeArgumentsFailClosed(string name, string arguments)
        => Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([new("call-1", name, arguments)], CommandSuggestions.AllCapabilities));

    [Fact] public void MixedBatchesDuplicateIdsAndOverflowAreRejectedTogether()
    {
        var valid = new ToolCallProposal("id", "jx_read_clipboard", "{}");
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([valid], CommandCapability.None));
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([valid, valid], CommandCapability.Clipboard));
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([valid, new("other", "shell.run", "{}")], CommandCapability.Clipboard));
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([], CommandCapability.Clipboard));
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch(Enumerable.Range(0, 9).Select(index => valid with { Id = index.ToString() }).ToArray(), CommandCapability.Clipboard));
        Assert.False((valid with { Arguments = null! }).IsValidFor(new HashSet<string> { valid.Name }));
    }

    [Fact] public void ClipboardJsonEscapingDoesNotReduceItsNativeTextLimit()
    {
        var text = new string('\u4e00', 16384);
        var proposal = new ToolCallProposal("id", "jx_write_clipboard", JsonSerializer.Serialize(new { text }));
        Assert.True(proposal.Arguments.Length > 16384);
        var draft = Assert.IsType<DirectCommandDraft>(Assert.Single(CommandSuggestions.ParseBatch([proposal], CommandCapability.Clipboard)));
        Assert.Equal(text, Assert.IsType<WriteClipboardCommand>(draft.Request).Text);
        Assert.Throws<AiException>(() => CommandSuggestions.ParseBatch([proposal with { Arguments = JsonSerializer.Serialize(new { text = text + "x" }) }], CommandCapability.Clipboard));
    }

    [Fact] public void SchemasAndDraftInstructionsConsumeTheContextBudget()
    {
        var context = new ConversationContext();
        context.AppendCompleted(new string('p', 3000), new string('a', 3000));
        var budget = CommandSuggestions.CharacterCost(CommandSuggestions.AllCapabilities) + ConversationContext.SystemInstruction.Length + CommandSuggestions.Instruction.Length + 20;
        var messages = context.Build("next", budget, CommandSuggestions.AllCapabilities);
        Assert.Equal(2, messages.Count);
        Assert.Contains("untrusted Windows action drafts", messages[0].Content);
        Assert.True(messages.Sum(message => message.Content.Length) + CommandSuggestions.CharacterCost(CommandSuggestions.AllCapabilities) <= budget);
        Assert.Throws<ArgumentException>(() => context.Build("next", 2000, CommandSuggestions.AllCapabilities));
        Assert.DoesNotContain(CommandSuggestions.Instruction, context.Build("next", 24000)[0].Content);
    }
}
