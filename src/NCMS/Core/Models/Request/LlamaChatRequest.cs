using System.Text.Json.Serialization;
using NCMS.Core.Models.Chat;
using static NCMS.Core.Models.Request.OpenAiMessage;

namespace NCMS.Core.Models.Request;

/// <summary>
/// Request body for a locally running llama.cpp server. Shares the OpenAI-compatible
/// shape and adds llama.cpp-specific chat template arguments.
/// </summary>
public sealed class LlamaChatRequest : OpenAiChatRequest
{
    [JsonPropertyName("chat_template_kwargs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, bool>? ChatTemplateKwargs { get; init; }

    public static new LlamaChatRequest Create(
        Settings settings,
        IReadOnlyList<ChatMessage> messages,
        bool? stream = null)
    {
        var streaming = stream ?? settings.Stream;

        return new()
        {
            Model = settings.ModelName,
            Messages = MapMessages(messages),
            Temperature = settings.Temperature,
            TopP = settings.Top_P,
            MaxTokens = settings.MaxTokens,
            Stream = streaming,
            StreamOptions = streaming ? new StreamOptions(true) : null,
            Tools = MapTools(settings.Tools),
            ChatTemplateKwargs = new Dictionary<string, bool>
            {
                ["enable_thinking"] = settings.Thinking.Enabled
            }
        };
    }
}