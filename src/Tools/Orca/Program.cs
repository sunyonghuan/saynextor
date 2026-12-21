using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using static Netor.Saynextor.Tools.Orca.Protocol;

namespace Netor.Saynextor.Tools.Orca;

internal sealed partial class Program
{
    private readonly Channel<JsonObject> output = Channel.CreateBounded<JsonObject>(144);
    private readonly TaskCompletionSource broken = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, Request> requests = new();
    private bool shutdown;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 0) return 2;
        try { return await new Program().Serve(); }
        catch { return 5; }
    }

    private void Emit(JsonObject frame)
    {
        if (!output.Writer.TryWrite(frame)) broken.TrySetResult();
    }

    // Single serial writer: p:n ids assigned in write order, stdout flushed per frame.
    private async Task Write()
    {
        var stdout = Console.OpenStandardOutput();
        long id = 0;
        await foreach (var frame in output.Reader.ReadAllAsync())
        {
            if (++id > Max) throw new InvalidDataException();
            frame["id"] = $"p:{id}";
            if (frame.Str("kind") == "event") throw new InvalidDataException(); // TODO provider: assign per-topic seq here
            var line = Encoding.UTF8.GetBytes(frame.ToJsonString() + "\n");
            if (line.Length > Limit + 1) throw new InvalidDataException();
            await Task.Run(async () =>
            {
                await stdout.WriteAsync(line);
                await stdout.FlushAsync();
            }).WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    internal static IEnumerable<JsonObject> Lines()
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
        if (bytes.Length != 0) throw new InvalidDataException();
    }

    private static void Validate(JsonObject f)
    {
        if (f["kind"] is not JsonValue k || !k.TryGetValue<string>(out var kind) || kind.Length == 0 ||
            f["id"] is not JsonValue i || !i.TryGetValue<string>(out var id) || id.Length == 0 ||
            f["name"] is not JsonValue n || !n.TryGetValue<string>(out var name) || name.Length == 0 ||
            f["payload"] is not JsonObject)
            throw new InvalidDataException();
        bool hasTimeout = f.ContainsKey("timeoutMs"), hasSeq = f.ContainsKey("seq"), hasReply = f.ContainsKey("replyTo");
        if (hasTimeout != (kind == "command") || hasSeq != (kind == "event") || hasReply != (kind is "result" or "error"))
            throw new InvalidDataException();
        if (kind == "command" && f["timeoutMs"]!.GetValue<int>() is < 1 or > 120000)
            throw new InvalidDataException();
        if (id.Length < 3 || id[0] != 'h' || id[1] != ':' || !long.TryParse(id.AsSpan(2), out long seq) || seq < 1 ||
            id != $"h:{seq}") throw new InvalidDataException();
        if (kind is "result" or "error")
        {
            string replyTo = f["replyTo"]!.GetValue<string>();
            if (replyTo.Length < 3 || replyTo[0] != 'p' || replyTo[1] != ':' ||
                !long.TryParse(replyTo.AsSpan(2), out long rseq) || rseq < 1 ||
                replyTo != $"p:{rseq}") throw new InvalidDataException();
        }
    }

    private async Task<int> Serve()
    {
        var writer = Task.Run(Write);
        try
        {
            Emit(new() { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000, ["payload"] = Identity() });
            var frames = Lines().GetEnumerator();
            var first = Task.Run(frames.MoveNext);
            bool got;
            try { got = await first.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { return 5; }
            if (!got) return 0;   // EOF before hello reply: host is gone.
            Validate(frames.Current);
            if (frames.Current.Str("kind") != "result" || frames.Current.Str("name") != "plugin.hello") return 5;
            OnReady();
            while (!shutdown)
            {
                var read = Task.Run(frames.MoveNext);
                if (await Task.WhenAny(read, writer, broken.Task) != read) return 5;
                if (!await read) return 0;   // EOF: exit quietly.
                var f = frames.Current;
                Validate(f);
                if (f.Str("kind") is "result" or "error") continue;   // TODO: settle outbound commands here
                if (f.Str("kind") == "event")
                {
                    if (f.Str("name") == "rpc.cancel")
                        lock (requests) if (requests.TryGetValue(f["payload"]!.AsObject().Need("requestId"), out var r)) r.Cancel();
                    continue;
                }
                Dispatch(f);
            }
            return 0;
        }
        finally
        {
            try { output.Writer.TryComplete(); } catch { }
            try { await writer.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private void OnReady()
    {
        // Catalog is plugin-initiated and full-snapshot; revision increases per instance.
        Emit(new()
        {
            ["kind"] = "command", ["name"] = "tools.catalog", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["revision"] = 1, ["items"] = CatalogData.Items() }
        });
    }

    private void Dispatch(JsonObject f)
    {
        string name = f.Need("name");
        if (name == "plugin.shutdown")
        {
            Emit(new() { ["kind"] = "result", ["replyTo"] = f.Need("id"), ["name"] = name, ["payload"] = new JsonObject() });
            shutdown = true;
            return;
        }
        if (name == "plugin.ping")
        {
            Emit(new() { ["kind"] = "result", ["replyTo"] = f.Need("id"), ["name"] = name, ["payload"] = new JsonObject() });
            return;
        }
        if (name == "tool.invoke")
        {
            var req = new Request(f, Emit);
            lock (requests)
            {
                if (requests.Count >= 32) { req.Reply(error: new("busy")); return; }
                requests.Add(req.Id, req);
            }
            _ = Task.Run(() => Invoke(req));
            return;
        }
        Emit(new()
        {
            ["kind"] = "error", ["replyTo"] = f.Need("id"), ["name"] = name,
            ["payload"] = new JsonObject { ["code"] = "unsupported_method", ["message"] = "不支持的方法", ["retryable"] = false, ["details"] = new JsonObject() }
        });
    }

    private async Task Invoke(Request req)
    {
        try
        {
            await Task.Yield();
            req.Deadline.Token.ThrowIfCancellationRequested();
            var p = req.Payload;
            string local = p.Need("name"), callId = p.Need("callId");
            if (p["arguments"] is not JsonObject args) throw new Fault("invalid_argument", "arguments");
            JsonNode? value = await Tools.Dispatch(local, args, req.Deadline.Token);
            if (req.Deadline.IsCancellationRequested) throw req.Expired;
            req.Reply(new() { ["callId"] = callId, ["value"] = value });
        }
        catch (Fault e) { req.Reply(error: e); }
        catch (OperationCanceledException) { req.Reply(error: req.Expired); }
        // details 只放定位信息：记录异常类型名，不透出消息（可能含路径或环境内容）。
        catch (Exception e) { req.Reply(error: new("internal_error", e.GetType().Name)); }
        finally { lock (requests) requests.Remove(req.Id); req.Dispose(); }
    }
}
