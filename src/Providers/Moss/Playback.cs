namespace Netor.Seenextor.Providers.Moss;

internal sealed partial class Live
{
    private sealed record Context(string Run, string Turn, string Chunk);
    private readonly Queue<(string Id, int Size)> chunks = new();
    private readonly HashSet<string> retired = new();
    private Context? context;
    private string? run, turn, inputTurn;
    private bool speaking, done, completed, ended;
    private long outstanding;
    internal PlaybackMeter? Meter { get; init; }
    private void ReportOutput(double? level)
    {
        if (level.HasValue) Event("audio.output.level", new() { ["level"] = level.Value });
    }

    private void State(string value)
    {
        JsonObject body = new() { ["state"] = value };
        if (value != "listening") body["responseId"] = run;
        Event("session.state", body);
    }

    private void Retire()
    {
        ReportOutput(Meter?.Reset());
        retired.Add(run!);
        run = turn = null;
        speaking = done = completed = ended = false;
        State("listening");
    }

    private JsonObject Receipt(string action) => new()
    {
        ["action"] = action, ["run_id"] = run, ["turn_id"] = turn
    };

    // outstanding includes consumed bytes in the first unacknowledged chunk.
    private async Task Progress(bool halt = false)
    {
        if (run == null) return;
        uint remaining = audio.Remaining;
        long consumed = outstanding - remaining;
        ReportOutput(halt ? Meter?.Reset() : Meter?.Poll(remaining, Environment.TickCount64));
        if (halt) audio.Clear();
        while (chunks.TryPeek(out var chunk) && consumed >= chunk.Size)
        {
            chunks.Dequeue();
            consumed -= chunk.Size;
            outstanding -= chunk.Size;
            var ack = Receipt("playback.chunk.completed");
            ack["chunk_id"] = chunk.Id;
            await Control(ack, stop.Token);
            if (probe != null) chunkSent++;
        }
        if (halt)
        {
            chunks.Clear();
            outstanding = 0;
            if (!completed && speaking)
            {
                var ack = Receipt("playback.stopped");
                ack["played_audio_ms"] = consumed / 96.0;
                await Control(ack, stop.Token);
            }
            Retire();
            return;
        }
        if (!completed && done && chunks.Count == 0)
        {
            ReportOutput(Meter?.Reset());
            await Control(Receipt("playback.completed"), stop.Token);
            completed = true;
            if (probe != null) probe["completedSent"] = true;
        }
        if (ended && (completed || !speaking)) Retire();
    }

    private async Task CancelRun(Request r)
    {
        try
        {
            if (r.Deadline.IsCancellationRequested) throw r.Expired;
            if (run != r.Payload.Need("responseId") || closing) throw new Fault("invalid_state");
            var cancel = new JsonObject { ["action"] = "response.cancel", ["run_id"] = run };
            bool sendCancel = !ended;
            await Progress(true);
            if (sendCancel) await Control(cancel, stop.Token);
            r.Reply(new() { ["state"] = "listening" });
        }
        catch (Fault f) { r.Reply(error: f); }
        catch { r.Reply(error: new Fault("network_error")); throw; }
    }

    private void Speak()
    {
        if (speaking) return;
        speaking = true;
        State("speaking");
    }

    private void Caption(string segment, string text, bool final) => Event("caption.changed", new()
    {
        ["segmentId"] = segment, ["text"] = text, ["final"] = final
    });

    private async Task Handle(Packet packet)
    {
        if (packet.Audio is byte[] pcm)
        {
            var c = context ?? throw new Fault("protocol_error");
            context = null;
            if (retired.Contains(c.Run)) return;
            if (run != c.Run || turn != c.Turn || done || pcm.Length == 0 || pcm.Length % 2 != 0 ||
                outstanding + pcm.Length > 2 * Limit) throw new Fault("protocol_error");
            audio.Play(pcm);
            if (pcm.Length > 0 && phase == Netor.Seenextor.Core.VoiceStage.AwaitAudio)
            {
                Phase(Netor.Seenextor.Core.VoiceStage.FirstAudioQueued);
                phase = Netor.Seenextor.Core.VoiceStage.Stream;
            }
            Meter?.QueuePcm(pcm);
            outstanding += pcm.Length;
            chunks.Enqueue((c.Chunk, pcm.Length));
            Speak();
            return;
        }
        var msg = packet.Message!;
        var action = msg.Need("action");
        var d = msg["data"] as JsonObject ?? new JsonObject();
        if (!closing && await ToolEvent(action, d)) return;
        var id = d.Str("run_id");
        switch (action)
        {
            case "session.closing":
                if (!closing) closingAt = Environment.TickCount64;
                closing = true;
                return;
            case "session.closed": Closed(msg); return;
            case "error":
                if (d["error"]?["code"]?.GetValue<string>() is "unknown_response" or "unknown_call_id") return;
                throw new Fault("protocol_error");
            case "input.transcript.updated":
            case "input.transcript.done":
            case "input.transcript.revised":
                if (d.Str("text") is not string transcript) return;
                string segment = d.Str("turn") ?? d.Str("turn_id") ?? d.Str("item_id") ??
                    inputTurn ?? Guid.NewGuid().ToString("N");
                Caption("user:" + segment, transcript, action != "input.transcript.updated");
                if (action != "input.transcript.revised") inputTurn = action == "input.transcript.updated" ? segment : null;
                return;
            case "response.audio.context":
                if (context != null) throw new Fault("protocol_error");
                context = new(d.Need("run_id"), d.Need("turn_id"), d.Need("chunk_id"));
                return;
        }
        if (id != null && retired.Contains(id))
        {
            if (action == "response.interrupted" && d.Str("text") is string actual)
                Caption("assistant:" + id, actual, true);
            return;
        }
        if (action == "response.interrupted" && id == null && d.Str("turn_id") != turn) return;
        if (action == "response.created")
        {
            if (run != null) throw new Fault("protocol_error");
            run = d.Need("run_id");
            turn = d.Need("turn_id");
            State("thinking");
            return;
        }
        if (run == null || (id != null && id != run)) return;
        switch (action)
        {
            case "output.transcript.updated":
            case "output.transcript.done":
                if (d.Str("text") is string output)
                    Caption("assistant:" + run, output, action == "output.transcript.done");
                break;
            case "response.audio.started": Speak(); break;
            case "response.audio.done": done = true; break;
            case "response.audio.stop": speaking = true; await Progress(true); break;
            case "response.interrupted":
                if (d.Str("text") is string heard) Caption("assistant:" + run, heard, true);
                await Progress(true);
                break;
            case "response.ended":
                ended = true;
                if (d.Str("status") == "aborted") await Progress(true);
                break;
        }
    }
}
