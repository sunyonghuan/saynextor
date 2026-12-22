using System.Buffers.Binary;

namespace Netor.Saynextor.Providers.Local;

// 播放电平：镜像 SDL 队列已消费前缀，按 PCM16LE 绝对峰值 / 32768 统计。
internal sealed class PlaybackMeter
{
    private readonly Queue<byte[]> fifo = new();
    private int offset, pending, peak;
    private long next;
    private bool sampled, active;

    internal void QueuePcm(byte[] pcm, int count)
    {
        if (count == pcm.Length) { fifo.Enqueue(pcm); pending += count; return; }
        var copy = new byte[count];
        Buffer.BlockCopy(pcm, 0, copy, 0, count);
        fifo.Enqueue(copy);
        pending += count;
    }

    internal double? Poll(uint remaining, long now)
    {
        if (remaining > pending || (remaining & 1) != 0) throw new InvalidDataException();
        if (remaining == 0) return Reset();
        while (pending > remaining)
        {
            var pcm = fifo.Peek();
            int end = Math.Min(pcm.Length, offset + pending - (int)remaining);
            pending -= end - offset;
            while (offset < end)
            {
                int value = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(offset, 2));
                peak = Math.Max(peak, Math.Abs(value));
                offset += 2;
            }
            sampled = true;
            if (offset == pcm.Length) { fifo.Dequeue(); offset = 0; }
        }
        if (!sampled) return null;
        if (now < next) return null;
        next = now + 50;
        double level = peak / 32768d;
        active = level > 0;
        sampled = false;
        peak = 0;
        return level;
    }

    internal double? Reset()
    {
        fifo.Clear();
        offset = pending = peak = 0;
        sampled = false;
        if (!active) return null;
        active = false;
        return 0;
    }
}
