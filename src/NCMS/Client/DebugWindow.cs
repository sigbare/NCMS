using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using NCMS.Core.Abstractions;
using NCMS.Core.Models;
using NCMS;
using NCMS.Core.Models.Responce;

namespace NCMS.Client;

public sealed class DebugWindow : IDebugWindow, IDisposable
{
    private readonly Lock _writeLock = new();
    private Process? _debugWindow;
    private StreamWriter? _logWriter;
    private string? _logPath;
    private INeuralClient? _eventClient;
    private Action<NeuralAnswer>? _eventHandler;
    private bool _keepLog;
    private bool _isDispose;

    public void Dispose()
    {
        if (_isDispose)
            return;

        StopCore();
        _isDispose = true;
        GC.SuppressFinalize(this);
    }

    public Task Stop()
    {
        StopCore();
        return Task.CompletedTask;
    }

    public async Task StartAsync(
        INeuralClient neuralClient,
        string? logDirectory = null,
        bool keepLog = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(neuralClient);

        if (_isDispose)
            throw new ObjectDisposedException(nameof(DebugWindow));

        StopCore();
        _keepLog = keepLog;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                await StartWindowsDebug(neuralClient, logDirectory, cancellationToken);
            }
            else if (OperatingSystem.IsLinux())
            {
                await StartLinuxDebug(neuralClient, logDirectory, cancellationToken);
            }
            else
            {
                throw new PlatformNotSupportedException("Unsupported operating system.");
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            StopCore();
        }
    }

    [SupportedOSPlatform("windows")]
    private Task StartWindowsDebug(
        INeuralClient neuralClient,
        string? logDirectory,
        CancellationToken cancellationToken)
        => StartDebugAsync(
            neuralClient,
            StartWindowsConsole,
            logDirectory,
            cancellationToken);

    [SupportedOSPlatform("linux")]
    private Task StartLinuxDebug(
        INeuralClient neuralClient,
        string? logDirectory,
        CancellationToken cancellationToken)
        => StartDebugAsync(
            neuralClient,
            StartLinuxConsole,
            logDirectory,
            cancellationToken);

    private async Task StartDebugAsync(
        INeuralClient neuralClient,
        Func<string, Process> startConsole,
        string? logDirectory,
        CancellationToken cancellationToken)
    {
        var context = neuralClient.Context
            ?? throw new InvalidDataException("Please create context first.");

        var directory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.GetTempPath()
            : logDirectory;
        var logPath = CreateLogFile(directory);

        WriteInitialContext(context);

        var process = startConsole(logPath);
        _debugWindow = process;

        var handler = new Action<NeuralAnswer>(answer => HandleDebugEvent(neuralClient, answer));
        _eventClient = neuralClient;
        _eventHandler = handler;
        neuralClient.DebugEvent += handler;

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        finally
        {
            neuralClient.DebugEvent -= handler;

            if (ReferenceEquals(_eventHandler, handler))
            {
                _eventClient = null;
                _eventHandler = null;
            }
        }
    }

    private string CreateLogFile(string directory)
    {
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, $"NCMS_DEBUG{Guid.NewGuid():N}.log");
        var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);

        _logPath = path;
        _logWriter = new StreamWriter(stream, new UTF8Encoding(false))
        {
            AutoFlush = true,
        };

        return path;
    }

    private static Process StartWindowsConsole(string logPath)
    {
        var escapedPath = logPath.Replace("'", "''");
        var command =
            "$OutputEncoding = [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; " +
            $"Get-Content -LiteralPath '{escapedPath}' -Encoding UTF8 -Wait";

        var startInfo = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoProfile -Command \"{command}\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Normal,
        };

        try
        {
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start the Windows debug console.");
        }
        catch (Win32Exception)
        {
            startInfo.FileName = "pwsh";
            return Process.Start(startInfo)
                ?? throw new InvalidOperationException("Failed to start the Windows debug console.");
        }
    }

    private static Process StartLinuxConsole(string logPath)
    {
        var errors = new List<string>();

        foreach (var (executable, prefixArgs) in GetLinuxTerminalCandidates())
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    CreateNoWindow = false,
                };

                foreach (var arg in prefixArgs)
                    startInfo.ArgumentList.Add(arg);

                startInfo.ArgumentList.Add("tail");
                startInfo.ArgumentList.Add("-n");
                startInfo.ArgumentList.Add("+1");
                startInfo.ArgumentList.Add("-f");
                startInfo.ArgumentList.Add(logPath);

                var process = Process.Start(startInfo);
                if (process is not null)
                    return process;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                errors.Add($"{executable}: {ex.Message}");
            }
        }

        throw new InvalidOperationException(
            "Failed to start a Linux terminal emulator. Tried: " + string.Join("; ", errors));
    }

    private static IEnumerable<(string Executable, string[] PrefixArgs)> GetLinuxTerminalCandidates()
    {
        var desktop =
            $"{Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")} " +
            $"{Environment.GetEnvironmentVariable("DESKTOP_SESSION")}";

        var candidates = new List<(string Executable, string[] PrefixArgs)>
        {
            ("x-terminal-emulator", ["-e"]),
            ("gnome-terminal", ["--"]),
            ("konsole", ["-e"]),
            ("xfce4-terminal", ["-x"]),
            ("alacritty", ["-e"]),
            ("kitty", []),
            ("xterm", ["-e"]),
        };

        if (desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
        {
            candidates.RemoveAll(candidate => candidate.Executable == "konsole");
            candidates.Insert(0, ("konsole", ["-e"]));
        }
        else if (desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase)
                 || desktop.Contains("Unity", StringComparison.OrdinalIgnoreCase)
                 || desktop.Contains("Cinnamon", StringComparison.OrdinalIgnoreCase))
        {
            candidates.RemoveAll(candidate => candidate.Executable == "gnome-terminal");
            candidates.Insert(0, ("gnome-terminal", ["--"]));
        }

        return candidates;
    }

    private void HandleDebugEvent(INeuralClient neuralClient, NeuralAnswer answer)
    {
        var context = neuralClient.Context;
        if (context is null)
            return;

        lock (_writeLock)
        {
            var writer = _logWriter;
            if (writer is null)
                return;

            WriteAnswer(writer, answer);
            WriteContext(writer, context.MetaInfo, context.Settings.MaxContextTokens);
        }
    }

    private void WriteInitialContext(NeuralContext context)
    {
        lock (_writeLock)
        {
            var writer = _logWriter;
            if (writer is null)
                return;

            writer.WriteLine("=== NCMS Debug Window ===");
            writer.WriteLine();
            writer.Write(context.Settings.ToString());
            WriteContext(writer, context.MetaInfo, context.Settings.MaxContextTokens);
            writer.WriteLine();
        }
    }

    private static void WriteAnswer(TextWriter writer, NeuralAnswer answer)
    {
        writer.WriteLine();
        writer.WriteLine("Assistant>");

        if (!string.IsNullOrWhiteSpace(answer.Reasoning))
        {
            writer.WriteLine("[Reasoning]");
            writer.WriteLine(answer.Reasoning);
            writer.WriteLine();
        }

        writer.WriteLine("[Content]");
        writer.WriteLine(string.IsNullOrWhiteSpace(answer.Content) ? "(empty)" : answer.Content);

        if (answer.ToolCalls.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("[Tool calls]");
            foreach (var call in answer.ToolCalls)
                writer.WriteLine($"  {call.Name} (id={call.Id}): {call.ArgumentsOrDefault}");
        }

        writer.WriteLine();
        writer.WriteLine("[Meta]");
        writer.WriteLine($"  Provider: {answer.MetaInfo.Provider?.ToString() ?? "-"}");
        writer.WriteLine($"  Model: {answer.MetaInfo.Model ?? "-"}");
        writer.WriteLine($"  ResponseId: {answer.MetaInfo.ResponseId ?? "-"}");
        writer.WriteLine($"  FinishReason: {answer.MetaInfo.FinishReason ?? "-"}");
        writer.WriteLine($"  Tokens: input={FormatTokens(answer.MetaInfo.InputTokens)}, " +
                         $"output={FormatTokens(answer.MetaInfo.OutputTokens)}, " +
                         $"total={FormatTokens(answer.MetaInfo.TotalTokens)}, " +
                         $"cached={FormatTokens(answer.MetaInfo.CachedInputTokens)}, " +
                         $"reasoning={FormatTokens(answer.MetaInfo.ReasoningTokens)}");
    }

    private static void WriteContext(
        TextWriter writer,
        ContextMetaInfo meta,
        int maxContextTokens)
    {
        writer.WriteLine();
        writer.WriteLine("[Context]");
        writer.WriteLine($"  Tokens: {meta.ContextTokenCount}/{maxContextTokens}");
        writer.WriteLine($"  Usage: {meta.ContextUsagePercent:F2}%");
        writer.WriteLine($"  IsNeedSummarized: {meta.IsNeedSummarized}");
    }

    private static string FormatTokens(int? value) => value?.ToString() ?? "-";

    private void StopCore()
    {
        var client = _eventClient;
        var handler = _eventHandler;
        if (client is not null && handler is not null)
        {
            try
            {
                client.DebugEvent -= handler;
            }
            catch
            {
                // Ignore failures while tearing down an already disposed client.
            }
        }

        _eventClient = null;
        _eventHandler = null;

        var process = _debugWindow;
        _debugWindow = null;
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // The debug console may have been closed by the user.
            }

            process.Dispose();
        }

        lock (_writeLock)
        {
            _logWriter?.Dispose();
            _logWriter = null;
        }

        var logPath = _logPath;
        _logPath = null;
        if (logPath is not null && !_keepLog)
        {
            try
            {
                File.Delete(logPath);
            }
            catch
            {
                // The viewer may still hold the file briefly; the temp file is harmless.
            }
        }
    }
}