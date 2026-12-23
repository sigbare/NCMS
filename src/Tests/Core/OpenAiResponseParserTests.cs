using System.Text.Json;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Responce;

namespace NCMS.Tests.Core;

public class OpenAiResponseParserTests
{
    [Fact]
    public void ParseCompletion_ParsesContentMetadataAndUsage()
    {
        const string json = """
        {
          "id": "resp-1",
          "model": "gpt-test",
          "choices": [
            {
              "finish_reason": "stop",
              "message": { "role": "assistant", "content": "hello" }
            }
          ],
          "usage": {
            "prompt_tokens": 10,
            "completion_tokens": 5,
            "total_tokens": 15,
            "prompt_tokens_details": { "cached_tokens": 3 },
            "completion_tokens_details": { "reasoning_tokens": 2 }
          }
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal("assistant", answer.Role);
        Assert.Equal("hello", answer.Content);
        Assert.Null(answer.Reasoning);
        Assert.Null(answer.ReasoningSignature);
        Assert.Empty(answer.ToolCalls);
        Assert.Equal(ApiType.OpenAi, answer.MetaInfo.Provider);
        Assert.Equal("gpt-test", answer.MetaInfo.Model);
        Assert.Equal("resp-1", answer.MetaInfo.ResponseId);
        Assert.Equal("stop", answer.MetaInfo.FinishReason);
        Assert.Equal(10, answer.MetaInfo.InputTokens);
        Assert.Equal(5, answer.MetaInfo.OutputTokens);
        Assert.Equal(15, answer.MetaInfo.TotalTokens);
        Assert.Equal(3, answer.MetaInfo.CachedInputTokens);
        Assert.Equal(2, answer.MetaInfo.ReasoningTokens);
    }

    [Fact]
    public void ParseCompletion_ComputesTotalTokens_WhenMissing()
    {
        const string json = """
        {
          "choices": [{ "message": { "role": "assistant", "content": "x" } }],
          "usage": { "prompt_tokens": 7, "completion_tokens": 3 }
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal(7, answer.MetaInfo.InputTokens);
        Assert.Equal(3, answer.MetaInfo.OutputTokens);
        Assert.Equal(10, answer.MetaInfo.TotalTokens);
        Assert.Null(answer.MetaInfo.CachedInputTokens);
        Assert.Null(answer.MetaInfo.ReasoningTokens);
    }

    [Fact]
    public void ParseCompletion_WithoutUsage_LeavesTokensNull()
    {
        const string json = """
        { "choices": [{ "message": { "role": "assistant", "content": "x" } }] }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Null(answer.MetaInfo.InputTokens);
        Assert.Null(answer.MetaInfo.OutputTokens);
        Assert.Null(answer.MetaInfo.TotalTokens);
    }

    [Fact]
    public void ParseCompletion_PrefersPromptCacheHitTokens()
    {
        const string json = """
        {
          "choices": [{ "message": { "role": "assistant", "content": "x" } }],
          "usage": {
            "prompt_cache_hit_tokens": 4,
            "prompt_tokens_details": { "cached_tokens": 9 }
          }
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal(4, answer.MetaInfo.CachedInputTokens);
    }

    [Theory]
    [InlineData("reasoning")]
    [InlineData("reasoning_content")]
    public void ParseCompletion_ReadsReasoning(string propertyName)
    {
        var json = $$"""
        {
          "choices": [{ "message": { "role": "assistant", "content": "x", "{{propertyName}}": "thinking" } }]
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal("thinking", answer.Reasoning);
    }

    [Fact]
    public void ParseCompletion_PrefersReasoningOverReasoningContent()
    {
        const string json = """
        {
          "choices": [{
            "message": {
              "role": "assistant",
              "content": "x",
              "reasoning": "primary",
              "reasoning_content": "fallback"
            }
          }]
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal("primary", answer.Reasoning);
    }

    [Fact]
    public void ParseCompletion_JoinsTextPartsOfArrayContent()
    {
        const string json = """
        {
          "choices": [{
            "message": {
              "role": "assistant",
              "content": [
                { "type": "text", "text": "a" },
                { "type": "image_url", "image_url": { "url": "data:x" } },
                { "type": "text", "text": "b" }
              ]
            }
          }]
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal("ab", answer.Content);
    }

    [Fact]
    public void ParseCompletion_MissingContent_ReturnsEmptyString()
    {
        const string json = """
        { "choices": [{ "message": { "role": "assistant" } }] }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal("", answer.Content);
    }

    [Fact]
    public void ParseCompletion_ParsesToolCalls()
    {
        const string json = """
        {
          "choices": [{
            "message": {
              "role": "assistant",
              "tool_calls": [
                { "id": "c1", "function": { "name": "search", "arguments": "{\"q\":1}" } },
                { "id": "c2", "function": { "name": "obj", "arguments": { "a": 1 } } },
                { "id": "c3", "function": { "name": "noargs" } },
                { "id": "", "function": { "name": "missing_id" } },
                { "function": { "name": "no_id" } },
                { "id": "c4", "function": { "name": " " } },
                { "id": "c5" }
              ]
            }
          }]
        }
        """;

        var answer = OpenAiResponseParser.ParseCompletion(json);

        Assert.Equal(3, answer.ToolCalls.Count);
        Assert.Equal(new ChatToolCall("c1", "search", "{\"q\":1}"), answer.ToolCalls[0]);
        Assert.Equal("c2", answer.ToolCalls[1].Id);
        Assert.Equal("obj", answer.ToolCalls[1].Name);
        Assert.Equal("{ \"a\": 1 }", answer.ToolCalls[1].Arguments);
        Assert.Equal(new ChatToolCall("c3", "noargs", "{}"), answer.ToolCalls[2]);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "choices": [] }""")]
    [InlineData("""{ "choices": "nope" }""")]
    public void ParseCompletion_InvalidChoices_Throws(string json)
    {
        Assert.Throws<InvalidDataException>(() => OpenAiResponseParser.ParseCompletion(json));
    }

    [Theory]
    [InlineData("""{ "choices": [{ "message": {} }] }""")]
    [InlineData("""{ "choices": [{ "message": { "role": "" } }] }""")]
    public void ParseCompletion_MissingRole_Throws(string json)
    {
        Assert.Throws<InvalidDataException>(() => OpenAiResponseParser.ParseCompletion(json));
    }

    [Fact]
    public void ParseCompletion_InvalidJson_Throws()
    {
        Assert.ThrowsAny<JsonException>(() => OpenAiResponseParser.ParseCompletion("{"));
    }

    [Fact]
    public void StreamParser_IgnoresNonDataAndDoneLines()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();

        Assert.Empty(parser.ProcessLine(""));
        Assert.Empty(parser.ProcessLine(": comment"));
        Assert.Empty(parser.ProcessLine("event: message"));
        Assert.Empty(parser.ProcessLine("data: [DONE]"));
        Assert.Empty(parser.ProcessLine("data:   "));
    }

    [Fact]
    public void StreamParser_AccumulatesContentAndMetadata()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();

        var first = parser.ProcessLine(
            """data: {"id":"r1","model":"m","choices":[{"delta":{"content":"Hel"}}]}""");
        var second = parser.ProcessLine(
            """data: {"id":"r1","model":"m","choices":[{"delta":{"content":"lo"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""");

        var part = Assert.Single(first);
        Assert.Equal(StreamPartType.Content, part.Type);
        Assert.Equal("Hel", part.Text);
        Assert.Equal("lo", Assert.Single(second).Text);

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());
        Assert.Equal("assistant", answer.Role);
        Assert.Equal("Hello", answer.Content);
        Assert.Null(answer.Reasoning);
        Assert.Empty(answer.ToolCalls);
        Assert.Equal("r1", answer.MetaInfo.ResponseId);
        Assert.Equal("m", answer.MetaInfo.Model);
        Assert.Equal("stop", answer.MetaInfo.FinishReason);
        Assert.Equal(10, answer.MetaInfo.InputTokens);
        Assert.Equal(2, answer.MetaInfo.OutputTokens);
        Assert.Equal(12, answer.MetaInfo.TotalTokens);
    }

    [Fact]
    public void StreamParser_AccumulatesReasoningAndContent()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();

        var reasoningPart = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"reasoning_content":"think "}}]}"""));
        var continuation = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"reasoning":"more"}}]}"""));
        var contentPart = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"content":"answer"}}]}"""));

        Assert.Equal(StreamPartType.Reasoning, reasoningPart.Type);
        Assert.Equal("think ", reasoningPart.Text);
        Assert.Equal("more", continuation.Text);
        Assert.Equal(StreamPartType.Content, contentPart.Type);

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());
        Assert.Equal("think more", answer.Reasoning);
        Assert.Equal("answer", answer.Content);
    }

    [Fact]
    public void StreamParser_AccumulatesToolCallArguments()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();

        var start = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","function":{"name":"search","arguments":"{\"q\":"}}]}}]}"""));
        var chunk = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"x\"}"}}]}}]}"""));
        var empty = Assert.Single(parser.ProcessLine(
            """data: {"choices":[{"delta":{"tool_calls":[{"index":1,"id":"c2","function":{"name":"noargs"}}]}}]}"""));

        Assert.Equal(StreamPartType.ToolCall, start.Type);
        Assert.Equal("{\"q\":", start.Text);
        Assert.Equal(0, start.ToolIndex);
        Assert.Equal("c1", start.ToolCallId);
        Assert.Equal("search", start.ToolName);
        Assert.Equal("\"x\"}", chunk.Text);
        Assert.Equal("c1", chunk.ToolCallId);
        Assert.Equal("", empty.Text);
        Assert.Equal("c2", empty.ToolCallId);
        Assert.Equal("noargs", empty.ToolName);

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());
        Assert.Null(answer.Content);
        Assert.Equal(2, answer.ToolCalls.Count);
        Assert.Equal(new ChatToolCall("c1", "search", "{\"q\":\"x\"}"), answer.ToolCalls[0]);
        Assert.Equal(new ChatToolCall("c2", "noargs", "{}"), answer.ToolCalls[1]);
    }

    [Fact]
    public void StreamParser_DropsIncompleteToolCallsOnComplete()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();
        parser.ProcessLine(
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"no_id"}}]}}]}""");
        parser.ProcessLine(
            """data: {"choices":[{"delta":{"content":"text"}}]}""");

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());

        Assert.Empty(answer.ToolCalls);
        Assert.Equal("text", answer.Content);
    }

    [Fact]
    public void StreamParser_UpdatesUsageAcrossChunks()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();
        parser.ProcessLine(
            """data: {"choices":[{"delta":{"content":"x"}}],"usage":{"prompt_tokens":10,"prompt_cache_hit_tokens":3}}""");
        parser.ProcessLine(
            """data: {"choices":[{"delta":{}}],"usage":{"completion_tokens":4,"total_tokens":14,"completion_tokens_details":{"reasoning_tokens":2}}}""");

        var answer = Assert.IsType<NeuralAnswer>(parser.Complete());

        Assert.Equal(10, answer.MetaInfo.InputTokens);
        Assert.Equal(4, answer.MetaInfo.OutputTokens);
        Assert.Equal(14, answer.MetaInfo.TotalTokens);
        Assert.Equal(3, answer.MetaInfo.CachedInputTokens);
        Assert.Equal(2, answer.MetaInfo.ReasoningTokens);
    }

    [Fact]
    public void StreamParser_CompleteReturnsNull_WhenNothingCollected()
    {
        var parser = OpenAiResponseParser.CreateStreamParser();

        Assert.Null(parser.Complete());
        parser.ProcessLine("""data: {"choices":[{"delta":{}}],"usage":{"prompt_tokens":1}}""");
        Assert.Null(parser.Complete());
    }
}
