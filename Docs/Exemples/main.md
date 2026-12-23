# Base exemple

exemple used debug window

## STREAM

```cs
using NCMS.Client.Services;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Tools;

Console.OutputEncoding = System.Text.Encoding.UTF8;


//Create settings for AI
var settings = new Settings
{
    Endpoint = "https://api.deepseek.com/chat/completions",
    Provider = ApiType.OpenAi,
    ModelName = "deepseek-flash",
    ApiKey = "YOUR API KEY",
    Stream = true,
    Thinking = new ThinkingOptions { Enabled = true },
    MaxContextTokens = 1000,
    SummarizationMode = SummarizationMode.EventOnly
};

//Create new Neural context with settings
using var client = new NeuralClient(isDebugMode: true)
    .CreateNewContext(settings, new HttpClient(), "YOUR SYSTEM PROMPT");

// create debug window
using var debugWindow = new DebugWindow();
using var debugCancellation = new CancellationTokenSource();

// run debug window
var debugTask = debugWindow.StartAsync(
    client,
    cancellationToken: debugCancellation.Token);

// subscribe on event for summarization context (Just push info to console)
if (!client.TrySubscribeSummarizationThreshold(meta =>
{
    Console.WriteLine(
        $"[!] Summarization threshold reached: {meta.ContextUsagePercent:F1}% " +
        $"({meta.ContextTokenCount} tokens)");
}, out var error))
{
    Console.WriteLine("Error");
    Console.ReadLine();
    debugCancellation.Cancel();
}
else
{
    Console.WriteLine("Enter a message (exit — quit):");

    try
    {
        // Start neural cycle
        while (true)
        {
            Console.Write("You> ");
            var message = Console.ReadLine();

            if (message is null)
                break;

            if (string.IsNullOrWhiteSpace(message))
                continue;

            if (message.Equals("exit", StringComparison.OrdinalIgnoreCase)
                || message.Equals("quit", StringComparison.OrdinalIgnoreCase))
                break;

            try
            {
                // parse stream for console output
                bool reasoning = true;
                bool content = true;
                await foreach (var part in client.StreamAsync(new ChatMessage()
                {
                    Role = SetRole.SetUser(),
                    Content = MessageFactory.FromText(message)
                }))
                {

                    if (part.Type == StreamPartType.Reasoning)
                    {
                        if (reasoning)
                        {
                            Console.WriteLine();
                            reasoning = false;
                        }
                        Console.Write(part.Text);
                    }

                    if (part.Type == StreamPartType.Content)
                    {

                        if (content)
                        {
                            Console.WriteLine();
                            content = false;
                        }
                        Console.Write(part.Text);

                    }
                }


                Console.WriteLine();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error: {ex.Message}");
            }
        }
    }
    finally
    {
        debugCancellation.Cancel();
        await debugTask;
    }

}
```

## NOT STREAM

```cs
using NCMS.Client.Services;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Enums;
using NCMS.Core.Tools;
using NCMS.DebugWindow;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var settings = new Settings
{
    Endpoint = "https://api.deepseek.com/chat/completions",
    Provider = ApiType.OpenAi,
    ModelName = "deepseek-flash",
    ApiKey = "YOUR API KEY",
    Stream = false,
    Thinking = new ThinkingOptions { Enabled = true },
    MaxContextTokens = 1000,
    SummarizationMode = SummarizationMode.EventOnly
};

using var client = new NeuralClient(isDebugMode: true)
    .CreateNewContext(settings, new HttpClient(), "YOUR SYSTEM PROMPT");

using var debugWindow = new DebugWindow();
using var debugCancellation = new CancellationTokenSource();

var debugTask = debugWindow.StartAsync(
    client,
    cancellationToken: debugCancellation.Token);

Console.WriteLine(client.IsDebugMode);

if (!client.TrySubscribeSummarizationThreshold(meta =>
{
    Console.WriteLine(
        $"[!] Summarization threshold reached: {meta.ContextUsagePercent:F1}% " +
        $"({meta.ContextTokenCount} tokens)");
}, out var error))
{
    Console.WriteLine("Eror");
    Console.ReadLine();
    debugCancellation.Cancel();
}
else
{
    Console.WriteLine("Enter a message (exit — quit):");

    try
    {
        while (true)
        {
            Console.Write("You> ");
            var message = Console.ReadLine();

            if (message is null)
                break;

            if (string.IsNullOrWhiteSpace(message))
                continue;

            if (message.Equals("exit", StringComparison.OrdinalIgnoreCase)
                || message.Equals("quit", StringComparison.OrdinalIgnoreCase)
                || message.Equals("выход", StringComparison.OrdinalIgnoreCase))
                break;

            try
            {
                var answer = await client.SendAsync(new ChatMessage
                {
                    Role = SetRole.SetUser(),
                    Content = MessageFactory.FromText(message)
                });

                Console.WriteLine();
                Console.WriteLine("Assistant>");
                Console.WriteLine(string.IsNullOrWhiteSpace(answer.Content) ? "(empty)" : answer.Content);
                Console.WriteLine();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error: {ex.Message}");
            }
        }
    }
    finally
    {
        debugCancellation.Cancel();
        await debugTask;
    }

}

```
