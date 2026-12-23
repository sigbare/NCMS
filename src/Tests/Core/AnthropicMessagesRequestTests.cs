using System.Text.Json;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;
using NCMS.Tests.Core;

namespace Tests.Core;

public class AnthropicMessagesRequestTests
{
    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static ChatMessage Assistant(string text) => new()
    {
        Role = SetRole.SetAssistant(),
        Content = MessageFactory.FromText(text),
    };

    private static string Serialize(AnthropicMessagesRequest request) =>
        JsonSerializer.Serialize(request, JsonContext.Default.AnthropicMessagesRequest);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    [Fact]
    public void Create_WithoutThinking_MapsSamplingAndModel()
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = 2048;
        settings.Stream = true;
        settings.Thinking.Enabled = false;

        var request = AnthropicMessagesRequest.Create(settings, [User("hi")]);

        Assert.Equal("test-model", request.Model);
        Assert.Equal(2048, request.MaxTokens);
        Assert.True(request.Stream);
        Assert.Null(request.Thinking);
        Assert.Null(request.OutputConfig);
        Assert.Equal(settings.Temperature, request.Temperature);
        Assert.Equal(settings.Top_P, request.TopP);
    }

    [Theory]
    [InlineData(ThinkingEffort.Low, 4096, 1024)]
    [InlineData(ThinkingEffort.High, 4096, 2048)]
    [InlineData(ThinkingEffort.Max, 4096, 4095)]
    [InlineData(ThinkingEffort.High, 2000, 1024)]
    [InlineData(ThinkingEffort.High, 1100, 1024)]
    [InlineData(ThinkingEffort.Max, 2000, 1999)]
    [InlineData(ThinkingEffort.Low, 5000, 1250)]
    public void Create_WithThinking_ComputesBudgetAndDisablesSampling(
        ThinkingEffort effort,
        int maxTokens,
        int expectedBudget)
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = maxTokens;
        settings.Thinking.Enabled = true;
        settings.Thinking.Effort = effort;

        var request = AnthropicMessagesRequest.Create(settings, [User("hi")]);

        var thinking = Assert.IsType<AnthropicThinking>(request.Thinking);
        Assert.Equal("enabled", thinking.Type);
        Assert.Equal(expectedBudget, thinking.BudgetTokens);
        Assert.Equal(settings.Thinking.EffortValue, request.OutputConfig!.Effort);
        Assert.Null(request.Temperature);
        Assert.Null(request.TopP);
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(1025)]
    public void Create_WithThinking_DisabledWhenMaxTokensTooSmall(int maxTokens)
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = maxTokens;
        settings.Thinking.Enabled = true;

        var request = AnthropicMessagesRequest.Create(settings, [User("hi")]);

        Assert.Null(request.Thinking);
        Assert.Null(request.OutputConfig);
        Assert.Equal(settings.Temperature, request.Temperature);
    }

    [Fact]
    public void Create_ZeroMaxTokens_UsesDefault()
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = 0;
        settings.Thinking.Enabled = true;
        settings.Thinking.Effort = ThinkingEffort.High;

        var request = AnthropicMessagesRequest.Create(settings, [User("hi")]);

        Assert.Equal(4096, request.MaxTokens);
        Assert.Equal(2048, request.Thinking!.BudgetTokens);
    }

    [Fact]
    public void Serialize_ThinkingRequest_ContainsThinkingAndOutputConfig()
    {
        var settings = TestSettings.Create();
        settings.Thinking.Enabled = true;
        settings.Thinking.Effort = ThinkingEffort.Max;

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [User("hi")])));

        Assert.Equal("enabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal(4095, root.GetProperty("thinking").GetProperty("budget_tokens").GetInt32());
        Assert.Equal("max", root.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.False(root.TryGetProperty("top_p", out _));
    }

    [Fact]
    public void Create_ExtractsSystemMessages_AndExcludesThemFromMessages()
    {
        var settings = TestSettings.Create();
        ChatMessage[] messages =
        [
            new() { Role = SetRole.SetSystem(), Content = MessageFactory.FromText("first") },
            new() { Role = SetRole.SetSystem(), Content = MessageFactory.FromText("second") },
            User("question"),
        ];

        var request = AnthropicMessagesRequest.Create(settings, messages);

        Assert.Equal(
            $"first{Environment.NewLine}{Environment.NewLine}second",
            request.System!.Value.GetString());
        var message = Assert.Single(request.Messages);
        Assert.Equal("user", message.Role);
    }

    [Fact]
    public void Create_BlankSystemMessages_AreIgnored()
    {
        var settings = TestSettings.Create();
        ChatMessage[] messages =
        [
            new() { Role = SetRole.SetSystem(), Content = MessageFactory.FromText("   ") },
            User("question"),
        ];

        var request = AnthropicMessagesRequest.Create(settings, messages);

        Assert.Null(request.System);
    }

    [Fact]
    public void Create_MergesConsecutiveMessagesWithSameRole()
    {
        var settings = TestSettings.Create();

        var request = AnthropicMessagesRequest.Create(
            settings,
            [User("a"), User("b"), Assistant("c")]);

        Assert.Equal(2, request.Messages.Count);
        Assert.Equal("user", request.Messages[0].Role);
        Assert.Equal(2, request.Messages[0].Content.Count);
        Assert.Equal("assistant", request.Messages[1].Role);
        Assert.Single(request.Messages[1].Content);
    }

    [Fact]
    public void Create_ToolMessage_BecomesUserToolResultBlock()
    {
        var settings = TestSettings.Create();
        var tool = new ChatMessage
        {
            Role = SetRole.SetTool(),
            ToolCallId = "c1",
            Content = MessageFactory.FromText("42"),
        };

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [tool])));

        var message = root.GetProperty("messages")[0];
        Assert.Equal("user", message.GetProperty("role").GetString());
        var block = message.GetProperty("content")[0];
        Assert.Equal("tool_result", block.GetProperty("type").GetString());
        Assert.Equal("c1", block.GetProperty("tool_use_id").GetString());
        Assert.Equal("42", block.GetProperty("content").GetString());
    }

    [Fact]
    public void Create_ToolMessage_JoinsTextPartsAndHandlesEmptyContent()
    {
        var settings = TestSettings.Create();
        var multi = new ChatMessage
        {
            Role = SetRole.SetTool(),
            ToolCallId = "c1",
            Content = [new ChatTextPart("a"), new ChatTextPart("b")],
        };
        var empty = new ChatMessage { Role = SetRole.SetTool(), ToolCallId = "c2" };

        var request = AnthropicMessagesRequest.Create(settings, [multi, empty]);

        var first = request.Messages[0].Content[0];
        Assert.Equal($"a{Environment.NewLine}b", first.GetProperty("content").GetString());
        var second = request.Messages[0].Content[1];
        Assert.Equal("", second.GetProperty("content").GetString());
    }

    [Fact]
    public void Create_ImagePart_BecomesBase64ImageBlock()
    {
        var settings = TestSettings.Create();
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatImagePart("image/png", [1, 2, 3])],
        };

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [message])));

        var block = root.GetProperty("messages")[0].GetProperty("content")[0];
        Assert.Equal("image", block.GetProperty("type").GetString());
        var source = block.GetProperty("source");
        Assert.Equal("base64", source.GetProperty("type").GetString());
        Assert.Equal("image/png", source.GetProperty("media_type").GetString());
        Assert.Equal(
            Convert.ToBase64String(new byte[] { 1, 2, 3 }),
            source.GetProperty("data").GetString());
    }

    [Fact]
    public void Create_AssistantWithReasoningAndSignature_AddsThinkingBlockFirst()
    {
        var settings = TestSettings.Create();
        var message = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText("answer"),
            Reasoning = "thought",
            ReasoningSignature = "sig",
        };

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [message])));

        var content = root.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("thinking", content[0].GetProperty("type").GetString());
        Assert.Equal("thought", content[0].GetProperty("thinking").GetString());
        Assert.Equal("sig", content[0].GetProperty("signature").GetString());
        Assert.Equal("text", content[1].GetProperty("type").GetString());
        Assert.Equal("answer", content[1].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(null, "sig")]
    [InlineData("thought", null)]
    [InlineData("thought", " ")]
    public void Create_AssistantWithIncompleteReasoning_OmitsThinkingBlock(
        string? reasoning,
        string? signature)
    {
        var settings = TestSettings.Create();
        var message = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText("answer"),
            Reasoning = reasoning,
            ReasoningSignature = signature,
        };

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [message])));

        var content = root.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
    }

    [Theory]
    [InlineData("{\"q\":\"x\"}", "x")]
    [InlineData("not json", null)]
    [InlineData(" ", null)]
    public void Create_ToolCalls_BecomeToolUseBlocksWithParsedInput(
        string arguments,
        string? expectedQuery)
    {
        var settings = TestSettings.Create();
        var message = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            ToolCalls = [new ChatToolCall("c1", "search", arguments)],
        };

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [message])));

        var block = root.GetProperty("messages")[0].GetProperty("content")[0];
        Assert.Equal("tool_use", block.GetProperty("type").GetString());
        Assert.Equal("c1", block.GetProperty("id").GetString());
        Assert.Equal("search", block.GetProperty("name").GetString());
        var input = block.GetProperty("input");
        Assert.Equal(JsonValueKind.Object, input.ValueKind);
        if (expectedQuery is null)
            Assert.Empty(input.EnumerateObject());
        else
            Assert.Equal(expectedQuery, input.GetProperty("q").GetString());
    }

    [Fact]
    public void Serialize_Tools_MapAndNormalizeSchema()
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
                },
            },
            new Tool
            {
                Function = new ToolFunction { Name = "without_schema", Description = "default" },
            },
        ];

        var root = Parse(Serialize(AnthropicMessagesRequest.Create(settings, [User("hi")])));

        var tools = root.GetProperty("tools");
        Assert.Equal(2, tools.GetArrayLength());
        Assert.Equal("with_schema", tools[0].GetProperty("name").GetString());
        Assert.Equal("has schema", tools[0].GetProperty("description").GetString());
        Assert.Equal(
            "string",
            tools[0].GetProperty("input_schema").GetProperty("properties").GetProperty("q")
                .GetProperty("type").GetString());
        Assert.Equal(
            "object",
            tools[1].GetProperty("input_schema").GetProperty("type").GetString());
    }

    [Fact]
    public void Create_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(
            () => AnthropicMessagesRequest.Create(null!, [User("hi")]));
        Assert.Throws<ArgumentNullException>(
            () => AnthropicMessagesRequest.Create(TestSettings.Create(), null!));
    }
}
