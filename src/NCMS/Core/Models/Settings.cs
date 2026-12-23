using System.Text;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;

namespace NCMS.Core.Models;

public sealed class Settings
{
    /// <summary>Full request URL, for example <c>https://api.deepseek.com/chat/completions</c>.</summary>
    public required string Endpoint { get; set; }
    public required ApiType Provider { get; set; }
    public required string ApiKey { get; set; } = "";
    public required string ModelName { get; set; }
    public double Temperature { get; set; } = 0.7;
    public double Top_P { get; set; } = 0.9;
    public int MaxTokens { get; set; } = 4096;

    public int MaxContextTokens {get; set;} = 128_000;
    public float SummarizedEdge {get; set;} = 0.85f;
    public SummarizationMode SummarizationMode { get; set; } = SummarizationMode.EventOnly;

    /// <summary>Number of latest messages kept untouched when summarizing the context.</summary>
    public int KeepLastMessages { get; set; } = 1;

    public string SummaryMessagePrefix { get; set; } =
        "Summary of the previous conversation:\n\n";

    public string SummarizationPrompt { get; set; } =
        "You compress conversation history so it can be continued. Preserve key facts, " +
        "agreements, decisions, open questions, names, paths, commands, and tool call " +
        "results. Return only the summary text.";

    /// <summary>
    /// Streaming flag used by request builders. The client forces this per call:
    /// non-streaming for SendAsync and streaming for StreamAsync.
    /// </summary>
    public bool Stream { get; set; } = false;
    public ThinkingOptions Thinking { get; set; } = new();
    public IReadOnlyList<Tool>? Tools { get; set; }

    public override string ToString()
    {
        var str = new StringBuilder();
        const int lineWidth = 50;
        var separator = new string('=', lineWidth);

        str.AppendLine(separator);
        str.AppendLine("Settings");
        str.AppendLine($"Endpoint: {Endpoint}");
        str.AppendLine($"Provider: {Provider}");
        str.AppendLine($"ApiKey: {MaskApiKey(ApiKey)}");
        str.AppendLine($"ModelName: {ModelName}");
        str.AppendLine($"Temperature: {Temperature}");
        str.AppendLine($"Top_P: {Top_P}");
        str.AppendLine($"MaxTokens: {MaxTokens}");
        str.AppendLine($"MaxContextTokens: {MaxContextTokens}");
        str.AppendLine($"SummarizedEdge: {SummarizedEdge}");
        str.AppendLine($"SummarizationMode: {SummarizationMode}");
        str.AppendLine($"KeepLastMessages: {KeepLastMessages}");
        str.AppendLine($"SummaryMessagePrefix: {SummaryMessagePrefix}");
        str.AppendLine($"SummarizationPrompt: {SummarizationPrompt}");
        str.AppendLine($"Stream: {Stream}");
        str.AppendLine($"Thinking: {Thinking}");

        str.AppendLine(separator);
        str.AppendLine("Tools");

        if (Tools?.Count > 0)
        {
            foreach (var tool in Tools)
                str.Append(tool);
        }
        else
        {
            str.AppendLine("No tools configured.");
        }

        str.AppendLine(separator);
        return str.ToString();
    }

    private static string MaskApiKey(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
            return "(empty)";

        return apiKey.Length <= 4
            ? "****"
            : $"****{apiKey[^4..]}";
    }
}

public sealed class ThinkingOptions
{
    public bool Enabled { get; set; }

    public ThinkingEffort Effort { get; set; } = ThinkingEffort.High;

    public string EffortValue => Effort switch
    {
        ThinkingEffort.Low => "low",
        ThinkingEffort.High => "high",
        ThinkingEffort.Max => "max",
        _ => "high"
    };

    public override string ToString() =>
        $"Enabled: {Enabled}, Effort: {Effort}";
}