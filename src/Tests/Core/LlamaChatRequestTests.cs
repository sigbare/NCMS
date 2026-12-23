using System.Text.Json;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;

namespace NCMS.Tests.Core;

public class LlamaChatRequestTests
{
    private static ChatMessage User(string text) => new()
    {
        Role = SetRole.SetUser(),
        Content = MessageFactory.FromText(text),
    };

    private static string Serialize(LlamaChatRequest request) =>
        JsonSerializer.Serialize(request, JsonContext.Default.LlamaChatRequest);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Create_MapsThinkingToChatTemplateKwargs(bool enabled)
    {
        var settings = TestSettings.Create();
        settings.Provider = ApiType.LlamaCpp;
        settings.Thinking.Enabled = enabled;

        var request = LlamaChatRequest.Create(settings, [User("hi")]);

        Assert.Equal(enabled, Assert.Single(request.ChatTemplateKwargs!).Value);
        Assert.True(request.ChatTemplateKwargs!.ContainsKey("enable_thinking"));
    }

    [Fact]
    public void Create_MapsOpenAiCompatibleFields()
    {
        var settings = TestSettings.Create();
        settings.MaxTokens = 512;
        settings.Stream = true;

        var request = LlamaChatRequest.Create(settings, [User("hi")]);

        Assert.Equal("test-model", request.Model);
        Assert.Equal(512, request.MaxTokens);
        Assert.True(request.Stream);
        Assert.Equal(new OpenAiMessage.StreamOptions(true), request.StreamOptions);
        Assert.Equal("hi", request.Messages[0].Content!.Value.GetString());
    }

    [Fact]
    public void Serialize_ContainsChatTemplateKwargs_AndOmitsOpenAiThinkingFields()
    {
        var settings = TestSettings.Create();
        settings.Thinking.Enabled = true;

        using var document = JsonDocument.Parse(
            Serialize(LlamaChatRequest.Create(settings, [User("hi")])));
        var root = document.RootElement;

        Assert.True(
            root.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.False(root.TryGetProperty("reasoning_effort", out _));
    }
}
