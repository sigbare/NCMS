namespace NCMS.Core.Abstractions;

public interface IDebugWindow
{
    Task StartAsync(
        INeuralClient neuralClient,
        string? logDirectory = null,
        bool keepLog = false,
        CancellationToken cancellationToken = default);
    Task Stop();
}