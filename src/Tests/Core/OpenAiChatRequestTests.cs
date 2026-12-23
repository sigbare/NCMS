using System.Text.Json;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;

namespace NCMS.Tests.Core;

public class OpenAiChatRequestTests
{
    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static string Serialize(OpenAiChatRequest request) =>
        JsonSerializer.Serialize(request, JsonContext.Default.OpenAiChatRequest);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Create_MapsSettingsAndThinking()
    {
        var settings = TestSettings.Create();
        settings.Temperature = 0.2;
        settings.Top_P = 0.4;
        settings.MaxTokens = 123;
        settings.Stream = true;
        settings.Thinking.Enabled = true;
        settings.Thinking.Effort = ThinkingEffort.Low;

        var request = OpenAiChatRequest.Create(settings, [User("hi")]);

        Assert.Equal("test-model", request.Model);
        Assert.Equal(0.2d, request.Temperature);
        Assert.Equal(0.4d, request.TopP);
        Assert.Equal(123, request.MaxTokens);
        Assert.True(request.Stream);
        Assert.Equal(new OpenAiMessage.StreamOptions(true), request.StreamOptions);
        Assert.Equal("enabled", request.Thinking!.Type);
        Assert.Equal("low", request.ReasoningEffort);
    }

    [Fact]
    public void Serialize_WithThinkingDisabled_OmitsDisabledOptions()
    {
        var settings = TestSettings.Create();
        settings.Thinking.Enabled = false;
        settings.Thinking.Effort = ThinkingEffort.Max;

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [User("hi")])));

        Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("reasoning_effort", out _));
        Assert.False(root.TryGetProperty("stream_options", out _));
        Assert.False(root.TryGetProperty("tools", out _));
    }

    [Fact]
    public void Serialize_WithStream_IncludesStreamOptions()
    {
        var settings = TestSettings.Create();
        settings.Stream = true;

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [User("hi")])));

        Assert.True(root.GetProperty("stream").GetBoolean());
        Assert.True(
            root.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
    }

    [Fact]
    public void Serialize_ZeroMaxTokens_IsOmitted()
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = 0;

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [User("hi")])));

        Assert.False(root.TryGetProperty("max_tokens", out _));
    }

    [Fact]
    public void Serialize_SingleTextMessage_UsesStringContent()
    {
        var settings = TestSettings.Create();

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [User("hello")])));

        var message = root.GetProperty("messages")[0];
        Assert.Equal("user", message.GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.String, message.GetProperty("content").ValueKind);
        Assert.Equal("hello", message.GetProperty("content").GetString());
    }

    [Fact]
    public void Serialize_MultimodalMessage_UsesContentArray()
    {
        var settings = TestSettings.Create();
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatTextPart("look"), new ChatImagePart("image/png", [1, 2, 3])],
        };

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [message])));

        var content = root.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(JsonValueKind.Array, content.ValueKind);
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("look", content[0].GetProperty("text").GetString());
        Assert.Equal("image_url", content[1].GetProperty("type").GetString());
        Assert.Equal(
            $"data:image/png;base64,{Convert.ToBase64String(new byte[] { 1, 2, 3 })}",
            content[1].GetProperty("image_url").GetProperty("url").GetString());
    }

    [Fact]
    public void Serialize_MapsToolCallsAndToolMessageFields()
    {
        var settings = TestSettings.Create();
        var assistant = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText("calling"),
            ToolCalls =
            [
                new ChatToolCall("c1", "search", "{\"q\":\"x\"}"),
                new ChatToolCall("c2", "fallback", " "),
            ],
        };
        var tool = new ChatMessage
        {
            Role = SetRole.SetTool(),
            ToolCallId = "c1",
            Name = "search",
            Content = MessageFactory.FromText("result"),
        };

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [assistant, tool])));

        var calls = root.GetProperty("messages")[0].GetProperty("tool_calls");
        Assert.Equal(2, calls.GetArrayLength());
        Assert.Equal("c1", calls[0].GetProperty("id").GetString());
        Assert.Equal("function", calls[0].GetProperty("type").GetString());
        Assert.Equal("search", calls[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal(
            "{\"q\":\"x\"}",
            calls[0].GetProperty("function").GetProperty("arguments").GetString());
        Assert.Equal(
            "{}",
            calls[1].GetProperty("function").GetProperty("arguments").GetString());

        var toolMessage = root.GetProperty("messages")[1];
        Assert.Equal("c1", toolMessage.GetProperty("tool_call_id").GetString());
        Assert.Equal("search", toolMessage.GetProperty("name").GetString());
        Assert.Equal("result", toolMessage.GetProperty("content").GetString());
    }

    [Fact]
    public void Serialize_MapsTools_AndNormalizesMissingSchema()
    {
        var settings = TestSettings.Create();
        settings.Tools =
        [
            new Tool
            {
                Function = new ToolFunction
                {
                    Name = "with_schema",
                    Description = "has schema",
                    Parameters = Parse("""{"type":"object","properties":{"q":{"type":"string"}}}"""),
                    Strict = false,
                },
            },
            new Tool
            {
                Function = new ToolFunction
                {
                    Name = "without_schema",
                    Description = "default schema",
                },
            },
        ];

        var root = Parse(Serialize(OpenAiChatRequest.Create(settings, [User("hi")])));

        var tools = root.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.Equal("function", tools[0].GetProperty("type").GetString());
        var first = tools[0].GetProperty("function");
        Assert.Equal("with_schema", first.GetProperty("name").GetString());
        Assert.Equal("has schema", first.GetProperty("description").GetString());
        Assert.False(first.GetProperty("strict").GetBoolean());
        Assert.Equal(
            JsonValueKind.String,
            first.GetProperty("parameters").GetProperty("properties").GetProperty("q")
                .GetProperty("type").ValueKind);
        var second = tools[1].GetProperty("function");
        Assert.Equal("without_schema", second.GetProperty("name").GetString());
        Assert.Equal(
            "object",
            second.GetProperty("parameters").GetProperty("type").GetString());
        Assert.True(second.GetProperty("strict").GetBoolean());
    }

    [Fact]
    public void Create_EmptyTools_LeavesToolsNull()
    {
        var settings = TestSettings.Create();
        settings.Tools = [];

        var request = OpenAiChatRequest.Create(settings, [User("hi")]);

        Assert.Null(request.Tools);
    }
}
