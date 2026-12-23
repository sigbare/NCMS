using NCMS.Client;
using NCMS.Core.Abstractions;
using NCMS.Core.Models;
using NCMS.Core.Models.Chat;
using NCMS.Core.Models.Responce;

namespace NCMS.Tests.Client;

public class DebugWindowTests
{
    [Fact]
    public async Task StartAsync_NullClient_Throws()
    {
        using var window = new DebugWindow();

        await Assert.ThrowsAsync<ArgumentNullException>(() => window.StartAsync(null!));
    }

    [Fact]
    public async Task StartAsync_Disposed_Throws()
    {
        var window = new DebugWindow();
        window.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => window.StartAsync(new StubNeuralClient()));
    }

    [Fact]
    public async Task StartAsync_WithoutContext_Throws()
    {
        using var window = new DebugWindow();

        await Assert.ThrowsAsync<InvalidDataException>(
            () => window.StartAsync(new StubNeuralClient()));
    }

    [Fact]
    public async Task Stop_WhenNotStarted_Completes()
    {
        using var window = new DebugWindow();

        await window.Stop();
        await window.Stop();
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        var window = new DebugWindow();

        window.Dispose();
        window.Dispose();
    }

    private sealed class StubNeuralClient : INeuralClient
    {
        public NeuralContext? Context { get; set; }
        public bool IsDebugMode => false;
        public event Action<NeuralAnswer>? DebugEvent;

        public INeuralClient CreateNewContext(
            Settings settings,
            HttpClient client,
            string? systemPrompt = null) => this;

        public void ClearContext(bool clearSystemPrompt, string? newSystemPrompt)
        {
        }

        public Task<NeuralAnswer> SendAsync(
            List<ChatMessage> messages,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<NeuralAnswer> SendAsync(
            ChatMessage message,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<StreamPart> StreamAsync(
            List<ChatMessage> messages,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<StreamPart> StreamAsync(
            ChatMessage message,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public bool TrySubscribeSummarizationThreshold(
            Action<ContextMetaInfo> action,
            out string error)
        {
            error = "";
            return true;
        }

        public void RaiseDebugEvent(NeuralAnswer answer) => DebugEvent?.Invoke(answer);

        public void Dispose()
        {
        }
    }
}
