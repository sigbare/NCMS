using System.Net;
using System.Text.Json;
using NCMS.Client;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Responce;
using NCMS.Core.Tools;
using NCMS.Tests.Core;

namespace NCMS.Tests.Client;

public class NeuralClientStreamTests
{
    private const string OpenAiStream = """
    data: {"id":"r1","model":"test-model","choices":[{"delta":{"content":"Hel"}}]}

    data: {"id":"r1","model":"test-model","choices":[{"delta":{"content":"lo"},"finish_reason":"stop"}],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}

    data: [DONE]
    """;

    private const string AnthropicStream = """
    event: message_start
    data: {"type":"message_start","message":{"id":"msg_1","model":"claude-test","usage":{"input_tokens":3}}}

    event: content_block_delta
    data: {"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"why"}}

    event: content_block_delta
    data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Hi"}}

    event: content_block_delta
    data: {"type":"content_block_delta","index":1,"delta":{"type":"signature_delta","signature":"sig"}}

    event: message_delta
    data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":2}}
    """;

    private static Settings CreateSettings(ApiType provider = ApiType.OpenAi)
    {
        var settings = TestSettings.Create();
        settings.Provider = provider;
        settings.MaxContextTokens = 1000;
        return settings;
    }

    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static NeuralClient CreateClient(
        FakeHttpMessageHandler handler,
        Settings? settings = null,
        bool isDebugMode = false)
    {
        var client = new NeuralClient(isDebugMode);
        client.CreateNewContext(settings ?? CreateSettings(), new HttpClient(handler));
        return client;
    }

    [Fact]
    public async Task StreamAsync_NoContext_Throws()
    {
        using var client = new NeuralClient();

        var exception = await Assert.ThrowsAsync<Exception>(
            () => CollectAsync(client.StreamAsync(User("hi"))));

        Assert.Equal("Error: Please first create new context", exception.Message);
    }

    [Fact]
    public async Task StreamAsync_OpenAi_StreamsPartsAndStoresAnswer()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Sse(OpenAiStream)));
        using var client = CreateClient(handler, isDebugMode: true);
        var events = new List<NeuralAnswer?>();
        client.DebugEvent += events.Add;

        var parts = await CollectAsync(client.StreamAsync(User("hi")));

        Assert.Equal(2, parts.Count);
        Assert.Equal(StreamPartType.Content, parts[0].Type);
        Assert.Equal("Hel", parts[0].Text);
        Assert.Equal("lo", parts[1].Text);

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        Assert.True(document.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(
            document.RootElement.GetProperty("stream_options")
                .GetProperty("include_usage").GetBoolean());

        var stored = client.Context!.GetMessages();
        Assert.Equal(2, stored.Count);
        Assert.Equal("assistant", stored[1].Role);
        Assert.Equal("Hello", stored[1].GetText());
        Assert.Equal(5, client.Context.MetaInfo.ContextTokenCount);
        Assert.Equal("Hello", Assert.Single(events)!.Content);
    }

    [Fact]
    public async Task StreamAsync_ListOverload_SendsAllMessages()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Sse(OpenAiStream)));
        using var client = CreateClient(handler);

        await CollectAsync(client.StreamAsync([User("one"), User("two")]));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        Assert.Equal(2, document.RootElement.GetProperty("messages").GetArrayLength());
        Assert.Equal(3, client.Context!.GetMessages().Count);
    }

    [Fact]
    public async Task StreamAsync_Anthropic_StoresReasoningSignatureAndUsage()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Sse(AnthropicStream)));
        using var client = CreateClient(handler, CreateSettings(ApiType.Anthropic));

        var parts = await CollectAsync(client.StreamAsync(User("hi")));

        Assert.Equal(2, parts.Count);
        Assert.Equal(StreamPartType.Reasoning, parts[0].Type);
        Assert.Equal("why", parts[0].Text);
        Assert.Equal(StreamPartType.Content, parts[1].Type);
        Assert.Equal("Hi", parts[1].Text);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            "2023-06-01",
            Assert.Single(request.Headers.GetValues("anthropic-version")));
        Assert.Equal("test-api-key", Assert.Single(request.Headers.GetValues("x-api-key")));
        using (var document = JsonDocument.Parse(handler.LastRequestBody))
            Assert.True(document.RootElement.GetProperty("stream").GetBoolean());

        var stored = client.Context!.GetMessages()[1];
        Assert.Equal("Hi", stored.GetText());
        Assert.Equal("why", stored.Reasoning);
        Assert.Equal("sig", stored.ReasoningSignature);
        Assert.Equal(5, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task StreamAsync_StreamWithToolCalls_StoresToolCallsInContext()
    {
        const string stream = """
        data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","function":{"name":"search","arguments":"{\"q\":\"x\"}"}}]}}]}

        data: [DONE]
        """;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Sse(stream)));
        using var client = CreateClient(handler);

        var parts = await CollectAsync(client.StreamAsync(User("hi")));

        var part = Assert.Single(parts);
        Assert.Equal(StreamPartType.ToolCall, part.Type);
        Assert.Equal("c1", part.ToolCallId);
        var stored = client.Context!.GetMessages()[1];
        Assert.Equal("assistant", stored.Role);
        Assert.Null(stored.GetText());
        Assert.Equal(
            new ChatToolCall("c1", "search", "{\"q\":\"x\"}"),
            Assert.Single(stored.ToolCalls!));
    }

    [Fact]
    public async Task StreamAsync_EmptyStream_DoesNotAddAnswer()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Sse("data: [DONE]")));
        using var client = CreateClient(handler);

        var parts = await CollectAsync(client.StreamAsync(User("hi")));

        Assert.Empty(parts);
        Assert.Single(client.Context!.GetMessages());
        Assert.Equal(0, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task StreamAsync_HttpError_ThrowsWithStatusAndBody()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Error(
                HttpStatusCode.BadRequest, "Bad Request", "bad stream")));
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => CollectAsync(client.StreamAsync(User("hi"))));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("API: HTTP 400 Bad Request: bad stream", exception.Message);
    }

    [Fact]
    public async Task StreamAsync_Canceled_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new FakeHttpMessageHandler((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(FakeResponses.Sse(OpenAiStream));
        });
        using var client = CreateClient(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CollectAsync(client.StreamAsync(User("hi"), cts.Token)));
    }

    private static async Task<List<StreamPart>> CollectAsync(
        IAsyncEnumerable<StreamPart> stream)
    {
        var parts = new List<StreamPart>();
        await foreach (var part in stream)
            parts.Add(part);
        return parts;
    }
}
