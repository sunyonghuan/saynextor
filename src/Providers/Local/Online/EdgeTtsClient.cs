using System.Net.WebSockets;
using System.Text;

namespace Netor.Saynextor.Providers.Local.Online;

/// <summary>
/// 晓晓在线朗读客户端。沿用 artifacts/XiaoxiaoCSharp 的 WebSocket 协议。
/// 不使用 Azure Speech SDK，也不使用 Python。
/// </summary>
public sealed class EdgeTtsClient : IAsyncDisposable
{
    private const string BaseUrl = "speech.platform.bing.com/consumer/speech/synthesize/readaloud";
    private const string ChromiumFullVersion = "143.0.3650.75";
    private const string ChromiumMajorVersion = "143";
    private const string Voice = "zh-CN-XiaoxiaoNeural";

    private readonly ClientWebSocket _socket = new();
    private readonly string _trustedClientToken;
    private bool _disposed;
    private Task? _connection;
    private int _used;

    // Handshake only: never send text until the first sentence is ready.
    internal Task PrepareAsync(CancellationToken token) => _connection ??= ConnectAsync(token);
    internal void Abort() => _socket.Abort();

    /// <summary>创建客户端。令牌默认使用已验证的消费者朗读令牌。</summary>
    public EdgeTtsClient(string? trustedClientToken = null)
    {
        _trustedClientToken = string.IsNullOrWhiteSpace(trustedClientToken)
            ? EdgeDrm.TrustedClientToken
            : trustedClientToken;
    }

    /// <summary>固定音色。调用方不需要每次指定。</summary>
    public static string DefaultVoice => Voice;

    /// <summary>合成语音，把 MP3 写入目标流。没有音频时抛出异常，不把空流当成成功。</summary>
    public Task SynthesizeAsync(
        string text,
        string voice,
        Stream output,
        string rate = "+0%",
        string volume = "+0%",
        string pitch = "+0Hz",
        CancellationToken cancellationToken = default) =>
        SynthesizeAsync(text, voice, new StreamAudioSink(output), rate, volume, pitch, cancellationToken);

    /// <summary>
    /// 合成语音，每收到一块 MP3 就交给接收器。适合 WebSocket 边收边发。
    /// 没有音频时抛出异常，不把空结果当成成功。
    /// </summary>
    public async Task SynthesizeAsync(
        string text,
        string voice,
        IAudioChunkSink sink,
        string rate = "+0%",
        string volume = "+0%",
        string pitch = "+0Hz",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("待合成文本不能为空。", nameof(text));
        }

        if (string.IsNullOrWhiteSpace(voice))
        {
            throw new ArgumentException("音色不能为空。", nameof(voice));
        }

        var written = 0;
        if (Interlocked.Exchange(ref _used, 1) != 0) throw new InvalidOperationException();
        await PrepareAsync(cancellationToken).WaitAsync(cancellationToken);
        await SendTextAsync(BuildConfigMessage(), cancellationToken);
        await SendTextAsync(BuildSsmlMessage(text, voice, rate, volume, pitch), cancellationToken);
        await ReceiveAudioAsync(
            async (chunk, token) =>
            {
                written += chunk.Length;
                await sink.WriteChunkAsync(chunk, token);
            },
            cancellationToken);

        if (written <= 0)
        {
            throw new InvalidOperationException("在线合成失败：未写入任何音频数据。");
        }
    }

    /// <summary>接收一块已经剥掉头的 MP3。</summary>
    public interface IAudioChunkSink
    {
        /// <summary>写出一块音频。调用方负责按到达顺序转发。</summary>
        Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken);
    }

    private sealed class StreamAudioSink : IAudioChunkSink
    {
        private readonly Stream _output;

        public StreamAudioSink(Stream output)
        {
            ArgumentNullException.ThrowIfNull(output);
            if (!output.CanWrite)
            {
                throw new ArgumentException("输出流不可写。", nameof(output));
            }

            _output = output;
        }

        public Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken) =>
            _output.WriteAsync(chunk, cancellationToken).AsTask();
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_socket.State == WebSocketState.Open)
        {
            throw new InvalidOperationException("在线合成失败：同一个客户端不能重复合成。");
        }

        var gec = EdgeDrm.GenerateSecMsGec(DateTimeOffset.UtcNow);
        var url = $"wss://{BaseUrl}/edge/v1"
                  + $"?TrustedClientToken={Uri.EscapeDataString(_trustedClientToken)}"
                  + $"&ConnectionId={Guid.NewGuid():N}"
                  + $"&Sec-MS-GEC={gec}"
                  + $"&Sec-MS-GEC-Version=2-{ChromiumFullVersion}";

        _socket.Options.SetRequestHeader(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36"
            + $" (KHTML, like Gecko) Chrome/{ChromiumMajorVersion}.0.0.0 Safari/537.36"
            + $" Edg/{ChromiumMajorVersion}.0.0.0");
        _socket.Options.SetRequestHeader("Accept-Encoding", "gzip, deflate, br, zstd");
        _socket.Options.SetRequestHeader("Accept-Language", "en-US,en;q=0.9");
        _socket.Options.SetRequestHeader("Pragma", "no-cache");
        _socket.Options.SetRequestHeader("Cache-Control", "no-cache");
        _socket.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
        _socket.Options.SetRequestHeader("Cookie", $"muid={Guid.NewGuid():N}".ToUpperInvariant() + ";");
        _socket.Options.DangerousDeflateOptions = new WebSocketDeflateOptions
        {
            ClientMaxWindowBits = 15,
            ServerMaxWindowBits = 15,
        };

        try
        {
            await _socket.ConnectAsync(new Uri(url), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException($"在线合成失败：无法连接朗读服务。{exception.Message}", exception);
        }
    }

    private static string BuildConfigMessage()
    {
        const string json =
            "{\"context\":{\"synthesis\":{\"audio\":{"
            + "\"metadataoptions\":{\"sentenceBoundaryEnabled\":\"true\",\"wordBoundaryEnabled\":\"false\"},"
            + "\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}";

        return $"X-Timestamp:{DateToJsString()}\r\n"
               + "Content-Type:application/json; charset=utf-8\r\n"
               + "Path:speech.config\r\n\r\n"
               + json;
    }

    private static string BuildSsmlMessage(string text, string voice, string rate, string volume, string pitch)
    {
        var escaped = System.Security.SecurityElement.Escape(text) ?? text;
        var escapedVoice = System.Security.SecurityElement.Escape(voice) ?? voice;
        var ssml =
            "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='en-US'>"
            + $"<voice name='{escapedVoice}'>"
            + $"<prosody pitch='{pitch}' rate='{rate}' volume='{volume}'>"
            + escaped
            + "</prosody></voice></speak>";

        return $"X-RequestId:{Guid.NewGuid():N}\r\n"
               + "Content-Type:application/ssml+xml\r\n"
               + $"X-Timestamp:{DateToJsString()}Z\r\n"
               + "Path:ssml\r\n\r\n"
               + ssml;
    }

    private async Task SendTextAsync(string payload, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }

    private async Task ReceiveAudioAsync(
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> writeChunk,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        var audioReceived = false;
        string? failure = null;

        while (true)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new InvalidOperationException("在线合成失败：服务端提前关闭连接。");
                }

                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var payload = message.ToArray();
            if (result.MessageType == WebSocketMessageType.Text)
            {
                var path = ReadPath(payload);
                if (path == "turn.end")
                {
                    break;
                }

                if (path is "response")
                {
                    failure ??= ReadFailure(payload);
                    continue;
                }

                if (path is not ("turn.start" or "audio.metadata"))
                {
                    throw new InvalidOperationException($"在线合成失败：未知响应路径 {path}。");
                }
            }
            else
            {
                if (payload.Length < 2)
                {
                    throw new InvalidOperationException("在线合成失败：二进制帧过短。");
                }

                var headerLength = (payload[0] << 8) | payload[1];
                if (headerLength < 0 || 2 + headerLength > payload.Length)
                {
                    throw new InvalidOperationException("在线合成失败：头长度超出帧长度。");
                }

                var headerText = Encoding.UTF8.GetString(payload, 2, headerLength);
                if (!headerText.Contains("Path:audio", StringComparison.Ordinal))
                {
                    continue;
                }

                var audioOffset = 2 + headerLength;
                var audioLength = payload.Length - audioOffset;
                if (audioLength <= 0)
                {
                    continue;
                }

                await writeChunk(payload.AsMemory(audioOffset, audioLength), cancellationToken);
                audioReceived = true;
            }
        }

        if (!audioReceived)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(failure)
                    ? "在线合成失败：未收到任何音频数据。"
                    : $"在线合成失败：{failure}");
        }
    }

    private static string ReadPath(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var headerBlock = headerEnd >= 0 ? text[..headerEnd] : text;
        foreach (var line in headerBlock.Split("\r\n"))
        {
            if (line.StartsWith("Path:", StringComparison.Ordinal))
            {
                return line[5..].Trim();
            }
        }

        return string.Empty;
    }

    private static string? ReadFailure(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        var bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var body = bodyStart >= 0 ? text[(bodyStart + 4)..] : text;
        if (body.Contains("error", StringComparison.OrdinalIgnoreCase)
            || body.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || body.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            var compact = body.Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal)
                .Trim();
            return compact.Length > 180 ? compact[..180] : compact;
        }

        return null;
    }

    private static string DateToJsString() =>
        DateTime.UtcNow.ToString(
            "ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>关闭并释放底层 WebSocket。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token);
            }
            catch (Exception)
            {
                // 关闭失败不影响已经拿到的音频。
            }
        }

        _socket.Dispose();
    }
}
