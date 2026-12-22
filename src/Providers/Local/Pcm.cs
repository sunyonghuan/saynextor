using NLayer;

namespace Netor.Saynextor.Providers.Local;

// MP3 → PCM：TTS 分块推入，阻塞流供 NLayer 拉取，输出 24 kHz 单声道 S16LE。
internal sealed class Mp3Pcm : Stream
{
    private readonly object gate = new();
    private readonly MemoryStream inner = new();
    private long pos;
    private bool completed;

    public void Append(ReadOnlySpan<byte> chunk)
    {
        lock (gate)
        {
            inner.Write(chunk);
            Monitor.PulseAll(gate);
        }
    }

    public void Complete()
    {
        lock (gate)
        {
            completed = true;
            Monitor.PulseAll(gate);
        }
    }

    public void Abort()
    {
        lock (gate)
        {
            completed = true;
            inner.SetLength(0);
            pos = 0;
            Monitor.PulseAll(gate);
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length { get { lock (gate) return inner.Length; } }

    public override long Position
    {
        get { lock (gate) return pos; }
        set { lock (gate) pos = value; }
    }

    public override void Flush() { }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (gate)
        {
            while (pos >= inner.Length && !completed) Monitor.Wait(gate, 100);
            int available = (int)(inner.Length - pos);
            if (available <= 0) return 0;
            int n = Math.Min(count, available);
            Array.Copy(inner.GetBuffer(), pos, buffer, offset, n);
            pos += n;
            return n;
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (gate)
        {
            long target = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => pos + offset,
                _ => inner.Length + offset
            };
            if (target < 0) throw new IOException();
            pos = target;
            return pos;
        }
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

// 解码在独立任务中执行：NLayer 的 MpegFile 构造即会拉取流，因此不能在调用者线程上构造。
// ReadSamples(float[]) counts samples, not bytes. Convert once to signed PCM16.
internal sealed class Mp3Decoder : IDisposable
{
    public const int Rate = 24000;
    private const int FrameSamples = 576;
    private const int ChunkSamples = FrameSamples * 2;

    private readonly Mp3Pcm input = new();
    private readonly Channel<short[]> output = Channel.CreateBounded<short[]>(8);
    private readonly Task decode;

    public Mp3Decoder()
    {
        decode = Task.Run(Decode);
    }

    public void Feed(ReadOnlySpan<byte> mp3) => input.Append(mp3);
    public void Finish() => input.Complete();

    public void Abort()
    {
        input.Abort();
        output.Writer.TryComplete();
    }

    private void Decode()
    {
        try
        {
            using var file = new MpegFile(input);
            if (file.SampleRate != Rate || file.Channels != 1) throw new InvalidDataException();
            var buffer = new float[ChunkSamples];
            while (true)
            {
                int count = file.ReadSamples(buffer, 0, buffer.Length);
                if (count <= 0) break;
                var chunk = new short[count];
                for (int i = 0; i < count; i++)
                    chunk[i] = (short)Math.Clamp(MathF.Round(buffer[i] * 32768f), short.MinValue, short.MaxValue);
                output.Writer.WriteAsync(chunk).AsTask().Wait();
            }
        }
        catch (Exception)
        {
            // 取消或流损坏：结束输出。
        }
        finally
        {
            output.Writer.TryComplete();
        }
    }

    public IAsyncEnumerable<short[]> ReadAllAsync(CancellationToken token) => output.Reader.ReadAllAsync(token);

    public void Dispose()
    {
        input.Abort();
        output.Writer.TryComplete();
        try { decode.Wait(TimeSpan.FromSeconds(2)); } catch (Exception) { }
    }
}

// 24 kHz → 输出设备采样率的线性插值重采样。
// 保留上一次的末尾样本与未消费的输入缓冲：调用方输出缓冲区不足时，剩余样本留待下次输出。
internal sealed class Resampler(int sourceRate, int targetRate)
{
    private readonly List<short> buffer = [];
    private double phase;
    private short last;

    public int Convert(ReadOnlySpan<short> input, Span<short> output)
    {
        if (sourceRate == targetRate)
        {
            int n = Math.Min(input.Length, output.Length);
            input[..n].CopyTo(output);
            return n;
        }
        double step = (double)sourceRate / targetRate;
        buffer.AddRange(input);
        int written = 0;
        while (written < output.Length && phase < buffer.Count)
        {
            int index = (int)phase;
            double fraction = phase - index;
            double a = index == 0 ? last : buffer[index - 1];
            double b = buffer[index];
            double value = a + (b - a) * fraction;
            output[written++] = (short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue);
            phase += step;
        }
        int consumed = Math.Min((int)phase, buffer.Count);
        if (consumed > 0)
        {
            last = buffer[consumed - 1];
            buffer.RemoveRange(0, consumed);
            phase -= consumed;
        }
        return written;
    }
}
