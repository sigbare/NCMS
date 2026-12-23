using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;

namespace NCMS.Tests.Core;

public class SettingsTests
{
    [Fact]
    public void ToString_MasksLongApiKey_KeepingLastFourCharacters()
    {
        var settings = TestSettings.Create();
        settings.ApiKey = "sk-secret-9876";

        var text = settings.ToString();

        Assert.Contains("ApiKey: ****9876", text);
        Assert.DoesNotContain("sk-secret", text);
    }

    [Theory]
    [InlineData("", "(empty)")]
    [InlineData("abc", "****")]
    [InlineData("abcd", "****")]
    [InlineData("abcde", "****bcde")]
    public void ToString_MasksShortOrEmptyApiKey(string apiKey, string expected)
    {
        var settings = TestSettings.Create();
        settings.ApiKey = apiKey;

        Assert.Contains($"ApiKey: {expected}", settings.ToString());
    }

    [Fact]
    public void ToString_ContainsConfigurationValues()
    {
        var settings = TestSettings.Create();
        settings.MaxContextTokens = 4096;
        settings.SummarizedEdge = 0.5f;
        settings.Stream = true;

        var text = settings.ToString();

        Assert.Contains("Endpoint: https://api.example.com/chat/completions", text);
        Assert.Contains("Provider: OpenAi", text);
        Assert.Contains("ModelName: test-model", text);
        Assert.Contains("MaxContextTokens: 4096", text);
        Assert.Contains($"SummarizedEdge: {settings.SummarizedEdge}", text);
        Assert.Contains("Stream: True", text);
    }

    [Fact]
    public void ToString_WithoutTools_ReportsNoToolsConfigured()
    {
        var settings = TestSettings.Create();

        Assert.Contains("No tools configured.", settings.ToString());
    }

    [Fact]
    public void ToString_WithTools_OutputsToolDetails()
    {
        var settings = TestSettings.Create();
        settings.Tools =
        [
            new Tool
            {
                Function = new ToolFunction
                {
                    Name = "get_weather",
                    Description = "Returns the current weather",
                },
            },
        ];

        var text = settings.ToString();

        Assert.DoesNotContain("No tools configured.", text);
        Assert.Contains("Name: get_weather", text);
        Assert.Contains("Description: Returns the current weather", text);
    }

    [Theory]
    [InlineData(ThinkingEffort.Low, "low")]
    [InlineData(ThinkingEffort.High, "high")]
    [InlineData(ThinkingEffort.Max, "max")]
    public void ThinkingOptions_EffortValue_MapsEffort(ThinkingEffort effort, string expected)
    {
        var options = new ThinkingOptions { Effort = effort };

        Assert.Equal(expected, options.EffortValue);
    }

    [Fact]
    public void ThinkingOptions_Defaults()
    {
        var options = new ThinkingOptions();

        Assert.False(options.Enabled);
        Assert.Equal(ThinkingEffort.High, options.Effort);
        Assert.Equal("high", options.EffortValue);
        Assert.Equal("Enabled: False, Effort: High", options.ToString());
    }
}
