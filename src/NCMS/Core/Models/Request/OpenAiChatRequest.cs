using System.Text.Json;
using System.Text.Json.Serialization;
using NCMS.Core.Models.Chat;
using NCMS.Core.Tools;
using static NCMS.Core.Models.Request.OpenAiMessage;

namespace NCMS.Core.Models.Request;

public class OpenAiChatRequest
{
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("messages")]
    public IReadOnlyList<OpenAiMessage> Messages { get; init; } = [];

    [JsonPropertyName("temperature")]
    public double Temperature { get; init; } = 0.7d;

    [JsonPropertyName("top_p")]
    public double TopP { get; init; } = 0.9d;

    [JsonPropertyName("max_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int MaxTokens { get; init; }

    [JsonPropertyName("stream")]
    public bool Stream { get; init; }

    [JsonPropertyName("stream_options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StreamOptions? StreamOptions { get; init; }

    [JsonPropertyName("tools")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpenAiTool>? Tools { get; init; }

    [JsonPropertyName("thinking")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThinkingToggle? Thinking { get; init; }

    [JsonPropertyName("reasoning_effort")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningEffort { get; init; }

    public static OpenAiChatRequest Create(
        Settings settings,
        IReadOnlyList<ChatMessage> messages,
        bool? stream = null)
    {
        var thinking = settings.Thinking;
        var streaming = stream ?? settings.Stream;

        return new OpenAiChatRequest
        {
            Model = settings.ModelName,
            Messages = MapMessages(messages),
            Temperature = settings.Temperature,
            TopP = settings.Top_P,
            MaxTokens = settings.MaxTokens,
            Stream = streaming,
            StreamOptions = streaming ? new StreamOptions(true) : null,
            Tools = MapTools(settings.Tools),
            Thinking = new ThinkingToggle(thinking.Enabled ? "enabled" : "disabled"),
            ReasoningEffort = thinking.Enabled ? thinking.EffortValue : null,
        };
    }

    protected static List<OpenAiMessage> MapMessages(IReadOnlyList<ChatMessage> messages) =>
        [.. messages.Select(MapMessage)];

    protected static IReadOnlyList<OpenAiTool>? MapTools(IReadOnlyList<Tool>? tools)
    {
        if (tools is not { Count: > 0 })
            return null;

        return
        [
            .. tools.Select(tool => new OpenAiTool(
                "function",
                new OpenAiToolFunction(
                    tool.Function.Name,
                    tool.Function.Description,
                    NormalizeSchema(tool.Function.Parameters),
                    tool.Function.Strict
                )
            )),
        ];
    }

    private static OpenAiMessage MapMessage(ChatMessage message) =>
        new()
        {
            Role = message.Role,
            Content = CreateContent(message.Content),
            ToolCalls = message.ToolCalls is { Count: > 0 }
                ?
                [
                    .. message.ToolCalls.Select(call => new OpenAiToolCall(
                        call.Id,
                        "function",
                        new OpenAiFunctionCall(call.Name, call.ArgumentsOrDefault)
                    )),
                ]
                : null,
            ToolCallId = message.ToolCallId,
            Name = message.Name,
        };

    private static JsonElement? CreateContent(IReadOnlyList<ChatContentPart>? parts)
    {
        if (parts is not { Count: > 0 })
            return null;

        if (parts.Count == 1 && parts[0] is ChatTextPart singleText)
            return JsonSerializer.SerializeToElement(
                singleText.Text,
                JsonContext.Default.String
            );

        var blocks = new List<JsonElement>(parts.Count);

        foreach (var part in parts)
        {
            switch (part)
            {
                case ChatTextPart text:
                    blocks.Add(
                        JsonSerializer.SerializeToElement(
                            new OpenAiTextPart("text", text.Text),
                            JsonContext.Default.OpenAiTextPart
                        )
                    );
                    break;

                case ChatImagePart image:
                    blocks.Add(
                        JsonSerializer.SerializeToElement(
                            new OpenAiImagePart(
                                "image_url",
                                new OpenAiImageUrl(CreateDataUrl(image.ContentType, image.Data))
                            ),
                            JsonContext.Default.OpenAiImagePart
                        )
                    );
                    break;

                default:
                    throw new NotSupportedException(
                        $"Unsupported content part: {part.GetType().Name}"
                    );
            }
        }

        return JsonSerializer.SerializeToElement(blocks, JsonContext.Default.ListJsonElement);
    }

    private static string CreateDataUrl(string contentType, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentNullException.ThrowIfNull(data);

        return $"data:{contentType};base64,{Convert.ToBase64String(data)}";
    }

    private static JsonElement NormalizeSchema(JsonElement schema) =>
        schema.ValueKind is JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False
            ? schema
            : ObjectSchema;

    private static readonly JsonElement ObjectSchema = ParseRaw("""{"type":"object"}""");

    private static JsonElement ParseRaw(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>Text part of an OpenAI content array.</summary>
public sealed record OpenAiTextPart(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("text")] string Text
);

/// <summary>Image part of an OpenAI content array.</summary>
public sealed record OpenAiImagePart(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("image_url")] OpenAiImageUrl ImageUrl
);

/// <summary>Image url (or data url) of an OpenAI image part.</summary>
public sealed record OpenAiImageUrl([property: JsonPropertyName("url")] string Url);

public sealed record OpenAiMessage
{
    [JsonPropertyName("role")]
    public required string Role { get; init; }

    [JsonPropertyName("content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Content { get; init; }

    [JsonPropertyName("tool_calls")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<OpenAiToolCall>? ToolCalls { get; init; }

    [JsonPropertyName("tool_call_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolCallId { get; init; }

    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    public sealed record OpenAiToolCall(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] OpenAiFunctionCall Function
    );

    public sealed record OpenAiFunctionCall(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("arguments")] string Arguments
    );

    public sealed record OpenAiTool(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("function")] OpenAiToolFunction Function
    );

    public sealed record OpenAiToolFunction(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("description")] string Description,
        [property: JsonPropertyName("parameters")] JsonElement Parameters,
        [property: JsonPropertyName("strict")] bool Strict
    );

    public sealed record StreamOptions(
        [property: JsonPropertyName("include_usage")] bool IncludeUsage
    );

    public sealed record ThinkingToggle([property: JsonPropertyName("type")] string Type);
}
