using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;

namespace NCMS.Core.Models;

public sealed class NeuralContext
{
    private readonly List<ChatMessage> _messages = [];
    private ChatMessage? _systemPrompt = null;
    public ContextMetaInfo MetaInfo { get; private set; }
    public Settings Settings { get; private set; }

    internal ChatMessage? SystemPrompt => _systemPrompt;

    /// <summary>
    /// Raised once when the context usage crosses <see cref="Settings.SummarizedEdge"/>.
    /// </summary>
    public event Action<ContextMetaInfo>? SummarizationThresholdReached;

    public NeuralContext(Settings settings, string? systemPrompt = null)
    {
        Settings = settings;
        MetaInfo = CreateMetaInfo(0);

        if (!string.IsNullOrEmpty(systemPrompt))
        {
            _systemPrompt = new ChatMessage()
            {
                Role = SetRole.SetSystem(),
                Content = MessageFactory.FromText(systemPrompt),
            };
        }
    }

    public void ChangeSettings(Settings newSettings)
    {
        ArgumentNullException.ThrowIfNull(newSettings);
        Settings = newSettings;
        UpdateContextMetaInfo(MetaInfo.ContextTokenCount);
    }

    public LlmRequest CreateRequest(ChatMessage message, bool? stream = null)
    {
        _messages.Add(message);

        return CreateApiRequest(stream);
    }

    public LlmRequest CreateRequest(List<ChatMessage> messages, bool? stream = null)
    {
        _messages.AddRange(messages);

        return CreateApiRequest(stream);
    }

    private LlmRequest CreateApiRequest(bool? stream)
    {
        var request = JsonRequestFactory.Create(Settings, BuildRequestMessages(), stream);

        // Request bodies already contain base64 copies of images, so history replaces the
        // payloads with a text placeholder; otherwise every screenshot is resent on each turn
        // and a long session eventually exceeds the provider request size limit (HTTP 413).
        ReleaseImagePayloads();

        return request;
    }

    public const string ImagePlaceholder = "[image omitted from history to save context]";

    private void ReleaseImagePayloads()
    {
        for (var index = 0; index < _messages.Count; index++)
        {
            var message = _messages[index];

            if (
                message.Content is not { Count: > 0 } content
                || !content.Any(part => part is ChatImagePart)
            )
                continue;

            var parts = new List<ChatContentPart>(content.Count);

            // Keep text parts in place and swap every image for a placeholder, so roles and
            // part order of the dialog stay the same for providers.
            foreach (var part in content)
            {
                parts.Add(part is ChatImagePart ? new ChatTextPart(ImagePlaceholder) : part);
            }

            _messages[index] = message with { Content = parts };
        }
    }

    private static readonly string MissingToolResponsePlaceholder =
        "Tool call was not executed: no result was produced (cancelled, failed or call limit reached).";

    // Providers reject a history where an assistant tool_calls message is not answered by a
    // tool message for every id (and where tool messages do not belong to a preceding call).
    private List<ChatMessage> BuildRequestMessages()
    {
        var messages = new List<ChatMessage>(_messages.Count + (_systemPrompt is null ? 0 : 1));

        if (_systemPrompt is not null)
            messages.Add(_systemPrompt);

        for (var index = 0; index < _messages.Count; index++)
        {
            var message = _messages[index];

            if (IsToolMessage(message))
                continue;

            if (
                message.Role == SetRole.SetAssistant()
                && message.ToolCalls is not { Count: > 0 }
                && message.Content is null
            )
                continue;

            if (message.Role == SetRole.SetAssistant() && message.ToolCalls is { Count: > 0 } calls)
            {
                messages.Add(WithValidArguments(message, calls));
                index = AppendToolResponses(messages, index, calls);
                continue;
            }

            messages.Add(message);
        }

        return messages;
    }

    private int AppendToolResponses(
        List<ChatMessage> target,
        int assistantIndex,
        IReadOnlyList<ChatToolCall> calls
    )
    {
        var requested = calls.Select(call => call.Id).ToHashSet(StringComparer.Ordinal);
        var answered = new HashSet<string>(StringComparer.Ordinal);

        while (assistantIndex + 1 < _messages.Count && IsToolMessage(_messages[assistantIndex + 1]))
        {
            assistantIndex++;
            var response = _messages[assistantIndex];

            if (
                response.ToolCallId is null
                || !requested.Contains(response.ToolCallId)
                || !answered.Add(response.ToolCallId)
            )
                continue;

            target.Add(response);
        }

        foreach (var call in calls)
        {
            if (answered.Contains(call.Id))
                continue;

            target.Add(
                new ChatMessage
                {
                    Role = SetRole.SetTool(),
                    ToolCallId = call.Id,
                    Content = MessageFactory.FromText(MissingToolResponsePlaceholder),
                }
            );
        }

        return assistantIndex;
    }

    private static ChatMessage WithValidArguments(
        ChatMessage message,
        IReadOnlyList<ChatToolCall> calls
    )
    {
        if (calls.All(call => !string.IsNullOrWhiteSpace(call.Arguments)))
            return message;

        return message with
        {
            ToolCalls =
            [
                .. calls.Select(call =>
                    string.IsNullOrWhiteSpace(call.Arguments)
                        ? call with
                        {
                            Arguments = "{}",
                        }
                        : call
                ),
            ],
        };
    }

    private static bool IsToolMessage(ChatMessage message) => message.Role == SetRole.SetTool();

    //Clear Context and Summarized chat
    public void Summarized(ChatMessage newContext)
        => Summarized(newContext, []);

    public void Summarized(ChatMessage newContext, IReadOnlyList<ChatMessage> preservedMessages)
    {
        ArgumentNullException.ThrowIfNull(newContext);
        ArgumentNullException.ThrowIfNull(preservedMessages);

        _messages.Clear();
        _messages.Add(newContext);
        _messages.AddRange(preservedMessages);

        MetaInfo = CreateMetaInfo(0);
    }

    public IReadOnlyList<ChatMessage> GetMessagesToSummarize()
    {
        var start = GetPreservedStartIndex();
        return start == 0 ? [] : _messages.Take(start).ToArray();
    }

    public IReadOnlyList<ChatMessage> GetPreservedMessages()
    {
        var start = GetPreservedStartIndex();
        return start >= _messages.Count ? [] : _messages.Skip(start).ToArray();
    }

    private int GetPreservedStartIndex()
    {
        var keep = Math.Max(0, Settings.KeepLastMessages);
        var start = Math.Max(0, _messages.Count - keep);

        // An in-flight tool call group cannot be summarized without breaking the next
        // tool response, so keep the trailing group even when KeepLastMessages is 0.
        if (keep == 0)
        {
            var groupStart = GetTrailingToolCallGroupStart();
            if (groupStart >= 0)
                start = groupStart;
        }

        // Do not cut inside a tool call group: a preserved tool result needs its assistant call.
        while (start > 0 && start < _messages.Count && IsToolMessage(_messages[start]))
            start--;

        return start;
    }

    private int GetTrailingToolCallGroupStart()
    {
        if (_messages.Count == 0)
            return -1;

        var index = _messages.Count - 1;

        if (IsToolMessage(_messages[index]))
        {
            while (index > 0 && IsToolMessage(_messages[index]))
                index--;
        }

        return _messages[index].Role == SetRole.SetAssistant()
               && _messages[index].ToolCalls is { Count: > 0 }
            ? index
            : -1;
    }

    public void AddAssistantResponse(ChatMessage message) => _messages.Add(message);

    public void AddToolCallResult(ChatMessage message) => _messages.Add(message);

    public IReadOnlyList<ChatMessage> GetMessages() => [.. _messages];

    /// <summary>Updates the total token count of the current context window.</summary>
    public void UpdateContextTokenCount(int tokenCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tokenCount);

        UpdateContextMetaInfo(tokenCount);
    }

    private void UpdateContextMetaInfo(int tokenCount)
    {
        var wasNeedSummarized = MetaInfo.IsNeedSummarized;
        MetaInfo = CreateMetaInfo(tokenCount);

        if (wasNeedSummarized || !MetaInfo.IsNeedSummarized)
            return;

        if (Settings.SummarizationMode == SummarizationMode.EventOnly)
            SummarizationThresholdReached?.Invoke(MetaInfo);
    }

    private ContextMetaInfo CreateMetaInfo(int tokenCount)
    {
        var usage = Settings.MaxContextTokens > 0
            ? tokenCount / (double)Settings.MaxContextTokens
            : 0d;

        return new ContextMetaInfo
        {
            ContextTokenCount = tokenCount,
            ContextUsagePercent = usage * 100d,
            IsNeedSummarized = usage >= Settings.SummarizedEdge,
        };
    }
}

public sealed record ContextMetaInfo
{
    public int ContextTokenCount { get; init; }
    public double ContextUsagePercent { get; init; }
    public bool IsNeedSummarized { get; init; }
}
