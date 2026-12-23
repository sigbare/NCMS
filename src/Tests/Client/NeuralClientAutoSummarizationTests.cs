using System.Net;
using System.Text.Json;
using NCMS.Client;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Tools;
using NCMS.Tests.Core;

namespace NCMS.Tests.Client;

public class NeuralClientAutoSummarizationTests
{
    private const string MainResponse = """
    {
      "id": "resp-1",
      "model": "test-model",
      "choices": [
        { "finish_reason": "stop", "message": { "role": "assistant", "content": "answer" } }
      ],
      "usage": { "prompt_tokens": 50, "completion_tokens": 30, "total_tokens": 80 }
    }
    """;

    private const string SummaryResponse = """
    {
      "id": "summary-1",
      "choices": [
        { "message": { "role": "assistant", "content": "SUMMARY" } }
      ],
      "usage": { "total_tokens": 7 }
    }
    """;

    private static Settings CreateAutoSettings(int keepLastMessages = 1)
    {
        var settings = TestSettings.Create();
        settings.MaxContextTokens = 100;
        settings.SummarizedEdge = 0.5f;
        settings.SummarizationMode = SummarizationMode.Auto;
        settings.KeepLastMessages = keepLastMessages;
        return settings;
    }

    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static (NeuralClient Client, FakeHttpMessageHandler Handler) CreateClient(
        Settings settings,
        Func<int, HttpResponseMessage> responseByCall)
    {
        var call = 0;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(responseByCall(++call)));
        var client = new NeuralClient();
        client.CreateNewContext(settings, new HttpClient(handler));
        return (client, handler);
    }

    [Fact]
    public async Task SendAsync_AutoSummarizesWhenThresholdReached()
    {
        var settings = CreateAutoSettings();
        var (client, handler) = CreateClient(
            settings,
            call => FakeResponses.Json(call == 1 ? MainResponse : SummaryResponse));
        using var clientScope = client;

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Equal(2, handler.Requests.Count);

        using var document = JsonDocument.Parse(handler.RequestBodies[1]);
        var root = document.RootElement;
        Assert.Equal("test-model", root.GetProperty("model").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(
            settings.SummarizationPrompt,
            messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        var transcript = messages[1].GetProperty("content").GetString();
        Assert.Contains("Conversation history to summarize:", transcript);
        Assert.Contains("first question", transcript);
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.TryGetProperty("stream_options", out _));
        Assert.False(root.TryGetProperty("tools", out _));

        var context = client.Context!;
        var stored = context.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal("user", stored[0].Role);
        Assert.Equal(settings.SummaryMessagePrefix + "SUMMARY", stored[0].GetText());
        Assert.Equal("assistant", stored[1].Role);
        Assert.Equal("answer", stored[1].GetText());
        Assert.Equal(0, context.MetaInfo.ContextTokenCount);
        Assert.False(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public async Task SendAsync_EmptySummary_KeepsOriginalContext()
    {
        const string emptySummary = """
        {
          "choices": [{ "message": { "role": "assistant", "content": "" } }]
        }
        """;
        var settings = CreateAutoSettings();
        var (client, handler) = CreateClient(
            settings,
            call => FakeResponses.Json(call == 1 ? MainResponse : emptySummary));
        using var clientScope = client;

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Equal(2, handler.Requests.Count);
        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal("first question", stored[0].GetText());
        Assert.Equal("answer", stored[1].GetText());
        Assert.Equal(80, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task SendAsync_FailedSummary_IsSwallowedAndAnswerReturned()
    {
        var settings = CreateAutoSettings();
        var (client, handler) = CreateClient(
            settings,
            call => call == 1
                ? FakeResponses.Json(MainResponse)
                : FakeResponses.Error(
                    HttpStatusCode.InternalServerError, "Internal Server Error", "boom"));
        using var clientScope = client;

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Equal(2, handler.Requests.Count);
        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal("first question", stored[0].GetText());
        Assert.Equal("answer", stored[1].GetText());
        Assert.Equal(80, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task SendAsync_NothingToSummarize_DoesNotSendSummaryRequest()
    {
        var settings = CreateAutoSettings(keepLastMessages: 10);
        var (client, handler) = CreateClient(
            settings,
            call => FakeResponses.Json(call == 1 ? MainResponse : SummaryResponse));
        using var clientScope = client;

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Single(handler.Requests);
        Assert.Equal(2, client.Context!.GetMessages().Count);
        Assert.True(client.Context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public async Task SendAsync_SummaryCanceled_PropagatesOperationCanceled()
    {
        var settings = CreateAutoSettings();
        var (client, handler) = CreateClient(
            settings,
            call => call == 1
                ? FakeResponses.Json(MainResponse)
                : throw new OperationCanceledException());
        using var clientScope = client;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.SendAsync(User("first question")));

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SendAsync_EventOnlyMode_DoesNotSummarizeAutomatically()
    {
        var settings = CreateAutoSettings();
        settings.SummarizationMode = SummarizationMode.EventOnly;
        var (client, handler) = CreateClient(
            settings,
            call => FakeResponses.Json(call == 1 ? MainResponse : SummaryResponse));
        using var clientScope = client;
        var events = new List<ContextMetaInfo>();
        Assert.True(client.TrySubscribeSummarizationThreshold(events.Add, out _));

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Single(handler.Requests);
        Assert.Equal(2, client.Context!.GetMessages().Count);
        Assert.Equal(80, Assert.Single(events).ContextTokenCount);
    }

    [Fact]
    public async Task SendAsync_Anthropic_AutoSummarizesUsingCachedInputTokens()
    {
        var settings = TestSettings.Create();
        settings.Provider = ApiType.Anthropic;
        settings.MaxContextTokens = 100;
        settings.SummarizedEdge = 0.5f;
        settings.SummarizationMode = SummarizationMode.Auto;
        settings.KeepLastMessages = 1;
        const string mainResponse = """
        {
          "id": "msg_1",
          "model": "claude-test",
          "role": "assistant",
          "stop_reason": "end_turn",
          "content": [{ "type": "text", "text": "answer" }],
          "usage": { "input_tokens": 10, "output_tokens": 5, "cache_read_input_tokens": 60 }
        }
        """;
        const string summaryResponse = """
        {
          "id": "msg_2",
          "model": "claude-test",
          "role": "assistant",
          "stop_reason": "end_turn",
          "content": [{ "type": "text", "text": "SUMMARY" }]
        }
        """;
        var (client, handler) = CreateClient(
            settings,
            call => FakeResponses.Json(call == 1 ? mainResponse : summaryResponse));
        using var clientScope = client;

        var answer = await client.SendAsync(User("first question"));

        Assert.Equal("answer", answer.Content);
        Assert.Equal(2, handler.Requests.Count);
        using var document = JsonDocument.Parse(handler.RequestBodies[1]);
        var root = document.RootElement;
        Assert.Equal(settings.SummarizationPrompt, root.GetProperty("system").GetString());
        var summaryMessages = root.GetProperty("messages");
        Assert.Equal(1, summaryMessages.GetArrayLength());
        Assert.Equal("user", summaryMessages[0].GetProperty("role").GetString());
        Assert.Contains(
            "first question",
            summaryMessages[0].GetProperty("content")[0].GetProperty("text").GetString());

        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal(settings.SummaryMessagePrefix + "SUMMARY", stored[0].GetText());
        Assert.Equal("answer", stored[1].GetText());
        Assert.Equal(0, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task StreamAsync_AutoSummarizesWhenUsageReportsThreshold()
    {
        var settings = CreateAutoSettings();
        const string stream = """
        data: {"id":"r1","model":"test-model","choices":[{"delta":{"content":"answer"}}]}

        data: {"id":"r1","model":"test-model","choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":50,"completion_tokens":30,"total_tokens":80}}

        data: [DONE]
        """;
        var call = 0;
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(
            ++call == 1
                ? FakeResponses.Sse(stream)
                : FakeResponses.Json(SummaryResponse)));
        var client = new NeuralClient();
        client.CreateNewContext(settings, new HttpClient(handler));
        using var clientScope = client;
        var parts = new List<StreamPart>();
        await foreach (var part in client.StreamAsync(User("first question")))
            parts.Add(part);

        Assert.Equal("answer", Assert.Single(parts).Text);
        Assert.Equal(2, handler.Requests.Count);
        using (var streamDocument = JsonDocument.Parse(handler.RequestBodies[0]))
        {
            Assert.True(streamDocument.RootElement.GetProperty("stream").GetBoolean());
            Assert.True(
                streamDocument.RootElement.GetProperty("stream_options")
                    .GetProperty("include_usage").GetBoolean());
        }
        using var document = JsonDocument.Parse(handler.RequestBodies[1]);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(settings.SummarizationPrompt, messages[0].GetProperty("content").GetString());
        Assert.Contains("first question", messages[1].GetProperty("content").GetString());

        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal(settings.SummaryMessagePrefix + "SUMMARY", stored[0].GetText());
        Assert.Equal("answer", stored[1].GetText());
        Assert.Equal(0, client.Context.MetaInfo.ContextTokenCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task SendAsync_AutoSummarization_PreservesAssistantToolCall(int keepLastMessages)
    {
        var settings = CreateAutoSettings(keepLastMessages);
        const string toolCallResponse = """
        {
          "id": "resp-1",
          "model": "test-model",
          "choices": [{
            "finish_reason": "tool_calls",
            "message": {
              "role": "assistant",
              "tool_calls": [
                { "id": "c1", "function": { "name": "search", "arguments": "{\"q\":\"x\"}" } }
              ]
            }
          }],
          "usage": { "prompt_tokens": 50, "completion_tokens": 30, "total_tokens": 80 }
        }
        """;
        const string finalResponse = """
        {
          "choices": [{ "finish_reason": "stop", "message": { "role": "assistant", "content": "done" } }],
          "usage": { "total_tokens": 20 }
        }
        """;
        var call = 0;
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(FakeResponses.Json(
            call++ switch
            {
                0 => toolCallResponse,
                1 => SummaryResponse,
                _ => finalResponse,
            })));
        var client = new NeuralClient();
        client.CreateNewContext(settings, new HttpClient(handler));
        using var clientScope = client;

        var answer = await client.SendAsync(User("find something"));

        Assert.Equal("c1", Assert.Single(answer.ToolCalls).Id);
        Assert.Equal(2, handler.Requests.Count);
        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal(settings.SummaryMessagePrefix + "SUMMARY", stored[0].GetText());
        Assert.Equal("c1", Assert.Single(stored[1].ToolCalls!).Id);

        var tool = new ChatMessage
        {
            Role = SetRole.SetTool(),
            ToolCallId = "c1",
            Content = MessageFactory.FromText("result"),
        };
        var final = await client.SendAsync(tool);

        Assert.Equal("done", final.Content);
        Assert.Equal(3, handler.Requests.Count);
        using var document = JsonDocument.Parse(handler.RequestBodies[2]);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
        Assert.Equal(
            "c1",
            messages[1].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("tool", messages[2].GetProperty("role").GetString());
        Assert.Equal("c1", messages[2].GetProperty("tool_call_id").GetString());
    }
}

