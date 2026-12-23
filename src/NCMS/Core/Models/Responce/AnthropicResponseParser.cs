using System.Text;
using System.Text.Json;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Common;
using NCMS.Core.Models.Enums;

namespace NCMS.Core.Models.Responce;

public static class AnthropicResponseParser
{
    public static NeuralAnswer ParseCompletion(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.TryGetProperty("type", out var type) &&
            type.ValueKind == JsonValueKind.String &&
            type.GetString() == "error")
        {
            throw new InvalidDataException(
                $"Anthropic API error: {ReadErrorMessage(root)}");
        }

        if (!root.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Response does not contain content blocks.");
        }

        var role = GetString(root, "role") ?? "assistant";
        var text = new StringBuilder();
        var reasoning = new StringBuilder();
        string? reasoningSignature = null;
        var toolCalls = new List<ChatToolCall>();

        foreach (var block in content.EnumerateArray())
        {
            switch (GetString(block, "type"))
            {
                case "text":
                    text.Append(GetString(block, "text"));
                    break;

                case "thinking":
                    reasoning.Append(GetString(block, "thinking"));
                    reasoningSignature = GetString(block, "signature") ?? reasoningSignature;
                    break;

                case "tool_use":
                    var id = GetString(block, "id");
                    var name = GetString(block, "name");

                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                        continue;

                    var arguments = block.TryGetProperty("input", out var input) &&
                                    input.ValueKind == JsonValueKind.Object
                        ? input.GetRawText()
                        : "{}";

                    toolCalls.Add(new ChatToolCall(id, name, arguments));
                    break;
            }
        }

        return new NeuralAnswer(
            role,
            text.Length > 0 ? text.ToString() : null,
            reasoning.Length > 0 ? reasoning.ToString() : null,
            toolCalls,
            CreateMetaInfo(root),
            reasoningSignature);
    }

    public static ILlmStreamParser CreateStreamParser() => new AnthropicStreamParser();

    private static NeuralMetaInfo CreateMetaInfo(JsonElement root)
    {
        var cacheRead = ReadTokenCount(root, "cache_read_input_tokens");
        var cacheCreation = ReadTokenCount(root, "cache_creation_input_tokens");

        int? cachedTokens = cacheRead is null && cacheCreation is null
            ? null
            : (cacheRead ?? 0) + (cacheCreation ?? 0);

        return CreateMetaInfo(
            GetString(root, "id"),
            GetString(root, "model"),
            GetString(root, "stop_reason"),
            ReadTokenCount(root, "input_tokens"),
            ReadTokenCount(root, "output_tokens"),
            cachedTokens,
            ReadNestedTokenCount(root, "output_tokens_details", "thinking_tokens"));
    }

    private static NeuralMetaInfo CreateMetaInfo(
        string? responseId,
        string? model,
        string? finishReason,
        int? inputTokens,
        int? outputTokens,
        int? cachedInputTokens,
        int? reasoningTokens)
    {
        // Anthropic reports cached input tokens separately from input_tokens, while
        // OpenAI-compatible providers include cached tokens in prompt_tokens.
        int? totalTokens =
            inputTokens is null && outputTokens is null && cachedInputTokens is null
                ? null
                : (inputTokens ?? 0) + (outputTokens ?? 0) + (cachedInputTokens ?? 0);

        return new NeuralMetaInfo
        {
            Provider = ApiType.Anthropic,
            Model = model,
            ResponseId = responseId,
            FinishReason = finishReason,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            TotalTokens = totalTokens,
            CachedInputTokens = cachedInputTokens,
            ReasoningTokens = reasoningTokens,
        };
    }

    private static int? ReadTokenCount(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty(propertyName, out var tokens) ||
            !tokens.TryGetInt32(out var count))
            return null;

        return count;
    }

    private static int? ReadNestedTokenCount(
        JsonElement element,
        string detailsName,
        string propertyName)
    {
        if (!element.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty(detailsName, out var details) ||
            details.ValueKind != JsonValueKind.Object ||
            !details.TryGetProperty(propertyName, out var tokens) ||
            !tokens.TryGetInt32(out var count))
            return null;

        return count;
    }

    private static string ReadErrorMessage(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) &&
            error.ValueKind == JsonValueKind.Object &&
            GetString(error, "message") is { } message)
            return message;

        return root.GetRawText();
    }

    private static string? GetString(JsonElement element, string propertyName)
        => element.ValueKind == JsonValueKind.Object &&
           element.TryGetProperty(propertyName, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class AnthropicStreamParser : ILlmStreamParser
    {
        private readonly StringBuilder _content = new();
        private readonly StringBuilder _reasoning = new();
        private readonly StringBuilder _reasoningSignature = new();
        private readonly Dictionary<int, MutableToolCall> _toolCalls = [];
        private string? _event;
        private string? _responseId;
        private string? _model;
        private string? _finishReason;
        private int? _inputTokens;
        private int? _outputTokens;
        private int? _cachedInputTokens;
        private int? _reasoningTokens;

        public IReadOnlyList<StreamPart> ProcessLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return [];

            var separator = line.IndexOf(':');
            if (separator <= 0)
                return [];

            var field = line[..separator];
            var value = line[(separator + 1)..].TrimStart();

            if (field == "event")
            {
                _event = value;
                return [];
            }

            if (field != "data")
                return [];

            using var document = JsonDocument.Parse(value);
            return ProcessData(document.RootElement);
        }

        private IReadOnlyList<StreamPart> ProcessData(JsonElement root)
        {
            var eventName = _event ?? GetString(root, "type");

            switch (eventName)
            {
                case "message_start":
                    if (root.TryGetProperty("message", out var message))
                    {
                        _responseId = GetString(message, "id") ?? _responseId;
                        _model = GetString(message, "model") ?? _model;
                        _finishReason = GetString(message, "stop_reason") ?? _finishReason;
                        ReadUsage(message);
                    }
                    return [];

                case "content_block_start":
                    return ProcessBlockStart(root);

                case "content_block_delta":
                    return ProcessBlockDelta(root);

                case "message_delta":
                    if (root.TryGetProperty("delta", out var delta))
                        _finishReason = GetString(delta, "stop_reason") ?? _finishReason;

                    ReadUsage(root);
                    return [];

                case "error":
                    throw new InvalidDataException(
                        $"Anthropic stream error: {ReadErrorMessage(root)}");

                default:
                    return [];
            }
        }

        private void ReadUsage(JsonElement element)
        {
            _inputTokens = ReadTokenCount(element, "input_tokens") ?? _inputTokens;
            _outputTokens = ReadTokenCount(element, "output_tokens") ?? _outputTokens;

            var cacheRead = ReadTokenCount(element, "cache_read_input_tokens");
            var cacheCreation = ReadTokenCount(element, "cache_creation_input_tokens");

            if (cacheRead is not null || cacheCreation is not null)
                _cachedInputTokens = (cacheRead ?? 0) + (cacheCreation ?? 0);

            _reasoningTokens =
                ReadNestedTokenCount(element, "output_tokens_details", "thinking_tokens")
                ?? _reasoningTokens;
        }

        private IReadOnlyList<StreamPart> ProcessBlockStart(JsonElement root)
        {
            if (!TryGetIndex(root, out var index) ||
                !root.TryGetProperty("content_block", out var block) ||
                GetString(block, "type") != "tool_use")
                return [];

            var state = GetOrCreate(index);
            state.Id = GetString(block, "id");
            state.Name = GetString(block, "name");

            return
            [
                new StreamPart(
                    StreamPartType.ToolCall,
                    "",
                    ToolIndex: index,
                    ToolCallId: state.Id ?? "",
                    ToolName: state.Name ?? "")
            ];
        }

        private IReadOnlyList<StreamPart> ProcessBlockDelta(JsonElement root)
        {
            if (!TryGetIndex(root, out var index) ||
                !root.TryGetProperty("delta", out var delta))
                return [];

            switch (GetString(delta, "type"))
            {
                case "text_delta":
                    var text = GetString(delta, "text");
                    if (string.IsNullOrEmpty(text))
                        return [];

                    _content.Append(text);
                    return [new StreamPart(StreamPartType.Content, text)];

                case "thinking_delta":
                    var thinking = GetString(delta, "thinking");
                    if (string.IsNullOrEmpty(thinking))
                        return [];

                    _reasoning.Append(thinking);
                    return [new StreamPart(StreamPartType.Reasoning, thinking)];

                case "signature_delta":
                    var signature = GetString(delta, "signature");
                    if (!string.IsNullOrEmpty(signature))
                        _reasoningSignature.Append(signature);

                    return [];

                case "input_json_delta":
                    var partialJson = GetString(delta, "partial_json");
                    if (string.IsNullOrEmpty(partialJson))
                        return [];

                    var state = GetOrCreate(index);
                    state.Arguments.Append(partialJson);

                    return
                    [
                        new StreamPart(
                            StreamPartType.ToolCall,
                            partialJson,
                            ToolIndex: index,
                            ToolCallId: state.Id ?? "",
                            ToolName: state.Name ?? "")
                    ];

                default:
                    return [];
            }
        }

        public NeuralAnswer? Complete()
        {
            var calls = _toolCalls
                .OrderBy(pair => pair.Key)
                .Where(pair =>
                    !string.IsNullOrEmpty(pair.Value.Id) &&
                    !string.IsNullOrEmpty(pair.Value.Name))
                .Select(pair => new ChatToolCall(
                    pair.Value.Id!,
                    pair.Value.Name!,
                    pair.Value.Arguments.Length > 0
                        ? pair.Value.Arguments.ToString()
                        : "{}"))
                .ToArray();

            var content = _content.Length > 0 ? _content.ToString() : null;
            var reasoning = _reasoning.Length > 0 ? _reasoning.ToString() : null;

            if (content is null && calls.Length == 0)
                return null;

            return new NeuralAnswer(
                "assistant",
                content,
                reasoning,
                calls,
                CreateMetaInfo(
                    _responseId,
                    _model,
                    _finishReason,
                    _inputTokens,
                    _outputTokens,
                    _cachedInputTokens,
                    _reasoningTokens),
                _reasoningSignature.Length > 0 ? _reasoningSignature.ToString() : null);
        }

        private MutableToolCall GetOrCreate(int index)
        {
            if (!_toolCalls.TryGetValue(index, out var state))
                _toolCalls[index] = state = new MutableToolCall();

            return state;
        }

        private static bool TryGetIndex(JsonElement root, out int index)
        {
            index = default;
            return root.TryGetProperty("index", out var element) &&
                   element.TryGetInt32(out index);
        }

        private sealed class MutableToolCall
        {
            public string? Id { get; set; }
            public string? Name { get; set; }
            public StringBuilder Arguments { get; } = new();
        }
    }
}