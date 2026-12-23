
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;

namespace NCMS.Core.Tools;

public sealed class JsonRequestFactory
{
    public static LlmRequest Create(
        Settings settings,
        IReadOnlyList<ChatMessage> messages,
        bool? stream = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(messages);

        var uri = CreateRequestUri(settings);

        return settings.Provider switch
        {
            ApiType.Anthropic => new LlmRequest(
                settings.Provider,
                uri,
                CreateAnthropicHeaders(settings.ApiKey),
                AnthropicMessagesRequest.Create(settings, messages, stream)),

            ApiType.LlamaCpp => new LlmRequest(
                settings.Provider,
                uri,
                CreateBearerHeaders(settings.ApiKey),
                LlamaChatRequest.Create(settings, messages, stream)),

            ApiType.OpenAi => new LlmRequest(
                settings.Provider,
                uri,
                CreateBearerHeaders(settings.ApiKey),
                OpenAiChatRequest.Create(settings, messages, stream)),

            _ => throw new NotSupportedException(
                $"Provider {settings.Provider} is not supported.")
        };
    }

    private static Uri CreateRequestUri(Settings settings)
    {
        if (!Uri.TryCreate(settings.Endpoint?.Trim(), UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException(
                    $"Invalid endpoint '{settings.Endpoint}'. " +
                    "Expected an absolute HTTP URL, for example https://api.example.com/chat/completions.");

        return endpoint;
    }

    private static Dictionary<string, string> CreateBearerHeaders(string apiKey)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(apiKey))
            headers["Authorization"] = $"Bearer {apiKey}";

        return headers;
    }

    private static Dictionary<string, string> CreateAnthropicHeaders(string apiKey)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["anthropic-version"] = AnthropicMessagesRequest.ApiVersion
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
            headers["x-api-key"] = apiKey;

        return headers;
    }
}