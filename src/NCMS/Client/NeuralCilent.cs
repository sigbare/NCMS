using System.Runtime.CompilerServices;
using System.Text;
using NCMS.Core.Abstractions;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Models.Responce;
using NCMS.Core.Tools;

namespace NCMS.Client;

public sealed class NeuralClient(bool isDebugMode = false) : INeuralClient
{
    public event Action<NeuralAnswer>? DebugEvent;
    public NeuralContext? Context => _context;
    public bool IsDebugMode => isDebugMode;


    private NeuralContext? _context;
    private HttpClient? _client;
    private bool _isDispose = false;
    private const int MaxErrorBodyLength = 2000;

    public void Dispose()
    {
        if (_isDispose)
            return;

        _client?.Dispose();
        _context = null;

        _isDispose = true;
    }

    public INeuralClient CreateNewContext(
        Settings settings,
        HttpClient client,
        string? systemPrompt = null)
    {
        var newContext = new NeuralContext(settings, systemPrompt);
        _context = newContext;

        _client?.Dispose();
        _client = client;

        return this;
    }

    public void ClearContext(
        bool clearSystemPrompt,
        string? newSystemPrompt)
    {
        var settings = (_context?.Settings) ?? throw new Exception("Settings not set firs create new context");

        var systemPrompt = newSystemPrompt;
        if (systemPrompt is null && !clearSystemPrompt)
            systemPrompt = _context!.SystemPrompt?.GetText();

        _context = new NeuralContext(settings, systemPrompt);
    }

    public bool TrySubscribeSummarizationThreshold(Action<ContextMetaInfo> action, out string error)
    {
        if (_context is null)
        {
            error = "Error: context is null, please create context first";
            return false;
        }

        _context?.SummarizationThresholdReached += action;

        error = "";
        return true;
    }

    public async Task<NeuralAnswer> SendAsync(
        List<ChatMessage> messages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(_context);

        var request = _context.CreateRequest(messages, stream: false);

        using var response = await SendRequestAsync(
            request,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken
        );

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var completion = ParseCompletion(request.Provider, body);

        cancellationToken.ThrowIfCancellationRequested();

        AddMessageToContext(_context, completion);

        if (completion.MetaInfo.TotalTokens.HasValue)
            _context.UpdateContextTokenCount(completion.MetaInfo.TotalTokens.Value);

        if (_context.Settings.SummarizationMode == SummarizationMode.Auto)
            await TryAutoSummarizeAsync(_context, cancellationToken);

        if (isDebugMode)
            DebugEvent?.Invoke(completion);

        return completion;
    }

    public async Task<NeuralAnswer> SendAsync(
        ChatMessage message,
        CancellationToken cancellationToken = default)
            => await SendAsync([message], cancellationToken);

    public async IAsyncEnumerable<StreamPart> StreamAsync(
        List<ChatMessage> messages,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_context is null)
            throw new Exception("Error: Please first create new context");

        var request = _context.CreateRequest(messages, stream: true);

        using var response = await SendRequestAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        await using var responseStream =
            await response.Content.ReadAsStreamAsync(cancellationToken);

        using var reader = new StreamReader(responseStream);

        var parser = CreateStreamParser(request.Provider);

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
            foreach (var part in parser.ProcessLine(line))
                yield return part;

        cancellationToken.ThrowIfCancellationRequested();

        if (parser.Complete() is { } answer)
        {
            AddMessageToContext(_context, answer);

            if (answer.MetaInfo.TotalTokens.HasValue)
                _context.UpdateContextTokenCount(answer.MetaInfo.TotalTokens.Value);

            if (_context.Settings.SummarizationMode == SummarizationMode.Auto)
                await TryAutoSummarizeAsync(_context, cancellationToken);

            if (isDebugMode)
                DebugEvent?.Invoke(answer);
        }
    }

    public async IAsyncEnumerable<StreamPart> StreamAsync(
        ChatMessage message,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var item in StreamAsync([message], cancellationToken))
        {
            yield return item;
        }
    }


    #region Private regions
    private async Task<HttpResponseMessage> SendRequestAsync(
        LlmRequest request,
        HttpCompletionOption httpCompletionOption,
        CancellationToken cancellationToken
    )
    {
        var httpRequest = new HttpRequestMessage(HttpMethod.Post, request.Uri)
        {
            Content = CreateJsonContent(request.Body),
        };

        foreach (var (name, value) in request.Headers)
            httpRequest.Headers.TryAddWithoutValidation(name, value);

        var response = await _client!.SendAsync(
            httpRequest,
            httpCompletionOption,
            cancellationToken
        );

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            var reason = response.ReasonPhrase;
            var details = await ReadErrorBodyAsync(response, cancellationToken);

            response.Dispose();

            throw new HttpRequestException(
                $"API: HTTP {status} {reason}{details}",
                null,
                (System.Net.HttpStatusCode)status
            );
        }

        return response;
    }

    private static JsonContent CreateJsonContent(object body) =>
        body switch
        {
            AnthropicMessagesRequest anthropic => JsonContent.Create(
                anthropic,
                JsonContext.Default.AnthropicMessagesRequest
            ),
            LlamaChatRequest llama => JsonContent.Create(
                llama,
                JsonContext.Default.LlamaChatRequest
            ),
            OpenAiChatRequest openAi => JsonContent.Create(
                openAi,
                JsonContext.Default.OpenAiChatRequest
            ),
            _ => throw new NotSupportedException(
                $"Unsupported request body type: {body.GetType().Name}"
            ),
        };

    private static async Task<string> ReadErrorBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (string.IsNullOrWhiteSpace(body))
                return "";

            return ": "
                + (body.Length <= MaxErrorBodyLength ? body : body[..MaxErrorBodyLength] + "...");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ": (response body unavailable)";
        }
    }

    private static void AddMessageToContext(NeuralContext context, NeuralAnswer answer)
    {
        if (string.IsNullOrEmpty(answer.Content) && answer.ToolCalls.Count == 0)
            return;

        // Only Anthropic needs its signed thinking blocks replayed in later requests.
        var keepReasoning = context.Settings.Provider == ApiType.Anthropic;

        context.AddAssistantResponse(
            new ChatMessage
            {
                Role = answer.Role,
                Content = answer.Content is null ? null : MessageFactory.FromText(answer.Content),
                ToolCalls = answer.ToolCalls.Count > 0 ? answer.ToolCalls : null,
                Reasoning = keepReasoning ? answer.Reasoning : null,
                ReasoningSignature = keepReasoning ? answer.ReasoningSignature : null,
            }
        );
    }

    private async Task TryAutoSummarizeAsync(
        NeuralContext context,
        CancellationToken cancellationToken)
    {
        if (!context.MetaInfo.IsNeedSummarized)
            return;

        var messagesToSummarize = context.GetMessagesToSummarize();
        if (messagesToSummarize.Count == 0)
            return;

        var summarySettings = CreateSummarizationSettings(context.Settings);
        var summaryRequest = JsonRequestFactory.Create(
            summarySettings,
            CreateSummarizationMessages(summarySettings, messagesToSummarize),
            stream: false);

        try
        {
            using var response = await SendRequestAsync(
                summaryRequest,
                HttpCompletionOption.ResponseContentRead,
                cancellationToken);

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var summary = ParseCompletion(summaryRequest.Provider, body);

            if (string.IsNullOrWhiteSpace(summary.Content))
                return;

            var preservedMessages = context.GetPreservedMessages();

            context.Summarized(
                new ChatMessage
                {
                    Role = SetRole.SetUser(),
                    Content = MessageFactory.FromText(
                        summarySettings.SummaryMessagePrefix + summary.Content),
                },
                preservedMessages);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Keep the original context so the already received answer is still returned.
        }
    }

    private static Settings CreateSummarizationSettings(Settings source) => new()
    {
        Endpoint = source.Endpoint,
        Provider = source.Provider,
        ApiKey = source.ApiKey,
        ModelName = source.ModelName,
        Temperature = source.Temperature,
        Top_P = source.Top_P,
        MaxTokens = source.MaxTokens,
        MaxContextTokens = source.MaxContextTokens,
        SummarizedEdge = source.SummarizedEdge,
        SummarizationMode = SummarizationMode.None,
        KeepLastMessages = source.KeepLastMessages,
        SummaryMessagePrefix = source.SummaryMessagePrefix,
        SummarizationPrompt = source.SummarizationPrompt,
        Stream = false,
        Thinking = source.Thinking,
        Tools = null,
    };

    private static List<ChatMessage> CreateSummarizationMessages(
        Settings settings,
        IReadOnlyList<ChatMessage> messages) =>
    [
        new ChatMessage
        {
            Role = SetRole.SetSystem(),
            Content = MessageFactory.FromText(settings.SummarizationPrompt),
        },
        new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = MessageFactory.FromText(
                "Conversation history to summarize:\n\n" + BuildTranscript(messages)),
        },
    ];

    private static string BuildTranscript(IReadOnlyList<ChatMessage> messages)
    {
        var builder = new StringBuilder();

        foreach (var message in messages)
        {
            builder.Append(message.Role).AppendLine(":");

            var text = message.GetText();
            if (!string.IsNullOrWhiteSpace(text))
                builder.AppendLine(text);

            if (message.ToolCalls is { Count: > 0 } calls)
            {
                foreach (var call in calls)
                    builder.AppendLine(
                        $"tool_call {call.Name} (id={call.Id}): {call.ArgumentsOrDefault}");
            }

            if (!string.IsNullOrWhiteSpace(message.ToolCallId))
                builder.AppendLine($"tool_call_id: {message.ToolCallId}");

            builder.AppendLine();
        }

        return builder.ToString();
    }

    private static NeuralAnswer ParseCompletion(ApiType provider, string body) =>
        provider switch
        {
            ApiType.Anthropic => AnthropicResponseParser.ParseCompletion(body),
            _ => OpenAiResponseParser.ParseCompletion(body),
        };

    private static ILlmStreamParser CreateStreamParser(ApiType provider) =>
        provider switch
        {
            ApiType.Anthropic => AnthropicResponseParser.CreateStreamParser(),
            _ => OpenAiResponseParser.CreateStreamParser(),
        };
    #endregion
}
