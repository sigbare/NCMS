using System.Text.Json;
using System.Text.Json.Serialization;
using MsHarness.Core.Models.LlmModels.Requests.Anthropic;
using NCMS.Core.Models.Request;

namespace NCMS.Core.Tools;


[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(AnthropicMessagesRequest))]
[JsonSerializable(typeof(OpenAiChatRequest))]
[JsonSerializable(typeof(LlamaChatRequest))]
[JsonSerializable(typeof(AnthropicTextBlock))]
[JsonSerializable(typeof(AnthropicThinkingBlock))]
[JsonSerializable(typeof(AnthropicImageBlock))]
[JsonSerializable(typeof(AnthropicImageSource))]
[JsonSerializable(typeof(AnthropicToolUseBlock))]
[JsonSerializable(typeof(AnthropicToolResultBlock))]
[JsonSerializable(typeof(OpenAiTextPart))]
[JsonSerializable(typeof(OpenAiImagePart))]
[JsonSerializable(typeof(OpenAiImageUrl))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<JsonElement>))]
public partial class JsonContext : JsonSerializerContext{}