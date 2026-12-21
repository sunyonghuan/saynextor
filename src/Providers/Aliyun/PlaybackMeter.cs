using System.Buffers.Binary;

namespace Netor.Saynextor.Providers.Aliyun;

// The live loop owns this mirror of SDL's FIFO. Never sample a queued tail.
internal sealed class PlaybackMeter
{
    private readonly Queue<byte[]> fifo = new();
    private int offset, pending, peak;
    private long next;
    private bool sampled, active;

    internal void QueuePcm(byte[] pcm)
    {
        fifo.Enqueue(pcm);
        pending += pcm.Length;
    }

    internal double? Poll(uint remaining, long now)
    {
        if (remaining > pending || (remaining & 1) != 0) throw new InvalidDataException();
        // Drain supersedes even a peak still waiting for its 50 ms slot.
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
