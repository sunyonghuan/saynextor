using Netor.Saynextor.Providers.Local.Online;

namespace Netor.Saynextor.Providers.Local;

// 晓晓在线朗读：一句一个连接，MP3 分块推入解码器；失败不重试。单句超时沿用原工程 30 秒常量。
internal static class Tts
{
    public const int TimeoutSeconds = 30;

    // One short-lived handshake per turn. A slow tool call must not retain an idle socket.
    internal sealed class FirstConnection : IAsyncDisposable
    {
        private readonly EdgeTtsClient client = new();
        private readonly CancellationTokenSource deadline;
        private readonly Task connecting;
        private readonly CancellationTokenRegistration expiry;
        private int state; // 0 pending, 1 claimed by TTS, 2 discarded

        public FirstConnection(CancellationToken token)
        {
            deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            connecting = client.PrepareAsync(deadline.Token);
            expiry = deadline.Token.Register(Discard);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
        }

        private void Discard()
        {
            if (Interlocked.CompareExchange(ref state, 2, 0) == 0) client.Abort();
        }

        public EdgeTtsClient? Take()
        {
            if (Interlocked.CompareExchange(ref state, 1, 0) != 0) return null;
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            deadline.Cancel();
            expiry.Dispose();
            try { await connecting; } catch (Exception) { /* Observed by synthesis if claimed. */ }
            await client.DisposeAsync();
            deadline.Dispose();
        }
    }

    public static async Task SynthesizeAsync(string text, string rate, Mp3Decoder decoder, CancellationToken token,
        FirstConnection? first = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        try
        {
            await using var client = first?.Take() ?? new EdgeTtsClient();
            using var abort = timeout.Token.Register(client.Abort);
            await client.SynthesizeAsync(text, EdgeTtsClient.DefaultVoice, new Sink(decoder), rate, cancellationToken: timeout.Token);
            decoder.Finish();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            decoder.Abort();
            throw;
        }
        catch (OperationCanceledException)
        {
            decoder.Abort();
            throw new Fault("timeout");
        }
        catch (Fault)
        {
            decoder.Abort();
            throw;
        }
        catch (Exception)
        {
            decoder.Abort();
            throw new Fault("network_error");
        }
    }

    private sealed class Sink(Mp3Decoder decoder) : EdgeTtsClient.IAudioChunkSink
    {
        public Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            decoder.Feed(chunk.Span);
            return Task.CompletedTask;
        }
    }
}
