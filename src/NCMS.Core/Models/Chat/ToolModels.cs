using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NCMS.Core.Models.Chat;

public sealed class Tool
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "function";

    [JsonPropertyName("function")]
    public ToolFunction Function { get; init; } = new();

    public override string ToString()
    {
        var str = new StringBuilder();
        str.AppendLine(new string('-', 25));
        str.AppendLine($"Type: {Type}");
        str.AppendLine($"Function: {Function.ToString()}");
        str.AppendLine(new string('-', 25));

        return str.ToString();
    }
}

public sealed class ToolFunction
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    [JsonPropertyName("parameters")]
    public JsonElement Parameters { get; init; }

    [JsonPropertyName("strict")]
    public bool Strict { get; init; } = true;

    public override string ToString() =>
        $"Name: {Name}, Description: {Description}, Parameters: {Parameters}, Strict: {Strict}";
}