using System.Text;

namespace NCMS.Core.Models.Chat;

public sealed record ChatMessage
{
    public required string Role { get; init; }
    public IReadOnlyList<ChatContentPart>? Content { get; init; }
    public IReadOnlyList<ChatToolCall>? ToolCalls { get; init; }
    public string? ToolCallId { get; init; }

    public string? Name { get; init; }

    /// <summary>Opaque provider reasoning returned with an assistant message.</summary>
    public string? Reasoning { get; init; }

    /// <summary>Opaque signature required to replay Anthropic thinking blocks.</summary>
    public string? ReasoningSignature { get; init; }

    public string? GetText()
    {
        if (Content is null)
            return null;

        var textParts = Content.OfType<ChatTextPart>().Select(part => part.Text).ToArray();

        return textParts.Length == 0 ? null : string.Join(Environment.NewLine, textParts);
    }

    public string ToString(bool FullMode)
    {
        if (!FullMode)
            return ToString();
        else
        {
            var builder = new StringBuilder();

            var content =
                Content is null ? "(null)"
                : Content.OfType<ChatTextPart>().Select(part => part.Text).FirstOrDefault()
                    is { } text
                    ? text
                : "(multimodal)";

            var tools = ToolCalls is { Count: > 0 } ? string.Join(", ", ToolCalls) : "(none)";

            builder.Append($"Message: Role={Role}, Content=\"{content}\", ");
            builder.Append($"Name={Name ?? "(null)"}, ToolCallId={ToolCallId ?? "(null)"}, ");
            builder.Append($"ToolCalls=[{tools}]");

            return builder.ToString();
        }
    }

    public override string ToString()
    {
        var builder = new StringBuilder();

        var content =
            Content is null ? "(null)"
            : Content.OfType<ChatTextPart>().Select(part => part.Text).FirstOrDefault() is { } text
                ? text
            : "(multimodal)";

        if (content.Length > 20)
            content = $"{content[..20]}...";

        var tools = ToolCalls is { Count: > 0 } ? string.Join(", ", ToolCalls) : "(none)";

        builder.Append($"Message: Role={Role}, Content=\"{content}\", ");
        builder.Append($"Name={Name ?? "(null)"}, ToolCallId={ToolCallId ?? "(null)"}, ");
        builder.Append($"ToolCalls=[{tools}]");

        return builder.ToString();
    }
}

public abstract record ChatContentPart;

public sealed record ChatTextPart(string Text) : ChatContentPart;

public sealed record ChatImagePart(string ContentType, byte[] Data) : ChatContentPart;

public sealed record ChatToolCall(string Id, string Name, string Arguments)
{
    public string ArgumentsOrDefault => string.IsNullOrWhiteSpace(Arguments) ? "{}" : Arguments;

    public override string ToString() => $"{Name} (Id={Id}, Arguments=\"{Arguments}\")";
}

public enum StreamPartType
{
    Reasoning,
    Content,
    ToolCall
}

public sealed record StreamPart(
    StreamPartType Type,
    string Text,
    int? ToolIndex = null,
    string? ToolCallId = null,
    string? ToolName = null);
