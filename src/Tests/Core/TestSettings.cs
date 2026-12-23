using NCMS.Core.Models;
using NCMS.Core.Models.Enums;

namespace NCMS.Tests.Core;

internal static class TestSettings
{
    public static Settings Create() => new()
    {
        Endpoint = "https://api.example.com/chat/completions",
        Provider = ApiType.OpenAi,
        ApiKey = "test-api-key",
        ModelName = "test-model",
    };
}
