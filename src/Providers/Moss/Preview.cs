using System.Buffers.Binary;

namespace Netor.Seenextor.Providers.Moss;

internal sealed partial class Program
{
    // Paired voiceId / previewAudioUrl in the public player on https://platform.moss.cn/docs/reference/voices-list
    private const string SampleId = "c6c0a40a-ea82-4468-9a21-333d3c4a76f6";
    private const string SampleUrl = "https://studio-static.mosi.cn/platform/audio/01_voice_mambo_accent.wav";
    private Task preview = Task.CompletedTask;

    private void CancelPreview()
    {
        foreach (var r in requests.Values)
            if (r.Name == "provider.voices.preview" && !r.Done.Task.IsCompleted) r.Cancel();
    }

    private static async Task Preview(Request r, string requestId)
    {
        var token = r.Deadline.Token;
        try
        {
            // Directory authorization is per request. This GET carries no config or headers.
            byte[] wav = await DirectoryClient.GetByteArrayAsync(SampleUrl, token);
            byte[] pcm = SamplePcm(wav);
            token.ThrowIfCancellationRequested();
            using (var audio = new Audio())
            {
                audio.Start(playbackOnly: true, outputRate: 24000);
                token.ThrowIfCancellationRequested();
                audio.Play(pcm);
                while (audio.Remaining != 0) await Task.Delay(20, token);
                await Task.Delay(45, token);
            }
            token.ThrowIfCancellationRequested();
            r.Reply(new() { ["requestId"] = requestId, ["completed"] = true });
        }
        catch (OperationCanceledException) { r.Reply(error: r.Expired); }
        catch (Fault error) { r.Reply(error: error); }
        catch (HttpRequestException) { r.Reply(error: new Fault("network_error")); }
        catch { r.Reply(error: new Fault("protocol_error")); }
    }

    private static byte[] SamplePcm(ReadOnlySpan<byte> wav)
    {
        if (wav.Length < 44 || !wav.StartsWith("RIFF"u8) || !wav[8..].StartsWith("WAVE"u8) ||
            BinaryPrimitives.ReadInt32LittleEndian(wav[4..]) != wav.Length - 8)
            throw new InvalidDataException();
        bool format = false;
        for (int offset = 12; offset <= wav.Length - 8;)
        {
            var tag = wav.Slice(offset, 4);
            int length = BinaryPrimitives.ReadInt32LittleEndian(wav[(offset + 4)..]);
            offset += 8;
            if (length < 0 || length > wav.Length - offset) throw new InvalidDataException();
            var chunk = wav.Slice(offset, length);
            if (tag.SequenceEqual("fmt "u8))
            {
                // Only accept the documented asset's mono PCM16LE, 24 kHz.
                format = length >= 16 && BinaryPrimitives.ReadInt32LittleEndian(chunk) == 0x00010001 &&
                    BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]) == 24000 &&
                    BinaryPrimitives.ReadInt32LittleEndian(chunk[8..]) == 48000 &&
                    BinaryPrimitives.ReadInt32LittleEndian(chunk[12..]) == 0x00100002;
            }
            if (tag.SequenceEqual("data"u8) && format && length is > 0 and <= 480000 && length % 2 == 0)
                return chunk.ToArray();
            offset += length + (length & 1);
        }
        throw new InvalidDataException();
    }
}
