using NCMS.Core.Models.Enums;

namespace NCMS.Core.Models.Request;

/// <summary>A fully prepared HTTP request for a model provider.</summary>
public sealed record LlmRequest(
    ApiType Provider,
    Uri Uri,
    IReadOnlyDictionary<string, string> Headers,
    object Body);