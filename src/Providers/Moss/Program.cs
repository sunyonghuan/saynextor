namespace Netor.Saynextor.Providers.Moss;

internal sealed partial class Program
{
    private readonly Channel<JsonObject> output = Channel.CreateBounded<JsonObject>(144);
    private readonly TaskCompletionSource broken = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, Request> requests = new();
    private Live? live;
    private readonly Balance balance = new();
    private long lastId;
    private bool shutdown, outputLevels;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["doctor", "--config-stdin", "--json"]) return await Doctor.Run();
            if (args is ["welcome-once", "--allow-billing", "--config-stdin", "--json"]) return await Live.WelcomeOnce();
            if (args is ["preview-once", "--allow-billing", "--config-stdin", "--json"]) return await PreviewOnce();
            if (args.Length != 0) return 2;
            return await new Program().Serve();
        }
        catch { return 5; }
    }

    private void Emit(JsonObject frame)
    {
        if (!output.Writer.TryWrite(frame)) broken.TrySetResult();
    }

    private void Publish(string name, string? sid, JsonObject payload)
    {
        JsonObject frame = new() { ["kind"] = "event", ["name"] = name, ["payload"] = payload };
        if (sid != null) frame["sessionId"] = sid;
        Emit(frame);
    }

    private async Task Write()
    {
        var stdout = Console.OpenStandardOutput();
        Dictionary<string, long> seq = new();
        long id = 0;
        await foreach (var frame in output.Reader.ReadAllAsync())
        {
            if (++id > Max) throw new InvalidDataException();
            string wireId = $"p:{id}";
            if (frame.Str("name") == "tool.request" && frame.Str("kind") == "command" && !Bind(frame, wireId))
            {
                id--;
                continue;
            }
            frame["id"] = wireId;
            if (frame.Str("kind") == "event")
            {
                string topic = frame.Need("name");
                long next = seq.GetValueOrDefault(topic) + 1;
                seq[topic] = next;
                frame["seq"] = next;
            }
            var line = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
            if (line.Length > Limit + 1) throw new InvalidDataException();
            await Task.Run(async () =>
            {
                await stdout.WriteAsync(line);
                await stdout.FlushAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    internal static IEnumerable<JsonObject> Lines(bool diagnostic = false)
    {
        using var input = new BufferedStream(Console.OpenStandardInput());
        using var bytes = new MemoryStream();
        int b;
        while ((b = input.ReadByte()) >= 0)
        {
            if (b == 10)
            {
                if (bytes.Length > 0 && bytes.GetBuffer()[bytes.Length - 1] == 13) bytes.SetLength(bytes.Length - 1);
                yield return Parse(bytes.ToArray());
                bytes.SetLength(0);
            }
            else
            {
                if (bytes.Length >= Limit && !(bytes.Length == Limit && b == 13)) throw new InvalidDataException();
                bytes.WriteByte((byte)b);
            }
        }
        if (bytes.Length == 0) yield break;
        if (!diagnostic || bytes.Length > Limit) throw new InvalidDataException();
        yield return Parse(bytes.ToArray());
    }

    private async Task<int> Serve()
    {
        var writer = Task.Run(Write);
        try
        {
            Emit(new() { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000, ["payload"] = Identity(false) });
            var frames = Lines().GetEnumerator();
            var first = Task.Run(frames.MoveNext);
            if (!await first.WaitAsync(TimeSpan.FromSeconds(5))) return 5;
            Validate(frames.Current, true);
            while (!shutdown)
            {
                var read = Task.Run(frames.MoveNext);
                if (await Task.WhenAny(read, writer, broken.Task) != read) return 5;
                if (!await read) return 0;
                var f = frames.Current;
                Validate(f, false);
                if (f.Str("kind") is "result" or "error")
                {
                    Complete(f);
                    continue;
                }
                foreach (var old in requests.Values.Where(x => x.Done.Task.IsCompleted).ToArray())
                {
                    requests.Remove(old.Id);
                    old.Dispose();
                }
                if (f.Str("kind") == "event")
                {
                    if (f.Str("name") == "rpc.cancel" && requests.TryGetValue(f["payload"]!.AsObject().Need("requestId"), out var target))
                        target.Cancel();
                    continue;
                }
                var r = new Request(f, Emit);
                requests.Add(r.Id, r);
                Dispatch(r);
            }
            await Task.WhenAll(requests.Values.Select(r => r.Done.Task)).WaitAsync(TimeSpan.FromSeconds(3));
            output.Writer.TryComplete();
            await writer;
            return 0;
        }
        finally
        {
            balance.Dispose();
            CancelPreview();
            await preview;
            if (live != null)
            {
                live.Stop();
                await live.Completion.WaitAsync(TimeSpan.FromSeconds(4));
            }
            output.Writer.TryComplete();
        }
    }

    private static bool ValidCapabilities(JsonArray caps)
    {
        var advertised = Identity(false)["capabilities"]!.AsArray()
            .Select(item => item!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        return caps.All(item => item is JsonValue value && value.TryGetValue<string>(out var name) && advertised.Remove(name));
    }

    private void Validate(JsonObject f, bool hello)
    {
        string id = f.Need("id"), name = f.Need("name");
        if (!id.StartsWith("h:", StringComparison.Ordinal) || !long.TryParse(id.AsSpan(2), out long n) ||
            id != $"h:{n}" || n <= lastId || n > Max || f["payload"] is not JsonObject p ||
            (f.ContainsKey("sessionId") && string.IsNullOrEmpty(f.Str("sessionId")))) throw new InvalidDataException();
        lastId = n;
        if (hello)
        {
            if (f.Str("kind") != "result" || name != "plugin.hello" || f.Str("replyTo") != "p:1" ||
                f.ContainsKey("sessionId") || f.ContainsKey("timeoutMs") || f.ContainsKey("seq") ||
                p["protocolMajor"]!.GetValue<int>() != 1 || p["protocolMinor"]!.GetValue<int>() is < 0 or > 1 ||
                p["capabilities"] is not JsonArray caps || !ValidCapabilities(caps)) throw new InvalidDataException();
            p.Need("instanceId");
            outputLevels = p["protocolMinor"]!.GetValue<int>() == 1;
            return;
        }
        if (f.Str("kind") is "result" or "error")
        {
            if (name != "tool.request" || f.ContainsKey("timeoutMs") || f.ContainsKey("seq") ||
                !f.ContainsKey("sessionId") || !f.Need("replyTo").StartsWith("p:", StringComparison.Ordinal)) throw new InvalidDataException();
            return;
        }
        if (f.ContainsKey("replyTo")) throw new InvalidDataException();
        if (f.Str("kind") == "event")
        {
            if (f.ContainsKey("timeoutMs") || f["seq"]!.GetValue<long>() is < 1 or > Max) throw new InvalidDataException();
        }
        else if (f.Str("kind") != "command" || f.ContainsKey("seq") || f["timeoutMs"]!.GetValue<int>() is < 1 or > 120000)
            throw new InvalidDataException();
    }

    private void Dispatch(Request r)
    {
        try
        {
            var p = r.Payload;
            if (requests.Count > 32 && r.Name is not ("plugin.shutdown" or "plugin.ping" or "session.stop")) throw new Fault("busy");
            if ((r.Name is "session.start" or "session.stop" or "session.input" or "session.interrupt") != (r.Sid != null))
                throw new Fault("invalid_argument", "sessionId");
            switch (r.Name)
            {
                case "plugin.ping":
                case "provider.describe":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    r.Reply(r.Name == "plugin.ping" ? new JsonObject() : Identity(true));
                    return;
                case "provider.configure":
                    Config(p);
                    r.Reply(new() { ["valid"] = true });
                    return;
                case "session.start":
                    if (!preview.IsCompleted) throw new Fault("busy");
                    if (live != null && (!live.Completion.IsCompleted || !live.Released)) throw new Fault("invalid_state");
                    if (p.Need("mode") == "text") throw new Fault("unsupported_capability");
                    if (p.Str("mode") != "voice") throw new Fault("invalid_argument", "mode");
                    if (p.Need("inputDeviceId") != "default" || p.Need("outputDeviceId") != "default") throw new Fault("device_unavailable");
                    Config(p);
                    live = new Live(r, Publish) { Meter = outputLevels ? new PlaybackMeter() : null, Catalog = directory, InvokeTool = Ask };
                    live.Begin();
                    return;
                case "session.interrupt":
                case "session.stop":
                case "session.input":
                    if (live == null || live.Id != r.Sid) throw new Fault("stale_session");
                    if (r.Name == "session.input") throw new Fault("unsupported_capability");
                    if (r.Name == "session.interrupt") { live.Interrupt(r); return; }
                    p.Need("reason");
                    _ = Release(live, r);
                    return;
                case "plugin.shutdown":
                    p.Need("reason");
                    shutdown = true;
                    CancelPreview();
                    _ = Release(live, r);
                    return;
                case "session.tools":
                    if (live != null && !live.Completion.IsCompleted)
                    {
                        // Before Connected the pump cannot confirm an update yet: accept it now and
                        // let Initialize send it with the first session.update.
                        if (live.AcceptsStagedDirectory) live.StageDirectory(r);
                        else live.UpdateDirectory(r);
                        return;
                    }
                    directory = ToolDirectory.Read(p, directory);
                    r.Reply(new() { ["revision"] = directory.Revision });
                    return;
                case "provider.voices.list":
                    _ = ListVoices(r, Config(p));
                    return;
                case "provider.models.list":
                    _ = ListModels(r, Config(p));
                    return;
                case "provider.balance.status":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    // 只读本实例本地授权，不联网，不保证远端仍有效。
                    r.Reply(new() { ["authorized"] = balance.Authorized });
                    return;
                case "provider.balance.authorize":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    _ = AuthorizeBalance(r);
                    return;
                case "provider.balance.query":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    _ = QueryBalance(r);
                    return;
                case "provider.balance.disconnect":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    r.Reply(new() { ["authorized"] = balance.Disconnect() });
                    return;
                case "provider.voices.preview":
                    throw new Fault("unsupported_method");
                default: throw new Fault("unsupported_method");
            }
        }
        catch (Fault error) { r.Reply(error: error); }
    }

    private async Task AuthorizeBalance(Request r)
    {
        try
        {
            bool authorized = await balance.Authorize(r.Deadline.Token);
            r.Reply(new() { ["authorized"] = authorized });
        }
        catch (OperationCanceledException) { r.Reply(error: new Fault("cancelled")); }
        catch (HttpRequestException) { r.Reply(error: new Fault("network_error")); }
        catch (Fault error) { r.Reply(error: error); }
        catch (Exception) { r.Reply(error: new Fault("internal_error")); }
    }

    private async Task QueryBalance(Request r)
    {
        try { r.Reply(await balance.Query(r.Deadline.Token)); }
        catch (OperationCanceledException) { r.Reply(error: new Fault("cancelled")); }
        catch (HttpRequestException) { r.Reply(error: new Fault("network_error")); }
        catch (System.Text.Json.JsonException) { r.Reply(error: new Fault("protocol_error")); }
        catch (Fault error) { r.Reply(error: error); }
        catch (Exception) { r.Reply(error: new Fault("internal_error")); }
    }

    private static async Task Release(Live? session, Request r)
    {
        try
        {
            if (session != null)
            {
                session.Stop();
                await session.Completion;
                if (!session.Released) throw new InvalidOperationException();
            }
            if (r.Name == "session.stop") r.Reply(new() { ["released"] = true });
            else r.Reply();
        }
        catch { r.Reply(error: new Fault("internal_error")); }
    }
}
