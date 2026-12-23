using System.Text.Json;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Responce;

namespace NCMS.Tests.Core;

public class AnthropicResponseParserTests
{
    [Fact]
    public void ParseCompletion_ParsesTextThinkingToolsAndUsage()
    {
        const string json = """
        {
          "id": "msg_1",
          "model": "claude-test",
          "role": "assistant",
          "stop_reason": "tool_use",
          "content": [
            { "type": "thinking", "thinking": "hmm", "signature": "sig" },
            { "type": "text", "text": "Hello " },
            { "type": "text", "text": "world" },
            { "type": "tool_use", "id": "c1", "name": "search", "input": { "q": "x" } }
          ],
          "usage": {
            "input_tokens": 10,
            "output_tokens": 4,
            "cache_read_input_tokens": 3,
            "cache_creation_input_tokens": 2,
            "output_tokens_details": { "thinking_tokens": 1 }
          }
        }
        """;

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("assistant", answer.Role);
        Assert.Equal("Hello world", answer.Content);
        Assert.Equal("hmm", answer.Reasoning);
        Assert.Equal("sig", answer.ReasoningSignature);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("c1", call.Id);
        Assert.Equal("search", call.Name);
        Assert.Equal("{ \"q\": \"x\" }", call.Arguments);
        Assert.Equal(ApiType.Anthropic, answer.MetaInfo.Provider);
        Assert.Equal("claude-test", answer.MetaInfo.Model);
        Assert.Equal("msg_1", answer.MetaInfo.ResponseId);
        Assert.Equal("tool_use", answer.MetaInfo.FinishReason);
        Assert.Equal(10, answer.MetaInfo.InputTokens);
        Assert.Equal(4, answer.MetaInfo.OutputTokens);
        Assert.Equal(19, answer.MetaInfo.TotalTokens);
        Assert.Equal(5, answer.MetaInfo.CachedInputTokens);
        Assert.Equal(1, answer.MetaInfo.ReasoningTokens);
    }

    [Fact]
    public void ParseCompletion_EmptyContent_ProducesEmptyAnswer()
    {
        const string json = """{ "content": [] }""";

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("assistant", answer.Role);
        Assert.Null(answer.Content);
        Assert.Null(answer.Reasoning);
        Assert.Null(answer.ReasoningSignature);
        Assert.Empty(answer.ToolCalls);
        Assert.Null(answer.MetaInfo.InputTokens);
        Assert.Null(answer.MetaInfo.OutputTokens);
        Assert.Null(answer.MetaInfo.TotalTokens);
        Assert.Null(answer.MetaInfo.CachedInputTokens);
    }

    [Theory]
    [InlineData("""{ "content": [], "usage": { "input_tokens": 5 } }""", 5)]
    [InlineData("""{ "content": [], "usage": { "output_tokens": 2 } }""", 2)]
    public void ParseCompletion_ComputesTotalTokensFromAvailableCounters(
        string json,
        int expectedTotal)
    {
        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal(expectedTotal, answer.MetaInfo.TotalTokens);
    }

    [Theory]
    [InlineData(
        """{ "content": [], "usage": { "input_tokens": 10, "cache_read_input_tokens": 60 } }""",
        70)]
    [InlineData(
        """{ "content": [], "usage": { "output_tokens": 5, "cache_creation_input_tokens": 40 } }""",
        45)]
    [InlineData(
        """{ "content": [], "usage": { "cache_read_input_tokens": 25 } }""",
        25)]
    public void ParseCompletion_CountsCachedTokensInTotal(string json, int expectedTotal)
    {
        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal(expectedTotal, answer.MetaInfo.TotalTokens);
    }

    [Fact]
    public void ParseCompletion_MissingRole_DefaultsToAssistant()
    {
        const string json = """
        { "content": [{ "type": "text", "text": "hi" }] }
        """;

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("assistant", answer.Role);
        Assert.Equal("hi", answer.Content);
    }

    [Fact]
    public void ParseCompletion_ConcatenatesThinkingBlocks_AndKeepsLastSignature()
    {
        const string json = """
        {
          "content": [
            { "type": "thinking", "thinking": "a", "signature": "sig1" },
            { "type": "thinking", "thinking": "b", "signature": "sig2" },
            { "type": "text", "text": "answer" }
          ]
        }
        """;

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("ab", answer.Reasoning);
        Assert.Equal("sig2", answer.ReasoningSignature);
    }

    [Theory]
    [InlineData("""{ "type": "tool_use", "id": "c1", "name": "fn" }""")]
    [InlineData("""{ "type": "tool_use", "id": "c1", "name": "fn", "input": "bad" }""")]
    public void ParseCompletion_ToolUseWithInvalidInput_FallsBackToEmptyObject(string block)
    {
        var json = $$"""{ "content": [{{block}}] }""";

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("{}", Assert.Single(answer.ToolCalls).Arguments);
    }

    [Fact]
    public void ParseCompletion_SkipsToolUseWithoutIdOrName()
    {
        const string json = """
        {
          "content": [
            { "type": "tool_use", "id": "", "name": "fn", "input": {} },
            { "type": "tool_use", "id": "c1", "name": " ", "input": {} },
            { "type": "tool_use", "id": "c2", "name": "ok", "input": {} }
          ]
        }
        """;

        var answer = AnthropicResponseParser.ParseCompletion(json);

        Assert.Equal("c2", Assert.Single(answer.ToolCalls).Id);
    }

    [Fact]
    public void ParseCompletion_ApiError_ThrowsWithMessage()
    {
        const string json = """
        { "type": "error", "error": { "type": "invalid_request_error", "message": "bad key" } }
        """;

        var exception = Assert.Throws<InvalidDataException>(
            () => AnthropicResponseParser.ParseCompletion(json));

        Assert.Contains("Anthropic API error: bad key", exception.Message);
    }

    [Fact]
    public void ParseCompletion_ApiErrorWithoutMessage_IncludesRawBody()
    {
        const string json = """{ "type": "error" }""";

        var exception = Assert.Throws<InvalidDataException>(
            () => AnthropicResponseParser.ParseCompletion(json));

        Assert.Contains("Anthropic API error:", exception.Message);
        Assert.Contains("error", exception.Message);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "content": "nope" }""")]
    public void ParseCompletion_MissingContentArray_Throws(string json)
    {
        Assert.Throws<InvalidDataException>(
            () => AnthropicResponseParser.ParseCompletion(json));
    }

    [Fact]
    public void StreamParser_IgnoresBlankAndCommentLines()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();

        Assert.Empty(parser.ProcessLine(""));
        Assert.Empty(parser.ProcessLine("   "));
        Assert.Empty(parser.ProcessLine("event"));
        Assert.Empty(parser.ProcessLine(": keep-alive"));
        Assert.Empty(parser.ProcessLine("event: ping"));
        Assert.Empty(parser.ProcessLine("data: {}"));
    }

    [Fact]
    public void StreamParser_ParsesFullMessageLifecycle()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();

        Assert.Empty(parser.ProcessLine("event: message_start"));
        Assert.Empty(parser.ProcessLine(
            """data: {"type":"message_start","message":{"id":"msg_1","model":"claude","usage":{"input_tokens":10}}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_start"));
        Assert.Empty(parser.ProcessLine(
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_delta"));
        var textPart = Assert.Single(parser.ProcessLine(
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hi"}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_delta"));
        var thinkingPart = Assert.Single(parser.ProcessLine(
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"thinking_delta","thinking":"think"}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_delta"));
        Assert.Empty(parser.ProcessLine(
            """data: {"type":"content_block_delta","index":1,"delta":{"type":"signature_delta","signature":"sig"}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_start"));
        var toolStart = Assert.Single(parser.ProcessLine(
            """data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"c1","name":"search"}}"""));

        Assert.Empty(parser.ProcessLine("event: content_block_delta"));
        var toolDelta = Assert.Single(parser.ProcessLine(
            """data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"q\":\"x\"}"}}"""));

        Assert.Empty(parser.ProcessLine("event: message_delta"));
        Assert.Empty(parser.ProcessLine(
            """data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":4}}"""));

        Assert.Equal(StreamPartType.Content, textPart.Type);
        Assert.Equal("Hi", textPart.Text);
        Assert.Equal(StreamPartType.Reasoning, thinkingPart.Type);
        Assert.Equal("think", thinkingPart.Text);
        Assert.Equal(StreamPartType.ToolCall, toolStart.Type);
        Assert.Equal("", toolStart.Text);
        Assert.Equal(2, toolStart.ToolIndex);
        Assert.Equal("c1", toolStart.ToolCallId);
        Assert.Equal("search", toolStart.ToolName);
        Assert.Equal(StreamPartType.ToolCall, toolDelta.Type);
        Assert.Equal("{\"q\":\"x\"}", toolDelta.Text);
        Assert.Equal("c1", toolDelta.ToolCallId);

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());
        Assert.Equal("assistant", answer.Role);
        Assert.Equal("Hi", answer.Content);
        Assert.Equal("think", answer.Reasoning);
        Assert.Equal("sig", answer.ReasoningSignature);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal(new ChatToolCall("c1", "search", "{\"q\":\"x\"}"), call);
        Assert.Equal(ApiType.Anthropic, answer.MetaInfo.Provider);
        Assert.Equal("msg_1", answer.MetaInfo.ResponseId);
        Assert.Equal("claude", answer.MetaInfo.Model);
        Assert.Equal("tool_use", answer.MetaInfo.FinishReason);
        Assert.Equal(10, answer.MetaInfo.InputTokens);
        Assert.Equal(4, answer.MetaInfo.OutputTokens);
        Assert.Equal(14, answer.MetaInfo.TotalTokens);
    }

    [Fact]
    public void StreamParser_UsesDataType_WhenEventLineIsMissing()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();

        var part = Assert.Single(parser.ProcessLine(
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hi"}}"""));

        Assert.Equal("Hi", part.Text);
    }

    [Fact]
    public void StreamParser_ToolCallWithoutArguments_CompletesWithEmptyObject()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();
        parser.ProcessLine("event: content_block_start");
        parser.ProcessLine(
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"c1","name":"fn"}}""");

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());

        Assert.Equal(new ChatToolCall("c1", "fn", "{}"), Assert.Single(answer.ToolCalls));
    }

    [Fact]
    public void StreamParser_CompleteReturnsNull_WhenNothingCollected()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();

        Assert.Null(parser.Complete());

        parser.ProcessLine("event: message_start");
        parser.ProcessLine(
            """data: {"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":5}}}""");

        Assert.Null(parser.Complete());
    }

    [Fact]
    public void StreamParser_ErrorEvent_ThrowsWithMessage()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();
        parser.ProcessLine("event: error");

        var exception = Assert.Throws<InvalidDataException>(
            () => parser.ProcessLine(
                """data: {"type":"error","error":{"message":"overloaded"}}"""));

        Assert.Contains("Anthropic stream error: overloaded", exception.Message);
    }

    [Theory]
    [InlineData("""data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"x"}}""")]
    [InlineData("""data: {"type":"content_block_start","index":0}""")]
    [InlineData("""data: {"type":"content_block_delta","index":0,"delta":{"type":"unknown_delta"}}""")]
    [InlineData("""data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":""}}""")]
    [InlineData("""data: {"type":"content_block_delta","index":0,"delta":{"type":"input_json_delta","partial_json":""}}""")]
    public void StreamParser_UnsupportedOrEmptyEvents_ReturnNoParts(string line)
    {
        var parser = AnthropicResponseParser.CreateStreamParser();

        Assert.Empty(parser.ProcessLine(line));
    }

    [Fact]
    public void StreamParser_ReadsCacheAndThinkingUsage()
    {
        var parser = AnthropicResponseParser.CreateStreamParser();
        parser.ProcessLine("event: message_start");
        parser.ProcessLine(
            """data: {"type":"message_start","message":{"id":"msg_1","usage":{"input_tokens":10,"cache_read_input_tokens":3,"cache_creation_input_tokens":2}}}""");
        parser.ProcessLine("event: content_block_delta");
        parser.ProcessLine(
            """data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"x"}}""");
        parser.ProcessLine("event: message_delta");
        parser.ProcessLine(
            """data: {"type":"message_delta","delta":{},"usage":{"output_tokens":4,"output_tokens_details":{"thinking_tokens":1}}}""");

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());

        Assert.Equal(5, answer.MetaInfo.CachedInputTokens);
        Assert.Equal(1, answer.MetaInfo.ReasoningTokens);
        Assert.Equal(19, answer.MetaInfo.TotalTokens);
    }

    [Fact]
    public void ParseCompletion_InvalidJson_Throws()
    {
        Assert.ThrowsAny<JsonException>(() => AnthropicResponseParser.ParseCompletion("{"));
    }
}
