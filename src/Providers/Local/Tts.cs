using Netor.Saynextor.Providers.Local.Online;

namespace Netor.Saynextor.Providers.Local;

// 晓晓在线朗读：一句一个连接，MP3 分块推入解码器；失败不重试。单句超时沿用原工程 30 秒常量。
internal static class Tts
{
    public const int TimeoutSeconds = 30;

    public static async Task SynthesizeAsync(string text, string rate, Mp3Decoder decoder, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        try
        {
            await using var client = new EdgeTtsClient();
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
