# NCMS.Core.Models Settings

`Settings` is the root configuration class of a neural context. It describes the provider connection, sampling parameters, context summarization, reasoning, and available tools.

## Settings overview

Flat overview of every setting property across all settings classes.

| property | class | type | required | default value | description |
| --- | --- | --- | --- | --- | --- |
| `Endpoint` | [Settings](#settings) | string | yes | - | Full request URL, for example `https://api.deepseek.com/chat/completions`. |
| `Provider` | [Settings](#settings) | `ApiType` | yes | - | Provider API format: `LlamaCpp`, `OpenAi` or `Anthropic`. |
| `ApiKey` | [Settings](#settings) | string | yes | `""` | Provider API key. Must be specified in the initializer; may be empty for a local LLM. |
| `ModelName` | [Settings](#settings) | string | yes | - | Model name supported by the provider. |
| `Temperature` | [Settings](#settings) | double | no | `0.7` | Sampling temperature; higher values make output more random. |
| `Top_P` | [Settings](#settings) | double | no | `0.9` | Nucleus sampling probability cutoff. |
| `MaxTokens` | [Settings](#settings) | int | no | `4096` | Maximum number of tokens generated in a response. |
| `MaxContextTokens` | [Settings](#settings) | int | no | `128000` | Context window size in tokens; used to calculate context usage. |
| `SummarizedEdge` | [Settings](#settings) | float | no | `0.85` | Context usage ratio at which summarization is required. [Details](#context-summarization) |
| `SummarizationMode` | [Settings](#settings) | `SummarizationMode` | no | `EventOnly` | Client behavior when the threshold is reached. [Details](#context-summarization) |
| `KeepLastMessages` | [Settings](#settings) | int | no | `1` | Number of newest messages kept untouched by summarization. [Details](#context-summarization) |
| `SummaryMessagePrefix` | [Settings](#settings) | string | no | `"Summary of the previous conversation:\n\n"` | Text prepended to the summary stored in the context. [Details](#context-summarization) |
| `SummarizationPrompt` | [Settings](#settings) | string | no | see [details](#context-summarization) | System prompt used when the model summarizes the context. |
| `Thinking` | [Settings](#settings) | [ThinkingOptions](#thinkingoptions) | no | `new ThinkingOptions()` | Reasoning/thinking configuration. [Details](#thinking-options) |
| `Tools` | [Settings](#settings) | `IReadOnlyList<Tool>?` | no | `null` | Tools exposed to the model. [Details](#tools) |
| `Enabled` | [ThinkingOptions](#thinkingoptions) | bool | no | `false` | Enables thinking/reasoning for the request. [Details](#thinking-options) |
| `Effort` | [ThinkingOptions](#thinkingoptions) | `ThinkingEffort` | no | `High` | Reasoning effort: `Low`, `High` or `Max`. [Details](#thinking-options) |
| `EffortValue` | [ThinkingOptions](#thinkingoptions) | string (get-only) | - | `"high"` | Lowercase string representation of `Effort`. |
| `Type` | [Tool](#tool) | string | no | `"function"` | Tool type; informational, request builders always send function tools. |
| `Function` | [Tool](#tool) | [ToolFunction](#toolfunction) | no | `new ToolFunction()` | Tool function definition. |
| `Name` | [ToolFunction](#toolfunction) | string | no | `""` | Function name exposed to the model. |
| `Description` | [ToolFunction](#toolfunction) | string | no | `""` | Function description that helps the model choose the tool. |
| `Parameters` | [ToolFunction](#toolfunction) | `JsonElement` | no | `default` | JSON Schema describing the function arguments. |
| `Strict` | [ToolFunction](#toolfunction) | bool | no | `true` | Enables strict JSON Schema validation of arguments. |

## Details

### Context summarization

After each response the client updates the context token count with the provider-reported total tokens (when available). Context usage is calculated as:

```text
usage = contextTokenCount / MaxContextTokens
```

When `usage >= SummarizedEdge`, `NeuralContext.MetaInfo.IsNeedSummarized` becomes `true`. If `MaxContextTokens <= 0`, usage is always `0`.

`SummarizationMode` controls what happens next:

| value | behavior |
| --- | --- |
| `None` | Do nothing when the threshold is reached. |
| `EventOnly` | Raise `NeuralContext.SummarizationThresholdReached` once when the threshold is crossed. Subscribe with `INeuralClient.TrySubscribeSummarizationThreshold` or the context event and decide what to do. |
| `Auto` | After `SendAsync` / `StreamAsync` completes and the threshold is reached, automatically ask the model to summarize the context. |

With `Auto`:

* Messages outside the last `KeepLastMessages` are sent to the model for summarization. The summarization request reuses the same connection settings (`Endpoint`, `Provider`, `ApiKey`, `ModelName`, sampling and token limits), is always non-streaming, and sends no tools.
* The model receives `SummarizationPrompt` as the system prompt. Default value:

  ```text
  You compress conversation history so it can be continued. Preserve key facts, agreements, decisions, open questions, names, paths, commands, and tool call results. Return only the summary text.
  ```

* The summary is stored in the context as a user message: `SummaryMessagePrefix` followed by the summary text.
* A tool call group is never split: preserved tool responses keep their preceding assistant tool call message. Even with `KeepLastMessages = 0`, a trailing in-flight tool call group is preserved.
* If summarization fails, the original context is kept and the received answer is still returned.

### Thinking options

`Thinking` contains:

| property | type | default | description |
| --- | --- | --- | --- |
| `Enabled` | bool | `false` | Enables reasoning/thinking. |
| `Effort` | `ThinkingEffort` | `ThinkingEffort.High` | Reasoning effort: `Low`, `High` or `Max`. |
| `EffortValue` | string | `"high"` | Read-only mapping of `Effort` to `"low"`, `"high"` or `"max"`. |

Provider mapping:

* **OpenAI**: sends a thinking toggle (`enabled` / `disabled`) and, when enabled, `reasoning_effort` set to `EffortValue`.
* **Anthropic**: when enabled and `MaxTokens > 1025`, sets the thinking token budget: `Low` = `MaxTokens / 4`, `High` = `MaxTokens / 2`, `Max` = `MaxTokens - 1`. The budget is clamped to `[1024, MaxTokens - 1]`.
* **LlamaCpp**: passes `chat_template_kwargs.enable_thinking = Enabled`.

### Tools

`Tools` is an optional list of function tools exposed to the model. `null` or an empty list means no tools are sent.

* `Type` defaults to `"function"`. It is informational: OpenAI-compatible and Anthropic request builders always send tools as function tools and do not use this value.
* `Function.Name` and `Function.Description` identify the tool for the model.
* `Function.Parameters` is a JSON Schema element describing arguments. If it is not a JSON object, boolean, or `false`, the request builders replace it with `{"type":"object"}`.
* `Function.Strict` enables strict schema validation (sent by OpenAI-compatible providers; Anthropic ignores it).
* When `SummarizationMode` is `Auto`, tools are not sent with the summarization request.

## Classes

### Settings

Root class with the complete configuration of a neural context.

| property | type | required | default value | description |
| --- | --- | --- | --- | --- |
| `Endpoint` | string | yes | - | Full request URL, for example `https://api.deepseek.com/chat/completions`. |
| `Provider` | `ApiType` | yes | - | Provider API format: `LlamaCpp`, `OpenAi` or `Anthropic`. |
| `ApiKey` | string | yes | `""` | Provider API key. Must be set in the initializer; may be empty for a local LLM. |
| `ModelName` | string | yes | - | Model name supported by the provider. |
| `Temperature` | double | no | `0.7` | Sampling temperature. |
| `Top_P` | double | no | `0.9` | Nucleus sampling probability cutoff. |
| `MaxTokens` | int | no | `4096` | Maximum number of tokens generated in a response. |
| `MaxContextTokens` | int | no | `128000` | Context window size used to calculate usage. |
| `SummarizedEdge` | float | no | `0.85` | Usage ratio threshold; [details](#context-summarization). |
| `SummarizationMode` | `SummarizationMode` | no | `EventOnly` | Summarization behavior; [details](#context-summarization). |
| `KeepLastMessages` | int | no | `1` | Newest messages kept untouched; [details](#context-summarization). |
| `SummaryMessagePrefix` | string | no | `"Summary of the previous conversation:\n\n"` | Prefix of the stored summary; [details](#context-summarization). |
| `SummarizationPrompt` | string | no | see [details](#context-summarization) | System prompt for summarization. |
| `Stream` | bool | no | `false` | Stream flag for request builders; [details](#stream-flag). |
| `Thinking` | `ThinkingOptions` | no | `new ThinkingOptions()` | Thinking configuration; [details](#thinking-options). |
| `Tools` | `IReadOnlyList<Tool>?` | no | `null` | Available tools; [details](#tools). |

`ToString()` prints the settings with the API key masked: `(empty)` for an empty key, `****` for keys of 4 characters or fewer, otherwise `****` followed by the last 4 characters.

### ThinkingOptions

| property | type | default value | description |
| --- | --- | --- | --- |
| `Enabled` | bool | `false` | Enables reasoning/thinking. |
| `Effort` | `ThinkingEffort` | `ThinkingEffort.High` | Reasoning effort: `Low`, `High` or `Max`. |
| `EffortValue` | string (get-only) | `"high"` | `Effort` mapped to `"low"`, `"high"` or `"max"`. |

### Tool

| property | type | default value | description |
| --- | --- | --- | --- |
| `Type` | string | `"function"` | Tool type; informational, request builders always send function tools. |
| `Function` | `ToolFunction` | `new ToolFunction()` | Function definition. |

### ToolFunction

| property | type | default value | description |
| --- | --- | --- | --- |
| `Name` | string | `""` | Function name exposed to the model. |
| `Description` | string | `""` | Function description for the model. |
| `Parameters` | `JsonElement` | `default` | JSON Schema of the function arguments. |
| `Strict` | bool | `true` | Enables strict schema validation. |

Properties of `Tool` and `ToolFunction` are `init`-only and can be set only in an object initializer.

## Examples

### Full settings (all fields)

```csharp
using System.Text.Json;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;

var settings = new Settings
{
    Endpoint = "https://api.deepseek.com/chat/completions",
    Provider = ApiType.OpenAi,
    ApiKey = "YOUR API KEY",
    ModelName = "deepseek-chat",
    Temperature = 0.7,
    Top_P = 0.9,
    MaxTokens = 4096,
    MaxContextTokens = 128_000,
    SummarizedEdge = 0.85f,
    SummarizationMode = SummarizationMode.Auto,
    KeepLastMessages = 1,
    SummaryMessagePrefix = "Summary of the previous conversation:\n\n",
    SummarizationPrompt =
        "You compress conversation history so it can be continued. Preserve key facts, " +
        "agreements, decisions, open questions, names, paths, commands, and tool call " +
        "results. Return only the summary text.",
    Stream = false,
    Thinking = new ThinkingOptions
    {
        Enabled = true,
        Effort = ThinkingEffort.High,
    },
    Tools =
    [
        new Tool
        {
            Type = "function",
            Function = new ToolFunction
            {
                Name = "get_weather",
                Description = "Returns the current weather for a city.",
                Parameters = JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        city = new
                        {
                            type = "string",
                            description = "City name",
                        },
                    },
                    required = new[] { "city" },
                    additionalProperties = false,
                }),
                Strict = true,
            },
        },
    ],
};
```

### Minimal settings (required fields only)

Only `Endpoint`, `Provider`, `ApiKey` and `ModelName` are required. All other properties use defaults.

```csharp
using NCMS.Core.Models;
using NCMS.Core.Models.Enums;

var settings = new Settings
{
    Endpoint = "http://localhost:8080/v1/chat/completions",
    Provider = ApiType.LlamaCpp,
    ApiKey = "",
    ModelName = "local-model",
};
```

For a remote provider, set `Endpoint`, `Provider` and `ApiKey` to its values, for example:

```csharp
var settings = new Settings
{
    Endpoint = "https://api.deepseek.com/chat/completions",
    Provider = ApiType.OpenAi,
    ApiKey = "YOUR API KEY",
    ModelName = "deepseek-chat",
};
```
