using NCMS.Core.Models.Chat;
using NCMS.Core.Tools;

namespace NCMS.Tests.Core;

public class ChatMessageTests
{
    [Fact]
    public void GetText_ReturnsNull_WhenContentIsNull()
    {
        var message = new ChatMessage { Role = SetRole.SetUser() };

        Assert.Null(message.GetText());
    }

    [Fact]
    public void GetText_ReturnsNull_WhenContentHasNoTextParts()
    {
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatImagePart("image/png", [1, 2, 3])],
        };

        Assert.Null(message.GetText());
    }

    [Fact]
    public void GetText_JoinsTextParts_AndIgnoresImages()
    {
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content =
            [
                new ChatTextPart("first"),
                new ChatImagePart("image/png", [1, 2, 3]),
                new ChatTextPart("second"),
            ],
        };

        Assert.Equal($"first{Environment.NewLine}second", message.GetText());
    }

    [Fact]
    public void ToString_TruncatesLongContent_AndIncludesMetadata()
    {
        var message = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText("012345678901234567890123"),
            Name = "assistant",
            ToolCallId = "call-1",
            ToolCalls = [new ChatToolCall("call-2", "search", "{}")],
        };

        var text = message.ToString();

        Assert.Contains("Message: Role=assistant, Content=\"01234567890123456789...\", ", text);
        Assert.Contains("Name=assistant", text);
        Assert.Contains("ToolCallId=call-1", text);
        Assert.Contains("ToolCalls=[search (Id=call-2, Arguments=\"{}\")]", text);
    }

    [Fact]
    public void ToString_DoesNotTruncateContentAtLimit()
    {
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = MessageFactory.FromText("01234567890123456789"),
        };

        Assert.Contains("Content=\"01234567890123456789\"", message.ToString());
    }

    [Fact]
    public void ToString_ShowsMultimodal_WhenContentHasNoTextPart()
    {
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatImagePart("image/png", [1])],
        };

        Assert.Contains("Content=\"(multimodal)\"", message.ToString());
    }

    [Fact]
    public void ToString_ShowsNullContent_WhenContentIsNull()
    {
        var message = new ChatMessage { Role = SetRole.SetUser() };

        var text = message.ToString();

        Assert.Contains("Content=\"(null)\"", text);
        Assert.Contains("Name=(null)", text);
        Assert.Contains("ToolCallId=(null)", text);
        Assert.Contains("ToolCalls=[(none)]", text);
    }

    [Fact]
    public void ToString_FullMode_DoesNotTruncateContent()
    {
        const string content = "012345678901234567890123";

        var message = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText(content),
        };

        var text = message.ToString(FullMode: true);

        Assert.Contains($"Content=\"{content}\"", text);
    }

    [Theory]
    [InlineData("{}", "{}")]
    [InlineData("", "{}")]
    [InlineData("   ", "{}")]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    public void ChatToolCall_ArgumentsOrDefault_ReplacesBlankArguments(string arguments, string expected)
    {
        var call = new ChatToolCall("id", "name", arguments);

        Assert.Equal(expected, call.ArgumentsOrDefault);
    }

    [Fact]
    public void ChatToolCall_ToString_FormatsCall()
    {
        var call = new ChatToolCall("call-1", "search", "{\"q\":\"x\"}");

        Assert.Equal("search (Id=call-1, Arguments=\"{\"q\":\"x\"}\")", call.ToString());
    }
}
