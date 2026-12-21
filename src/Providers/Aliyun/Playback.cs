namespace Netor.Saynextor.Providers.Aliyun;

// DashScope realtime has no playback receipts: the client drains SDL locally and
// retires the response once generation is done and the queue is empty.
internal sealed partial class Live
{
    private readonly HashSet<string> retired = new();
    private string? run, inputTurn;
    private readonly StringBuilder transcript = new();
    private bool speaking, done, ended;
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
        run = null;
        transcript.Clear();
        speaking = done = ended = false;
        State("listening");
    }

    private async Task Progress(bool halt = false)
    {
        if (run == null) return;
        uint remaining = audio.Remaining;
        ReportOutput(halt ? Meter?.Reset() : Meter?.Poll(remaining, Environment.TickCount64));
        if (halt)
        {
            audio.Clear();
            outstanding = 0;
            Retire();
            return;
        }
        if (ended && done && remaining == 0) Retire();
    }

    private async Task CancelRun(Request r)
    {
        try
        {
            if (r.Deadline.IsCancellationRequested) throw r.Expired;
            if (run != r.Payload.Need("responseId")) throw new Fault("invalid_state");
            bool sendCancel = !ended;
            await Progress(true);
            if (sendCancel) await Control(new() { ["type"] = "response.cancel" }, stop.Token);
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

    private async Task Handle(JsonObject msg)
    {
        var type = msg.Need("type");
        if (await ToolEvent(type, msg)) return;
        switch (type)
        {
            case "error":
                // Late cancels of an already finished response are benign.
                if (run == null && (msg["error"] as JsonObject)?.Str("code") is "response_cancel_not_active") return;
                throw Upstream(msg);
            case "session.created":
            case "session.updated":
                return; // Stray confirmations outside Expect; nothing to apply.
            case "input_audio_buffer.speech_started":
                inputTurn = msg.Str("item_id") ?? inputTurn;
                return;
            case "input_audio_buffer.speech_stopped":
            case "input_audio_buffer.committed":
            case "input_audio_buffer.cleared":
                return;
            case "conversation.item.input_audio_transcription.delta":
                if (msg.Str("text") is string confirmedText)
                    Caption("user:" + (msg.Str("item_id") ?? inputTurn ?? "mic"),
                        confirmedText + (msg.Str("stash") ?? ""), false);
                return;
            case "conversation.item.input_audio_transcription.completed":
                if (msg.Str("transcript") is string transcriptText)
                    Caption("user:" + (msg.Str("item_id") ?? inputTurn ?? "mic"), transcriptText, true);
                inputTurn = null;
                return;
            case "conversation.item.input_audio_transcription.failed":
                return; // Transcript is best-effort; the conversation continues.
            case "response.created":
                // The server may open the continuation response before the previous
                // tool-only run has fully retired locally; close the old one first.
                if (run != null)
                {
                    Caption("assistant:" + run, transcript.ToString(), true);
                    await Progress(true);
                }
                run = msg["response"]?.AsObject().Need("id") ?? throw new Fault("protocol_error");
                transcript.Clear();
                State("thinking");
                return;
        }
        string? id = msg.Str("response_id");
        if (id != null && retired.Contains(id)) return;
        if (run == null || (id != null && id != run)) return;
        switch (type)
        {
            case "response.audio.delta":
                if (msg.Str("delta") is not string encoded || encoded.Length == 0) return;
                byte[] pcm;
                try { pcm = Convert.FromBase64String(encoded); }
                catch (FormatException) { throw new Fault("protocol_error"); }
                if (done || pcm.Length == 0 || pcm.Length % 2 != 0 ||
                    outstanding + pcm.Length > 2 * Limit) throw new Fault("protocol_error");
                audio.Play(pcm);
                if (phase == Netor.Saynextor.Core.VoiceStage.AwaitAudio)
                {
                    Phase(Netor.Saynextor.Core.VoiceStage.FirstAudioQueued);
                    phase = Netor.Saynextor.Core.VoiceStage.Stream;
                }
                Meter?.QueuePcm(pcm);
                outstanding += pcm.Length;
                Speak();
                return;
            case "response.audio.done":
                done = true;
                return;
            case "response.audio_transcript.delta":
                if (msg.Str("delta") is string piece)
                {
                    transcript.Append(piece);
                    Caption("assistant:" + run, transcript.ToString(), false);
                }
                return;
            case "response.audio_transcript.done":
                if (msg.Str("transcript") is string full)
                {
                    transcript.Clear();
                    transcript.Append(full);
                    Caption("assistant:" + run, full, true);
                }
                return;
            case "response.done":
                var response = msg["response"]?.AsObject();
                Usage = response?["usage"]?.DeepClone();
                ended = true;
                if (response?.Str("status") is "failed" or "cancelled" or "incomplete")
                {
                    if (transcript.Length > 0) Caption("assistant:" + run, transcript.ToString(), true);
                    await Progress(true);
                }
                else if (response?["output"] is JsonArray output)
                {
                    // Guarantee the final caption even when transcript events were missed.
                    foreach (var node in output)
                        if (node is JsonObject item && item.Str("type") == "message" && item["content"] is JsonArray parts)
                            foreach (var part in parts)
                                if (part is JsonObject p && p.Str("transcript") is string finalText && finalText.Length > 0)
                                    Caption("assistant:" + run, finalText, true);
                    if (transcript.Length == 0) Caption("assistant:" + run, "", true);
                }
                return;
        }
    }
}
