using System.Text.Json;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;

namespace NCMS.Tests.Core;

public class NeuralContextTests
{
    private const string MissingToolResponsePlaceholder =
        "Tool call was not executed: no result was produced (cancelled, failed or call limit reached).";

    private static Settings CreateSettings()
    {
        var settings = TestSettings.Create();
        settings.MaxContextTokens = 100;
        settings.SummarizedEdge = 0.5f;
        settings.KeepLastMessages = 1;
        settings.SummarizationMode = SummarizationMode.EventOnly;
        return settings;
    }

    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static ChatMessage Assistant(params ChatToolCall[] calls) => new()
    {
        Role = SetRole.SetAssistant(),
        ToolCalls = calls,
    };

    private static ChatMessage Tool(string? id, string text) => new()
    {
        Role = SetRole.SetTool(),
        ToolCallId = id,
        Content = MessageFactory.FromText(text),
    };

    private static OpenAiChatRequest CreateOpenAiBody(
        NeuralContext context,
        params ChatMessage[] messages) =>
        Assert.IsType<OpenAiChatRequest>(context.CreateRequest(messages.ToList()).Body);

    private static OpenAiChatRequest CreateOpenAiBody(NeuralContext context, ChatMessage message) =>
        Assert.IsType<OpenAiChatRequest>(context.CreateRequest(message).Body);

    [Fact]
    public void Constructor_InitializesEmptyState()
    {
        var settings = CreateSettings();

        var context = new NeuralContext(settings);

        Assert.Same(settings, context.Settings);
        Assert.Empty(context.GetMessages());
        Assert.Equal(0, context.MetaInfo.ContextTokenCount);
        Assert.Equal(0, context.MetaInfo.ContextUsagePercent);
        Assert.False(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void Constructor_WithSystemPrompt_PrependsSystemMessageOnlyToRequest()
    {
        var context = new NeuralContext(CreateSettings(), "be nice");

        var body = CreateOpenAiBody(context, User("hello"));

        Assert.Equal(2, body.Messages.Count);
        Assert.Equal("system", body.Messages[0].Role);
        Assert.Equal("be nice", body.Messages[0].Content!.Value.GetString());
        Assert.Equal("user", body.Messages[1].Role);
        Assert.Equal("hello", body.Messages[1].Content!.Value.GetString());

        var stored = Assert.Single(context.GetMessages());
        Assert.Equal("user", stored.Role);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Constructor_WithoutSystemPrompt_DoesNotAddSystemMessage(string? systemPrompt)
    {
        var context = new NeuralContext(CreateSettings(), systemPrompt);

        var body = CreateOpenAiBody(context, User("hello"));

        Assert.Equal("hello", Assert.Single(body.Messages).Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_AccumulatesHistoryBetweenRequests()
    {
        var context = new NeuralContext(CreateSettings());

        CreateOpenAiBody(context, User("one"));
        var second = CreateOpenAiBody(context, User("two"));

        Assert.Equal(2, second.Messages.Count);
        Assert.Equal("one", second.Messages[0].Content!.Value.GetString());
        Assert.Equal("two", second.Messages[1].Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_MessageList_AddsAllMessagesInOrder()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(context, User("one"), User("two"), User("three"));

        Assert.Equal(["one", "two", "three"], body.Messages.Select(m => m.Content!.Value.GetString()));
    }

    [Fact]
    public void CreateRequest_ReplacesImagePayloadInHistory_ButKeepsImageInRequest()
    {
        var context = new NeuralContext(CreateSettings());
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatTextPart("look"), new ChatImagePart("image/png", [1, 2, 3])],
        };

        var body = CreateOpenAiBody(context, message);

        var requestContent = body.Messages[0].Content!.Value;
        Assert.Equal(JsonValueKind.Array, requestContent.ValueKind);
        Assert.Contains(
            $"data:image/png;base64,{Convert.ToBase64String(new byte[] { 1, 2, 3 })}",
            requestContent.GetRawText());

        var stored = Assert.Single(context.GetMessages());
        Assert.DoesNotContain(stored.Content!, part => part is ChatImagePart);
        Assert.Equal(
            ["look", NeuralContext.ImagePlaceholder],
            stored.Content!.OfType<ChatTextPart>().Select(part => part.Text));
    }

    [Fact]
    public void CreateRequest_DoesNotResendImagePayloadOnNextTurn()
    {
        var context = new NeuralContext(CreateSettings());
        var message = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = [new ChatImagePart("image/png", [1, 2, 3])],
        };

        CreateOpenAiBody(context, message);
        var second = CreateOpenAiBody(context, User("next"));

        var historyJson = second.Messages[0].Content!.Value.GetRawText();
        Assert.DoesNotContain("base64", historyJson);
        Assert.Contains(NeuralContext.ImagePlaceholder, historyJson);
    }

    [Fact]
    public void CreateRequest_OmitsAssistantMessageWithoutContentAndToolCalls()
    {
        var context = new NeuralContext(CreateSettings());
        context.AddAssistantResponse(new ChatMessage { Role = SetRole.SetAssistant() });

        var body = CreateOpenAiBody(context, User("hi"));

        var sent = Assert.Single(body.Messages);
        Assert.Equal("user", sent.Role);
        Assert.Equal(2, context.GetMessages().Count);
    }

    [Fact]
    public void CreateRequest_NormalizesBlankToolCallArguments()
    {
        var context = new NeuralContext(CreateSettings());
        var assistant = new ChatMessage
        {
            Role = SetRole.SetAssistant(),
            Content = MessageFactory.FromText("calling"),
            ToolCalls =
            [
                new ChatToolCall("c1", "fn", " "),
                new ChatToolCall("c2", "fn2", "{\"x\":1}"),
            ],
        };

        var body = CreateOpenAiBody(context, assistant, Tool("c1", "r1"), Tool("c2", "r2"));

        var calls = body.Messages[0].ToolCalls!;
        Assert.Equal("{}", calls[0].Function.Arguments);
        Assert.Equal("{\"x\":1}", calls[1].Function.Arguments);
    }

    [Fact]
    public void CreateRequest_KeepsAssistantToolCallAndMatchingToolResponse()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(
            context,
            User("question"),
            Assistant(new ChatToolCall("c1", "search", "{\"q\":\"x\"}")),
            Tool("c1", "result"));

        Assert.Equal(["user", "assistant", "tool"], body.Messages.Select(m => m.Role));
        Assert.Equal("c1", body.Messages[2].ToolCallId);
        Assert.Equal("result", body.Messages[2].Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_AppendsPlaceholderForMissingToolResponse()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(
            context,
            Assistant(new ChatToolCall("c1", "search", "{}")),
            User("next"));

        Assert.Equal(["assistant", "tool", "user"], body.Messages.Select(m => m.Role));
        Assert.Equal("c1", body.Messages[1].ToolCallId);
        Assert.Equal(
            MissingToolResponsePlaceholder,
            body.Messages[1].Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_IgnoresUnmatchedDuplicateAndIdlessToolResponses()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(
            context,
            Assistant(
                new ChatToolCall("c1", "a", "{}"),
                new ChatToolCall("c2", "b", "{}")),
            Tool("c1", "r1"),
            Tool("c1", "duplicate"),
            Tool("c9", "unknown"),
            Tool(null, "no id"),
            Tool("c2", "r2"));

        Assert.Equal(["assistant", "tool", "tool"], body.Messages.Select(m => m.Role));
        Assert.Equal("c1", body.Messages[1].ToolCallId);
        Assert.Equal("r1", body.Messages[1].Content!.Value.GetString());
        Assert.Equal("c2", body.Messages[2].ToolCallId);
        Assert.Equal("r2", body.Messages[2].Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_MatchesToolResponsesByIdRegardlessOfOrder()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(
            context,
            Assistant(
                new ChatToolCall("c1", "a", "{}"),
                new ChatToolCall("c2", "b", "{}")),
            Tool("c2", "r2"),
            Tool("c1", "r1"));

        Assert.Equal("r2", body.Messages[1].Content!.Value.GetString());
        Assert.Equal("r1", body.Messages[2].Content!.Value.GetString());
    }

    [Fact]
    public void CreateRequest_SkipsStandaloneToolMessage()
    {
        var context = new NeuralContext(CreateSettings());

        var body = CreateOpenAiBody(context, Tool("c1", "orphan"), User("hi"));

        var sent = Assert.Single(body.Messages);
        Assert.Equal("user", sent.Role);
    }

    [Fact]
    public void Summarized_ReplacesHistoryAndResetsMetaInfo()
    {
        var context = new NeuralContext(CreateSettings());
        context.UpdateContextTokenCount(80);
        Assert.True(context.MetaInfo.IsNeedSummarized);

        var summary = new ChatMessage
        {
            Role = SetRole.SetUser(),
            Content = MessageFactory.FromText("summary"),
        };
        var preserved = User("last");

        context.Summarized(summary, [preserved]);

        Assert.Equal([summary, preserved], context.GetMessages());
        Assert.Equal(0, context.MetaInfo.ContextTokenCount);
        Assert.Equal(0, context.MetaInfo.ContextUsagePercent);
        Assert.False(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void Summarized_WithoutPreservedMessages_LeavesOnlySummary()
    {
        var context = new NeuralContext(CreateSettings());
        var summary = User("summary");

        context.Summarized(summary);

        Assert.Equal([summary], context.GetMessages());
    }

    [Fact]
    public void Summarized_NullArguments_Throw()
    {
        var context = new NeuralContext(CreateSettings());

        Assert.Throws<ArgumentNullException>(() => context.Summarized(null!));
        Assert.Throws<ArgumentNullException>(() => context.Summarized(User("s"), null!));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(10, 0)]
    [InlineData(0, 4)]
    [InlineData(-1, 4)]
    public void GetMessagesToSummarize_AndPreserved_RespectKeepLastMessages(
        int keepLastMessages,
        int expectedSummarizedCount)
    {
        var settings = CreateSettings();
        settings.KeepLastMessages = keepLastMessages;
        var context = new NeuralContext(settings);
        foreach (var message in new[] { User("1"), User("2"), User("3"), User("4") })
            context.AddAssistantResponse(message);

        var toSummarize = context.GetMessagesToSummarize();
        var preserved = context.GetPreservedMessages();

        Assert.Equal(expectedSummarizedCount, toSummarize.Count);
        Assert.Equal(4 - expectedSummarizedCount, preserved.Count);
        Assert.Equal(
            [.. toSummarize, .. preserved],
            context.GetMessages());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GetPreservedMessages_DoesNotSplitToolCallGroup(int keepLastMessages)
    {
        var settings = CreateSettings();
        settings.KeepLastMessages = keepLastMessages;
        var context = new NeuralContext(settings);
        context.AddAssistantResponse(User("question"));
        context.AddAssistantResponse(Assistant(new ChatToolCall("c1", "fn", "{}")));
        context.AddAssistantResponse(Tool("c1", "result"));

        var preserved = context.GetPreservedMessages();

        Assert.Equal(2, preserved.Count);
        Assert.Equal("assistant", preserved[0].Role);
        Assert.Equal("tool", preserved[1].Role);
        Assert.Equal("question", Assert.Single(context.GetMessagesToSummarize()).GetText());
    }

    [Fact]
    public void GetPreservedMessages_KeepZero_PreservesTrailingAssistantToolCall()
    {
        var settings = CreateSettings();
        settings.KeepLastMessages = 0;
        var context = new NeuralContext(settings);
        context.AddAssistantResponse(User("question"));
        var assistant = Assistant(new ChatToolCall("c1", "fn", "{}"));
        context.AddAssistantResponse(assistant);

        var preserved = context.GetPreservedMessages();

        Assert.Equal([assistant], preserved);
        Assert.Equal("question", Assert.Single(context.GetMessagesToSummarize()).GetText());
    }

    [Fact]
    public void GetPreservedMessages_KeepZero_PreservesCompletedTrailingToolGroup()
    {
        var settings = CreateSettings();
        settings.KeepLastMessages = 0;
        var context = new NeuralContext(settings);
        context.AddAssistantResponse(User("question"));
        var assistant = Assistant(new ChatToolCall("c1", "fn", "{}"));
        var tool = Tool("c1", "result");
        context.AddAssistantResponse(assistant);
        context.AddAssistantResponse(tool);

        var preserved = context.GetPreservedMessages();

        Assert.Equal([assistant, tool], preserved);
        Assert.Equal("question", Assert.Single(context.GetMessagesToSummarize()).GetText());
    }

    [Fact]
    public void GetPreservedMessages_KeepZero_IgnoresOrphanTrailingToolMessage()
    {
        var settings = CreateSettings();
        settings.KeepLastMessages = 0;
        var context = new NeuralContext(settings);
        context.AddAssistantResponse(User("question"));
        context.AddAssistantResponse(Tool("c1", "orphan"));

        Assert.Empty(context.GetPreservedMessages());
        Assert.Equal(2, context.GetMessagesToSummarize().Count);
    }

    [Fact]
    public void UpdateContextTokenCount_UpdatesMetaInfo()
    {
        var context = new NeuralContext(CreateSettings());

        context.UpdateContextTokenCount(25);

        Assert.Equal(25, context.MetaInfo.ContextTokenCount);
        Assert.Equal(25d, context.MetaInfo.ContextUsagePercent);
        Assert.False(context.MetaInfo.IsNeedSummarized);

        context.UpdateContextTokenCount(50);

        Assert.Equal(50, context.MetaInfo.ContextTokenCount);
        Assert.Equal(50d, context.MetaInfo.ContextUsagePercent);
        Assert.True(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void UpdateContextTokenCount_Negative_Throws()
    {
        var context = new NeuralContext(CreateSettings());

        Assert.Throws<ArgumentOutOfRangeException>(() => context.UpdateContextTokenCount(-1));
    }

    [Fact]
    public void UpdateContextTokenCount_ZeroMaxContextTokens_ReportsZeroUsage()
    {
        var settings = CreateSettings();
        settings.MaxContextTokens = 0;
        var context = new NeuralContext(settings);

        context.UpdateContextTokenCount(100);

        Assert.Equal(100, context.MetaInfo.ContextTokenCount);
        Assert.Equal(0d, context.MetaInfo.ContextUsagePercent);
        Assert.False(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void SummarizationThresholdReached_RaisedOncePerCrossing_InEventOnlyMode()
    {
        var context = new NeuralContext(CreateSettings());
        var events = new List<ContextMetaInfo>();
        context.SummarizationThresholdReached += events.Add;

        context.UpdateContextTokenCount(40);
        Assert.Empty(events);

        context.UpdateContextTokenCount(60);
        var first = Assert.Single(events);
        Assert.Equal(60, first.ContextTokenCount);
        Assert.Equal(60d, first.ContextUsagePercent);
        Assert.True(first.IsNeedSummarized);

        context.UpdateContextTokenCount(70);
        Assert.Single(events);

        context.UpdateContextTokenCount(10);
        Assert.Single(events);

        context.UpdateContextTokenCount(60);
        Assert.Equal(2, events.Count);
    }

    [Theory]
    [InlineData(SummarizationMode.None)]
    [InlineData(SummarizationMode.Auto)]
    public void SummarizationThresholdReached_NotRaised_OutsideEventOnlyMode(
        SummarizationMode mode)
    {
        var settings = CreateSettings();
        settings.SummarizationMode = mode;
        var context = new NeuralContext(settings);
        var raised = false;
        context.SummarizationThresholdReached += _ => raised = true;

        context.UpdateContextTokenCount(60);

        Assert.False(raised);
        Assert.True(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void ChangeSettings_UpdatesSettingsAndRecomputesMetaInfo()
    {
        var context = new NeuralContext(CreateSettings());
        context.UpdateContextTokenCount(50);
        Assert.True(context.MetaInfo.IsNeedSummarized);

        var newSettings = CreateSettings();
        newSettings.MaxContextTokens = 1000;
        context.ChangeSettings(newSettings);

        Assert.Same(newSettings, context.Settings);
        Assert.Equal(50, context.MetaInfo.ContextTokenCount);
        Assert.Equal(5d, context.MetaInfo.ContextUsagePercent);
        Assert.False(context.MetaInfo.IsNeedSummarized);
    }

    [Fact]
    public void ChangeSettings_Null_Throws()
    {
        var context = new NeuralContext(CreateSettings());

        Assert.Throws<ArgumentNullException>(() => context.ChangeSettings(null!));
    }

    [Fact]
    public void ChangeSettings_CanTriggerThresholdEvent()
    {
        var initialSettings = CreateSettings();
        initialSettings.SummarizedEdge = 0.9f;
        var context = new NeuralContext(initialSettings);
        context.UpdateContextTokenCount(50);
        Assert.False(context.MetaInfo.IsNeedSummarized);
        var events = new List<ContextMetaInfo>();
        context.SummarizationThresholdReached += events.Add;

        var newSettings = CreateSettings();
        newSettings.SummarizedEdge = 0.4f;
        context.ChangeSettings(newSettings);

        var raised = Assert.Single(events);
        Assert.Equal(50, raised.ContextTokenCount);
    }

    [Fact]
    public void GetMessages_ReturnsSnapshot()
    {
        var context = new NeuralContext(CreateSettings());
        context.AddAssistantResponse(User("one"));

        var snapshot = context.GetMessages();
        context.AddAssistantResponse(User("two"));

        Assert.Single(snapshot);
        Assert.Equal(2, context.GetMessages().Count);
    }

    [Fact]
    public void AddAssistantResponse_AndAddToolCallResult_AppendInOrder()
    {
        var context = new NeuralContext(CreateSettings());
        var assistant = Assistant(new ChatToolCall("c1", "fn", "{}"));
        var tool = Tool("c1", "result");

        context.AddAssistantResponse(assistant);
        context.AddToolCallResult(tool);

        Assert.Equal([assistant, tool], context.GetMessages());
    }

    [Fact]
    public void CreateRequest_StreamOverride_DisablesStreamingForSettingsWithStreamEnabled()
    {
        var settings = CreateSettings();
        settings.Stream = true;
        var context = new NeuralContext(settings);

        var request = Assert.IsType<OpenAiChatRequest>(
            context.CreateRequest(User("hi"), stream: false).Body);

        Assert.False(request.Stream);
        Assert.Null(request.StreamOptions);
    }

    [Fact]
    public void CreateRequest_StreamOverride_EnablesStreamingOptionsForSettingsWithStreamDisabled()
    {
        var settings = CreateSettings();
        settings.Stream = false;
        var context = new NeuralContext(settings);

        var request = Assert.IsType<OpenAiChatRequest>(
            context.CreateRequest([User("hi"), User("there")], stream: true).Body);

        Assert.True(request.Stream);
        Assert.Equal(new OpenAiMessage.StreamOptions(true), request.StreamOptions);
    }
}
