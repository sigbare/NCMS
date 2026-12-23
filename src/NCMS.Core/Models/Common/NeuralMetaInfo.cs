using NCMS.Core.Models.Enums;

namespace NCMS.Core.Models.Common;

/// <summary>Response metadata reported by a model provider.</summary>
public sealed record NeuralMetaInfo
{
    public ApiType? Provider { get; init; }
    public string? Model { get; init; }
    public string? ResponseId { get; init; }
    public string? FinishReason { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? TotalTokens { get; init; }
    public int? CachedInputTokens { get; init; }
    public int? ReasoningTokens { get; init; }
}

