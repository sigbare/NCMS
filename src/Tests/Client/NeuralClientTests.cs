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

public class NeuralClientTests
{
    private const string OpenAiResponse = """
    {
      "id": "resp-1",
      "model": "test-model",
      "choices": [
        { "finish_reason": "stop", "message": { "role": "assistant", "content": "Hello!" } }
      ],
      "usage": { "prompt_tokens": 10, "completion_tokens": 5, "total_tokens": 15 }
    }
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
        bool isDebugMode = false,
        string? systemPrompt = null)
    {
        var client = new NeuralClient(isDebugMode);
        client.CreateNewContext(settings ?? CreateSettings(), new HttpClient(handler), systemPrompt);
        return client;
    }

    [Fact]
    public void Constructor_Defaults()
    {
        using var client = new NeuralClient();

        Assert.False(client.IsDebugMode);
        Assert.Null(client.Context);
    }

    [Fact]
    public void CreateNewContext_ReturnsSameClientAndCreatesContext()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = new NeuralClient();
        var http = new HttpClient(handler);

        var result = client.CreateNewContext(CreateSettings(), http, "system");

        Assert.Same(client, result);
        Assert.NotNull(client.Context);
    }

    [Fact]
    public void CreateNewContext_DisposesPreviousHttpClient()
    {
        var firstHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        var secondHandler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = new NeuralClient();

        client.CreateNewContext(CreateSettings(), new HttpClient(firstHandler));
        client.CreateNewContext(CreateSettings(), new HttpClient(secondHandler));

        Assert.Equal(1, firstHandler.DisposeCount);
        Assert.Equal(0, secondHandler.DisposeCount);
    }

    [Fact]
    public async Task SendAsync_NoContext_Throws()
    {
        using var client = new NeuralClient();

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.SendAsync(User("hi")));
    }

    [Fact]
    public async Task SendAsync_SendsOpenAiRequestWithHeadersAndSystemPrompt()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, systemPrompt: "system prompt");

        var answer = await client.SendAsync(User("hello"));

        Assert.Equal("assistant", answer.Role);
        Assert.Equal("Hello!", answer.Content);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(new Uri("https://api.example.com/chat/completions"), request.RequestUri);
        Assert.Equal(
            "Bearer test-api-key",
            Assert.Single(request.Headers.GetValues("Authorization")));
        Assert.Equal("application/json", request.Content!.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var root = document.RootElement;
        Assert.Equal("test-model", root.GetProperty("model").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("system prompt", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("hello", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task SendAsync_ForcesNonStreamingBody_WhenSettingsStreamIsEnabled()
    {
        var settings = CreateSettings();
        settings.Stream = true;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, settings);

        await client.SendAsync(User("hello"));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        Assert.False(document.RootElement.GetProperty("stream").GetBoolean());
        Assert.False(document.RootElement.TryGetProperty("stream_options", out _));
    }

    [Fact]
    public async Task SendAsync_StoresAnswerInContextUpdatesTokens_AndSendsHistory()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler);

        await client.SendAsync(User("first"));
        await client.SendAsync(User("second"));

        var context = client.Context!;
        Assert.Equal(15, context.MetaInfo.ContextTokenCount);
        Assert.Equal(1.5d, context.MetaInfo.ContextUsagePercent);
        var stored = context.GetMessages();
        Assert.Equal(4, stored.Count);
        Assert.Equal("first", stored[0].GetText());
        Assert.Equal("assistant", stored[1].Role);
        Assert.Equal("Hello!", stored[1].GetText());
        Assert.Equal("second", stored[2].GetText());
        Assert.Equal("Hello!", stored[3].GetText());

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
        Assert.Equal("Hello!", messages[1].GetProperty("content").GetString());
        Assert.Equal("user", messages[2].GetProperty("role").GetString());
    }

    [Fact]
    public async Task SendAsync_ListOverload_SendsAllMessages()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler);

        await client.SendAsync([User("one"), User("two")]);

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        Assert.Equal(2, document.RootElement.GetProperty("messages").GetArrayLength());
        Assert.Equal(3, client.Context!.GetMessages().Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendAsync_RaisesDebugEventOnlyInDebugMode(bool isDebugMode)
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, isDebugMode: isDebugMode);
        var events = new List<NeuralAnswer?>();
        client.DebugEvent += events.Add;

        var answer = await client.SendAsync(User("hi"));

        if (isDebugMode)
            Assert.Same(answer, Assert.Single(events));
        else
            Assert.Empty(events);
    }

    [Fact]
    public async Task SendAsync_Anthropic_StoresReasoningSignatureAndToolCalls()
    {
        const string response = """
        {
          "id": "msg_1",
          "model": "claude-test",
          "role": "assistant",
          "stop_reason": "end_turn",
          "content": [
            { "type": "thinking", "thinking": "why", "signature": "sig" },
            { "type": "text", "text": "Hi" },
            { "type": "tool_use", "id": "c1", "name": "search", "input": { "q": "x" } }
          ],
          "usage": { "input_tokens": 10, "output_tokens": 5 }
        }
        """;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(response)));
        using var client = CreateClient(handler, CreateSettings(ApiType.Anthropic));

        var answer = await client.SendAsync(User("hi"));

        Assert.Equal("Hi", answer.Content);
        Assert.Equal("why", answer.Reasoning);
        Assert.Equal("sig", answer.ReasoningSignature);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            "2023-06-01",
            Assert.Single(request.Headers.GetValues("anthropic-version")));
        Assert.Equal("test-api-key", Assert.Single(request.Headers.GetValues("x-api-key")));
        Assert.False(request.Headers.Contains("Authorization"));

        var stored = client.Context!.GetMessages()[1];
        Assert.Equal("Hi", stored.GetText());
        Assert.Equal("why", stored.Reasoning);
        Assert.Equal("sig", stored.ReasoningSignature);
        Assert.Equal("c1", Assert.Single(stored.ToolCalls!).Id);
        Assert.Equal(15, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task SendAsync_OpenAi_DoesNotStoreReasoningInContext()
    {
        const string response = """
        {
          "choices": [{
            "message": { "role": "assistant", "content": "Hello!", "reasoning": "hidden" }
          }],
          "usage": { "total_tokens": 15 }
        }
        """;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(response)));
        using var client = CreateClient(handler);

        var answer = await client.SendAsync(User("hi"));

        Assert.Equal("hidden", answer.Reasoning);
        var stored = client.Context!.GetMessages()[1];
        Assert.Equal("Hello!", stored.GetText());
        Assert.Null(stored.Reasoning);
        Assert.Null(stored.ReasoningSignature);
    }

    [Fact]
    public async Task SendAsync_LlamaCpp_SendsChatTemplateKwargs()
    {
        var settings = CreateSettings(ApiType.LlamaCpp);
        settings.Thinking.Enabled = true;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, settings);

        await client.SendAsync(User("hi"));

        Assert.Equal(
            "Bearer test-api-key",
            Assert.Single(handler.Requests[0].Headers.GetValues("Authorization")));
        using var document = JsonDocument.Parse(handler.LastRequestBody);
        Assert.True(
            document.RootElement.GetProperty("chat_template_kwargs")
                .GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public async Task SendAsync_EmptyAnswer_IsNotAddedToHistory()
    {
        const string response = """
        {
          "choices": [{ "message": { "role": "assistant", "content": "" } }],
          "usage": { "total_tokens": 7 }
        }
        """;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(response)));
        using var client = CreateClient(handler);

        var answer = await client.SendAsync(User("hi"));

        Assert.Equal("", answer.Content);
        Assert.Single(client.Context!.GetMessages());
        Assert.Equal(7, client.Context.MetaInfo.ContextTokenCount);
    }

    [Fact]
    public async Task SendAsync_HttpError_ThrowsWithStatusAndBody()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Error(
                HttpStatusCode.BadRequest, "Bad Request", "boom")));
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendAsync(User("hi")));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("API: HTTP 400 Bad Request: boom", exception.Message);
    }

    [Fact]
    public async Task SendAsync_LongErrorBody_IsTruncated()
    {
        var body = new string('x', 2500);
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Error(
                HttpStatusCode.InternalServerError, "Internal Server Error", body)));
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendAsync(User("hi")));

        Assert.Equal(
            "API: HTTP 500 Internal Server Error: " + new string('x', 2000) + "...",
            exception.Message);
    }

    [Fact]
    public async Task SendAsync_EmptyErrorBody_HasNoBodySuffix()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Error(
                HttpStatusCode.ServiceUnavailable, "Service Unavailable", "")));
        using var client = CreateClient(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.SendAsync(User("hi")));

        Assert.Equal("API: HTTP 503 Service Unavailable", exception.Message);
    }

    [Fact]
    public async Task SendAsync_Canceled_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new FakeHttpMessageHandler((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(FakeResponses.Json(OpenAiResponse));
        });
        using var client = CreateClient(handler);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.SendAsync(User("hi"), cts.Token));
    }

    [Fact]
    public async Task SendAsync_ClearContext_ResetsHistoryAndAppliesSystemPrompt()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler);
        await client.SendAsync(User("first"));
        Assert.Equal(2, client.Context!.GetMessages().Count);

        client.ClearContext(true, "fresh system");
        Assert.Empty(client.Context!.GetMessages());

        await client.SendAsync(User("again"));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("fresh system", messages[0].GetProperty("content").GetString());
        Assert.Equal("again", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task SendAsync_ClearContextWithoutSystemPrompt_OmitsSystemMessage()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, systemPrompt: "old");
        await client.SendAsync(User("first"));

        client.ClearContext(true, null);
        await client.SendAsync(User("again"));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("again", messages[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task SendAsync_ClearContextWithNewPrompt_ReplacesSystemPrompt()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, systemPrompt: "old");
        await client.SendAsync(User("first"));

        client.ClearContext(false, "replacement");
        await client.SendAsync(User("again"));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal("replacement", messages[0].GetProperty("content").GetString());
        Assert.Equal(2, messages.GetArrayLength());
    }

    [Fact]
    public async Task SendAsync_ClearContextWithoutNewPrompt_KeepsOldSystemPrompt()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        using var client = CreateClient(handler, systemPrompt: "old");
        await client.SendAsync(User("first"));

        client.ClearContext(false, null);
        Assert.Empty(client.Context!.GetMessages());

        await client.SendAsync(User("again"));

        using var document = JsonDocument.Parse(handler.LastRequestBody);
        var messages = document.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("old", messages[0].GetProperty("content").GetString());
        Assert.Equal("again", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public void ClearContext_NoContext_Throws()
    {
        using var client = new NeuralClient();

        var exception = Assert.Throws<Exception>(() => client.ClearContext(true, null));

        Assert.Equal("Settings not set firs create new context", exception.Message);
    }

    [Fact]
    public void TrySubscribeSummarizationThreshold_NoContext_ReturnsFalse()
    {
        using var client = new NeuralClient();

        var result = client.TrySubscribeSummarizationThreshold(_ => { }, out var error);

        Assert.False(result);
        Assert.Equal("Error: context is null, please create context first", error);
    }

    [Fact]
    public async Task TrySubscribeSummarizationThreshold_RaisesEventWhenThresholdReached()
    {
        var settings = CreateSettings();
        settings.MaxContextTokens = 100;
        settings.SummarizedEdge = 0.5f;
        settings.SummarizationMode = SummarizationMode.EventOnly;
        const string response = """
        {
          "choices": [{ "message": { "role": "assistant", "content": "Hello!" } }],
          "usage": { "total_tokens": 60 }
        }
        """;
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(response)));
        using var client = CreateClient(handler, settings);
        var events = new List<ContextMetaInfo>();

        Assert.True(client.TrySubscribeSummarizationThreshold(events.Add, out var error));
        Assert.Equal("", error);

        await client.SendAsync(User("hi"));

        var raised = Assert.Single(events);
        Assert.Equal(60, raised.ContextTokenCount);
        Assert.True(raised.IsNeedSummarized);
    }

    [Fact]
    public void Dispose_DisposesHttpClient_AndClearsContextIdempotently()
    {
        var handler = new FakeHttpMessageHandler((_, _) =>
            Task.FromResult(FakeResponses.Json(OpenAiResponse)));
        var client = new NeuralClient();
        client.CreateNewContext(CreateSettings(), new HttpClient(handler));

        client.Dispose();

        Assert.Null(client.Context);
        Assert.Equal(1, handler.DisposeCount);

        client.Dispose();

        Assert.Equal(1, handler.DisposeCount);
    }

    [Fact]
    public void Dispose_WithoutContext_DoesNotThrow()
    {
        var client = new NeuralClient();

        client.Dispose();
        client.Dispose();
    }
}
