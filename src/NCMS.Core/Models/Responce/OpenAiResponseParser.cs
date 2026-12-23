using System.Text;
using System.Text.Json;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Common;
using NCMS.Core.Models.Enums;

namespace NCMS.Core.Models.Responce;

public static class OpenAiResponseParser
{
    public static NeuralAnswer ParseCompletion(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            throw new InvalidDataException("Response does not contain choices.");
        }

        var message = choices[0].GetProperty("message");
        var role = GetString(message, "role");

        if (string.IsNullOrEmpty(role))
            throw new InvalidDataException("Invalid answer");

        var content = GetContent(message);
        var reasoning = GetString(message, "reasoning")
            ?? GetString(message, "reasoning_content");

        var toolCalls = new List<ChatToolCall>();

        if (message.TryGetProperty("tool_calls", out var calls) &&
            calls.ValueKind == JsonValueKind.Array)
        {
            foreach (var call in calls.EnumerateArray())
            {
                if (!call.TryGetProperty("function", out var function))
                    continue;

                var id = GetString(call, "id");
                var name = GetString(function, "name");

                if (string.IsNullOrWhiteSpace(id) ||
                    string.IsNullOrWhiteSpace(name))
                    continue;

                var arguments = function.TryGetProperty("arguments", out var args)
                    ? args.ValueKind == JsonValueKind.String
                        ? args.GetString() ?? "{}"
                        : args.GetRawText()
                    : "{}";

                toolCalls.Add(new ChatToolCall(id, name, arguments));
            }
        }

        return new NeuralAnswer(role, content, reasoning, toolCalls,
            CreateMetaInfo(
                GetString(root, "id"),
                GetString(root, "model"),
                GetString(choices[0], "finish_reason"),
                ReadUsageToken(root, "prompt_tokens"),
                ReadUsageToken(root, "completion_tokens"),
                ReadUsageToken(root, "total_tokens"),
                ReadUsageToken(root, "prompt_cache_hit_tokens")
                    ?? ReadNestedUsageToken(root, "prompt_tokens_details", "cached_tokens"),
                ReadNestedUsageToken(root, "completion_tokens_details", "reasoning_tokens")),
            null);
    }

    public static ILlmStreamParser CreateStreamParser() => new OpenAiStreamParser();

    private static NeuralMetaInfo CreateMetaInfo(
        string? responseId,
        string? model,
        string? finishReason,
        int? inputTokens,
        int? outputTokens,
        int? totalTokens,
        int? cachedInputTokens,
        int? reasoningTokens)
    {
        if (totalTokens is null && (inputTokens is not null || outputTokens is not null))
            totalTokens = (inputTokens ?? 0) + (outputTokens ?? 0);


        return new NeuralMetaInfo
        {
            Provider = ApiType.OpenAi,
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

    private static string GetContent(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
            return "";

        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";

        if (content.ValueKind != JsonValueKind.Array)
            return "";

        var builder = new StringBuilder();

        foreach (var part in content.EnumerateArray())
            if (GetString(part, "type") == "text")
                builder.Append(GetString(part, "text"));

        return builder.ToString();
    }

    private static int? ReadUsageToken(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty(propertyName, out var tokenElement) ||
            !tokenElement.TryGetInt32(out var count))
            return null;

        return count;
    }

    private static int? ReadNestedUsageToken(
        JsonElement root,
        string detailsName,
        string propertyName)
    {
        if (!root.TryGetProperty("usage", out var usage) ||
            usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty(detailsName, out var details) ||
            details.ValueKind != JsonValueKind.Object ||
            !details.TryGetProperty(propertyName, out var tokenElement) ||
            !tokenElement.TryGetInt32(out var count))
            return null;

        return count;
    }

    private static string? GetString(JsonElement element, string propertyName)
        => element.ValueKind == JsonValueKind.Object &&
           element.TryGetProperty(propertyName, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed class OpenAiStreamParser : ILlmStreamParser
    {
        private readonly StringBuilder _content = new();
        private readonly StringBuilder _reasoning = new();
        private readonly Dictionary<int, MutableToolCall> _toolCalls = [];
        private string? _responseId;
        private string? _model;
        private string? _finishReason;
        private int? _inputTokens;
        private int? _outputTokens;
        private int? _totalTokens;
        private int? _cachedInputTokens;
        private int? _reasoningTokens;

        public IReadOnlyList<StreamPart> ProcessLine(string line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
                return [];

            var data = line["data:".Length..].Trim();

            if (data == "[DONE]" || string.IsNullOrWhiteSpace(data))
                return [];

            using var document = JsonDocument.Parse(data);
            var root = document.RootElement;

            _responseId = GetString(root, "id") ?? _responseId;
            _model = GetString(root, "model") ?? _model;
            UpdateUsage(root);

            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0)
                return [];

            var choice = choices[0];
            _finishReason = GetString(choice, "finish_reason") ?? _finishReason;

            if (!choice.TryGetProperty("delta", out var delta) ||
                delta.ValueKind != JsonValueKind.Object)
                return [];

            var parts = new List<StreamPart>(3);

            var reasoning = GetString(delta, "reasoning")
                ?? GetString(delta, "reasoning_content");

            if (!string.IsNullOrEmpty(reasoning))
            {
                _reasoning.Append(reasoning);
                parts.Add(new StreamPart(StreamPartType.Reasoning, reasoning));
            }

            var content = GetString(delta, "content");

            if (!string.IsNullOrEmpty(content))
            {
                _content.Append(content);
                parts.Add(new StreamPart(StreamPartType.Content, content));
            }

            if (delta.TryGetProperty("tool_calls", out var calls) &&
                calls.ValueKind == JsonValueKind.Array)
            {
                foreach (var (call, position) in calls.EnumerateArray().Select((item, i) => (item, i)))
                {
                    var index = call.TryGetProperty("index", out var indexElement) &&
                                indexElement.TryGetInt32(out var parsedIndex)
                        ? parsedIndex
                        : position;

                    if (!_toolCalls.TryGetValue(index, out var state))
                        _toolCalls[index] = state = new MutableToolCall();

                    var idPart = GetString(call, "id");
                    if (state.Id is null && !string.IsNullOrEmpty(idPart))
                        state.Id = idPart;

                    string? argumentsPart = null;

                    if (call.TryGetProperty("function", out var function) &&
                        function.ValueKind == JsonValueKind.Object)
                    {
                        var namePart = GetString(function, "name");
                        if (state.Name is null && !string.IsNullOrEmpty(namePart))
                            state.Name = namePart;

                        argumentsPart = GetString(function, "arguments");
                        if (argumentsPart is not null)
                            state.Arguments.Append(argumentsPart);
                    }

                    parts.Add(new StreamPart(
                        StreamPartType.ToolCall,
                        argumentsPart ?? "",
                        ToolIndex: index,
                        ToolCallId: state.Id ?? "",
                        ToolName: state.Name ?? ""));
                }
            }

            return parts;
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

            var meta = CreateMetaInfo(
                _responseId,
                _model,
                _finishReason,
                _inputTokens,
                _outputTokens,
                _totalTokens,
                _cachedInputTokens,
                _reasoningTokens);

            return new NeuralAnswer("assistant", content, reasoning, calls, meta);
        }

        private void UpdateUsage(JsonElement root)
        {
            _inputTokens = ReadUsageToken(root, "prompt_tokens") ?? _inputTokens;
            _outputTokens = ReadUsageToken(root, "completion_tokens") ?? _outputTokens;
            _totalTokens = ReadUsageToken(root, "total_tokens") ?? _totalTokens;
            _cachedInputTokens =
                ReadUsageToken(root, "prompt_cache_hit_tokens")
                ?? ReadNestedUsageToken(root, "prompt_tokens_details", "cached_tokens")
                ?? _cachedInputTokens;
            _reasoningTokens =
                ReadNestedUsageToken(root, "completion_tokens_details", "reasoning_tokens")
                ?? _reasoningTokens;
        }

        private sealed class MutableToolCall
        {
            public string? Id { get; set; }
            public string? Name { get; set; }
            public StringBuilder Arguments { get; } = new();
        }
    }
}