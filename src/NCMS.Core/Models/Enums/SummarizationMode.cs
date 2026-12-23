namespace NCMS.Core.Models.Enums;

/// <summary>How the client reacts when the context usage reaches <see cref="Settings.SummarizedEdge"/>.</summary>
public enum SummarizationMode
{
    /// <summary>Do nothing when the threshold is reached.</summary>
    None,

    /// <summary>Raise <see cref="NeuralContext.SummarizationThresholdReached"/> and let subscribers decide.</summary>
    EventOnly,

    /// <summary>Automatically summarize the context through the model.</summary>
    Auto,
}
