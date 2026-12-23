using System.Text.Json;
using System.Text.Json.Serialization;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Tools;

namespace MsHarness.Core.Models.LlmModels.Requests.Anthropic;

/// <summary>Request body for the Anthropic Messages API.</summary>
public sealed class AnthropicMessagesRequest
{
    public const string ApiVersion = "2023-06-01";

    private const int DefaultMaxTokens = 4096;
    private const int MinThinkingBudget = 1024;

    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("max_tokens")]
    public int MaxTokens { get; init; }

    [JsonPropertyName("system")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? System { get; init; }

    [JsonPropertyName("messages")]
    public IReadOnlyList<AnthropicMessage> Messages { get; init; } = [];

    [JsonPropertyName("temperature")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Temperature { get; init; }

    [JsonPropertyName("top_p")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TopP { get; init; }

    [JsonPropertyName("stream")]
    public bool Stream { get; init; }

    [JsonPropertyName("tools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AnthropicTool>? Tools { get; init; }

    [JsonPropertyName("thinking")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnthropicThinking? Thinking { get; init; }

    [JsonPropertyName("output_config")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnthropicOutputConfig? OutputConfig { get; init; }

    public static AnthropicMessagesRequest Create(
        Settings settings,
        IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(messages);

        var maxTokens = settings.MaxTokens > 0 ? settings.MaxTokens : DefaultMaxTokens;
        var thinking = CreateThinking(settings.Thinking, maxTokens);

        return new AnthropicMessagesRequest
        {
            Model = settings.ModelName,
            MaxTokens = maxTokens,
            System = CreateSystem(messages),
            Messages = CreateMessages(messages),
            // Extended thinking is incompatible with sampling overrides.
            Temperature = thinking is null ? settings.Temperature : null,
            TopP = thinking is null ? settings.Top_P : null,
            Stream = settings.Stream,
            Tools = CreateTools(settings.Tools),
            Thinking = thinking,
            OutputConfig = thinking is null
                ? null
                : new AnthropicOutputConfig(settings.Thinking.EffortValue)
        };
    }

    private static AnthropicThinking? CreateThinking(ThinkingOptions thinking, int maxTokens)
    {
        if (!thinking.Enabled || maxTokens <= MinThinkingBudget + 1)
            return null;

        var budget = thinking.Effort switch
        {
            ThinkingEffort.Low => maxTokens / 4,
            ThinkingEffort.High => maxTokens / 2,
            ThinkingEffort.Max => maxTokens - 1,
            _ => maxTokens / 2
        };

        budget = Math.Clamp(budget, MinThinkingBudget, maxTokens - 1);

        return new AnthropicThinking("enabled", budget);
    }

    private static JsonElement? CreateSystem(IReadOnlyList<ChatMessage> messages)
    {
        var systemText = string.Join(
            Environment.NewLine + Environment.NewLine,
            messages
                .Where(message => message.Role == SetRole.SetSystem())
                .Select(message => message.GetText())
                .Where(text => !string.IsNullOrWhiteSpace(text)));

        return string.IsNullOrWhiteSpace(systemText)
            ? null
            : JsonSerializer.SerializeToElement(systemText, JsonContext.Default.String);
    }

    private static List<AnthropicMessage> CreateMessages(
        IReadOnlyList<ChatMessage> messages)
    {
        var result = new List<AnthropicMessage>(messages.Count);

        foreach (var message in messages)
        {
            if (message.Role == SetRole.SetSystem())
                continue;

            var role = message.Role == SetRole.SetTool()
                ? SetRole.SetUser()
                : message.Role;

            var blocks = CreateBlocks(message);
            if (blocks.Count == 0)
                continue;

            if (result.Count > 0 && result[^1].Role == role)
            {
                result[^1].Content.AddRange(blocks);
                continue;
            }

            result.Add(new AnthropicMessage
            {
                Role = role,
                Content = blocks
            });
        }

        return result;
    }

    private static List<JsonElement> CreateBlocks(ChatMessage message)
    {
        if (message.Role == SetRole.SetTool())
            return [CreateToolResultBlock(message)];

        var blocks = new List<JsonElement>(message.Content?.Count ?? 0);

        if (message.Role == SetRole.SetAssistant() &&
            !string.IsNullOrWhiteSpace(message.Reasoning) &&
            !string.IsNullOrWhiteSpace(message.ReasoningSignature))
        {
            blocks.Add(CreateThinkingBlock(message.Reasoning, message.ReasoningSignature));
        }

        if (message.Content is { Count: > 0 })
        {
            foreach (var part in message.Content)
            {
                switch (part)
                {
                    case ChatTextPart text:
                        blocks.Add(CreateTextBlock(text.Text));
                        break;

                    case ChatImagePart image:
                        blocks.Add(CreateImageBlock(image));
                        break;

                    default:
                        throw new NotSupportedException(
                            $"Unsupported content part: {part.GetType().Name}");
                }
            }
        }

        if (message.ToolCalls is { Count: > 0 })
        {
            foreach (var call in message.ToolCalls)
                blocks.Add(CreateToolUseBlock(call));
        }

        return blocks;
    }

    private static JsonElement CreateTextBlock(string text)
        => JsonSerializer.SerializeToElement(
            new AnthropicTextBlock("text", text),
            JsonContext.Default.AnthropicTextBlock);

    private static JsonElement CreateThinkingBlock(string thinking, string signature)
        => JsonSerializer.SerializeToElement(
            new AnthropicThinkingBlock("thinking", thinking, signature),
            JsonContext.Default.AnthropicThinkingBlock);

    private static JsonElement CreateImageBlock(ChatImagePart image)
        => JsonSerializer.SerializeToElement(
            new AnthropicImageBlock(
                "image",
                new AnthropicImageSource(
                    "base64",
                    image.ContentType,
                    Convert.ToBase64String(image.Data))),
            JsonContext.Default.AnthropicImageBlock);

    private static JsonElement CreateToolUseBlock(ChatToolCall call)
        => JsonSerializer.SerializeToElement(
            new AnthropicToolUseBlock(
                "tool_use",
                call.Id,
                call.Name,
                ParseArguments(call.ArgumentsOrDefault)),
            JsonContext.Default.AnthropicToolUseBlock);

    private static JsonElement CreateToolResultBlock(ChatMessage message)
        => JsonSerializer.SerializeToElement(
            new AnthropicToolResultBlock(
                "tool_result",
                message.ToolCallId ?? string.Empty,
                CreateToolResultContent(message.Content)),
            JsonContext.Default.AnthropicToolResultBlock);

    private static JsonElement CreateToolResultContent(IReadOnlyList<ChatContentPart>? parts)
    {
        if (parts is not { Count: > 0 })
            return EmptyObjectString;

        if (parts.All(part => part is ChatTextPart))
        {
            var text = string.Join(
                Environment.NewLine,
                parts.OfType<ChatTextPart>().Select(part => part.Text));

            return JsonSerializer.SerializeToElement(text, JsonContext.Default.String);
        }

        var blocks = new List<JsonElement>(parts.Count);

        foreach (var part in parts)
        {
            switch (part)
            {
                case ChatTextPart text:
                    blocks.Add(CreateTextBlock(text.Text));
                    break;

                case ChatImagePart image:
                    blocks.Add(CreateImageBlock(image));
                    break;

                default:
                    throw new NotSupportedException(
                        $"Unsupported content part: {part.GetType().Name}");
            }
        }

        return JsonSerializer.SerializeToElement(blocks, JsonContext.Default.ListJsonElement);
    }

    private static IReadOnlyList<AnthropicTool>? CreateTools(IReadOnlyList<Tool>? tools)
    {
        if (tools is not { Count: > 0 })
            return null;

        return [.. tools.Select(tool => new AnthropicTool(
            tool.Function.Name,
            tool.Function.Description,
            NormalizeSchema(tool.Function.Parameters)))];
    }

    private static JsonElement ParseArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return EmptyObject;

        try
        {
            using var document = JsonDocument.Parse(arguments);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return EmptyObject;
        }
    }

    private static JsonElement NormalizeSchema(JsonElement schema)
        => schema.ValueKind is JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False
            ? schema
            : ObjectSchema;

    private static readonly JsonElement EmptyObject = ParseRaw("{}");

    private static readonly JsonElement EmptyObjectString = ParseRaw("\"\"");

    private static readonly JsonElement ObjectSchema = ParseRaw("""{"type":"object"}""");

    private static JsonElement ParseRaw(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>Text content block of an Anthropic message.</summary>
public sealed record AnthropicTextBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("text")] string Text);

/// <summary>Signed extended thinking block, replayed on later requests.</summary>
public sealed record AnthropicThinkingBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("thinking")] string Thinking,
    [property: JsonPropertyName("signature")] string Signature);

/// <summary>Base64 image payload of an Anthropic image block.</summary>
public sealed record AnthropicImageSource(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("media_type")] string MediaType,
    [property: JsonPropertyName("data")] string Data);

/// <summary>Image content block of an Anthropic message.</summary>
public sealed record AnthropicImageBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("source")] AnthropicImageSource Source);

/// <summary>Tool invocation requested by the model.</summary>
public sealed record AnthropicToolUseBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("input")] JsonElement Input);

/// <summary>Tool execution result sent back to the model.</summary>
public sealed record AnthropicToolResultBlock(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("tool_use_id")] string ToolUseId,
    [property: JsonPropertyName("content")] JsonElement Content);

public sealed class AnthropicMessage
{
    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("content")]
    public required List<JsonElement> Content { get; init; }
}

public sealed record AnthropicTool(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("input_schema")] JsonElement InputSchema);

public sealed record AnthropicThinking(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("budget_tokens")] int BudgetTokens);

public sealed record AnthropicOutputConfig(
    [property: JsonPropertyName("effort")] string Effort);