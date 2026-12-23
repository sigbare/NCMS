using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Common;

namespace NCMS.Core.Models.Responce;

public sealed record NeuralAnswer(
    string Role,
    string? Content,
    string? Reasoning,
    IReadOnlyList<ChatToolCall> ToolCalls,
    NeuralMetaInfo MetaInfo,
    string? ReasoningSignature = null);

public interface ILlmStreamParser
{
    IReadOnlyList<StreamPart> ProcessLine(string line);

    NeuralAnswer? Complete();
}