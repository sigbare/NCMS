using NCMS.Core.Models.Enums;
using NCMS.Core.Models.Request;
using NCMS.Core.Tools;
using NCMS.Tests.Core;

namespace Tests.Core;

public class JsonRequestFactoryTests
{
    private static readonly List<NCMS.Core.Models.Chat.ChatMessage> Messages =
    [
        new() { Role = SetRole.SetUser(), Content = MessageFactory.FromText("hi") },
    ];

    [Fact]
    public void Create_OpenAi_BuildsBearerRequest()
    {
        var settings = TestSettings.Create();

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.Equal(ApiType.OpenAi, request.Provider);
        Assert.Equal(new Uri("https://api.example.com/chat/completions"), request.Uri);
        Assert.Equal("Bearer test-api-key", request.Headers["Authorization"]);
        var body = Assert.IsType<OpenAiChatRequest>(request.Body);
        Assert.Equal("test-model", body.Model);
    }

    [Fact]
    public void Create_Anthropic_AddsAnthropicHeaders()
    {
        var settings = TestSettings.Create();
        settings.Provider = ApiType.Anthropic;

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.Equal(ApiType.Anthropic, request.Provider);
        Assert.Equal(AnthropicMessagesRequest.ApiVersion, request.Headers["anthropic-version"]);
        Assert.Equal("test-api-key", request.Headers["x-api-key"]);
        Assert.False(request.Headers.ContainsKey("Authorization"));
        Assert.IsType<AnthropicMessagesRequest>(request.Body);
    }

    [Fact]
    public void Create_Anthropic_WithoutApiKey_KeepsVersionHeaderOnly()
    {
        var settings = TestSettings.Create();
        settings.Provider = ApiType.Anthropic;
        settings.ApiKey = "   ";

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.True(request.Headers.ContainsKey("anthropic-version"));
        Assert.False(request.Headers.ContainsKey("x-api-key"));
    }

    [Fact]
    public void Create_LlamaCpp_BuildsLlamaRequest()
    {
        var settings = TestSettings.Create();
        settings.Provider = ApiType.LlamaCpp;
        settings.Thinking.Enabled = true;

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.Equal(ApiType.LlamaCpp, request.Provider);
        Assert.Equal("Bearer test-api-key", request.Headers["Authorization"]);
        var body = Assert.IsType<LlamaChatRequest>(request.Body);
        Assert.True(body.ChatTemplateKwargs!["enable_thinking"]);
    }

    [Fact]
    public void Create_EmptyApiKey_DoesNotAddAuthorizationHeader()
    {
        var settings = TestSettings.Create();
        settings.ApiKey = "";

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.False(request.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public void Create_TrimsEndpoint()
    {
        var settings = TestSettings.Create();
        settings.Endpoint = "  https://api.example.com/chat/completions  ";

        var request = JsonRequestFactory.Create(settings, Messages);

        Assert.Equal(new Uri("https://api.example.com/chat/completions"), request.Uri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/relative/path")]
    [InlineData("ftp://api.example.com/chat")]
    public void Create_InvalidEndpoint_Throws(string? endpoint)
    {
        var settings = TestSettings.Create();
        settings.Endpoint = endpoint!;

        Assert.Throws<InvalidOperationException>(
            () => JsonRequestFactory.Create(settings, Messages));
    }

    [Fact]
    public void Create_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(
            () => JsonRequestFactory.Create(null!, Messages));
        Assert.Throws<ArgumentNullException>(
            () => JsonRequestFactory.Create(TestSettings.Create(), null!));
    }

    [Theory]
    [InlineData(ApiType.OpenAi, false, true)]
    [InlineData(ApiType.LlamaCpp, false, true)]
    [InlineData(ApiType.Anthropic, false, true)]
    [InlineData(ApiType.OpenAi, true, false)]
    [InlineData(ApiType.LlamaCpp, true, false)]
    [InlineData(ApiType.Anthropic, true, false)]
    public void Create_StreamOverride_OverridesSettingsStreamFlag(
        ApiType provider,
        bool settingsStream,
        bool expectedStream)
    {
        var settings = TestSettings.Create();
        settings.Provider = provider;
        settings.Stream = settingsStream;

        var request = JsonRequestFactory.Create(settings, Messages, stream: expectedStream);

        var actualStream = request.Body switch
        {
            OpenAiChatRequest openAi => openAi.Stream,
            AnthropicMessagesRequest anthropic => anthropic.Stream,
            _ => throw new InvalidOperationException("Unexpected request body type."),
        };
        Assert.Equal(expectedStream, actualStream);
    }

    [Fact]
    public void Create_UnsupportedProvider_Throws()
    {
        var settings = TestSettings.Create();
        settings.Provider = (ApiType)42;

        Assert.Throws<NotSupportedException>(
            () => JsonRequestFactory.Create(settings, Messages));
    }
}
