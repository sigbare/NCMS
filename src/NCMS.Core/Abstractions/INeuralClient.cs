using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Responce;

namespace NCMS.Core.Abstractions;


/// <summary>
/// Client scope with context
/// </summary>
public interface INeuralClient : IDisposable
{
    /// <summary>
    /// Client context
    /// </summary>
    NeuralContext? Context { get; }

    bool IsDebugMode {get;}

    /// <summary>
    /// sniffing only in debug mode
    /// </summary>
    event Action<NeuralAnswer>? DebugEvent;

    /// <summary>
    /// create new neural context
    /// </summary>
    /// <param name="settings">settings for new context</param>
    /// <param name="client"></param>
    /// <param name="systemPrompt"></param>
    /// <returns></returns>
    INeuralClient CreateNewContext(
        Settings settings,
        HttpClient client,
        string? systemPrompt = null);

    /// <summary>
    /// clear current context
    /// </summary>
    /// <param name="clearSystemPrompt">should we clear system prompt if false and not set new System promp we save old prompt</param>
    /// <param name="newSystemPrompt">new system promp if set replace old prompt</param>
    void ClearContext(
        bool clearSystemPrompt,
        string? newSystemPrompt);

    Task<NeuralAnswer> SendAsync(
        List<ChatMessage> messages,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<StreamPart> StreamAsync(
        List<ChatMessage> messages,
        CancellationToken cancellationToken = default);

    Task<NeuralAnswer> SendAsync(
        ChatMessage message,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<StreamPart> StreamAsync(
        ChatMessage message,
        CancellationToken cancellationToken = default);
    
    bool TrySubscribeSummarizationThreshold(Action<ContextMetaInfo> action, out string error);
}
