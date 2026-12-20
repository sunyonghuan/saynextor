using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using static Netor.Seenextor.Tools.Notes.Protocol;

namespace Netor.Seenextor.Tools.Notes;

internal sealed partial class Program
{
    private const string PluginId = "notes";

    private readonly Channel<JsonObject> output = Channel.CreateBounded<JsonObject>(144);
    private readonly TaskCompletionSource broken = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, Request> requests = new();
    private NoteStore store = null!;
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

    // Single serial writer: ids are assigned in write order, stdout is flushed per frame.
    private async Task Write()
    {
        var stdout = Console.OpenStandardOutput();
        long id = 0;
        await foreach (var frame in output.Reader.ReadAllAsync())
        {
            if (++id > Max) throw new InvalidDataException();
            frame["id"] = $"p:{id}";
            if (frame.Str("kind") == "event") throw new InvalidDataException();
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

    private static void Validate(JsonObject f, bool hello)
    {
        if (f["kind"] is not JsonValue k || !k.TryGetValue<string>(out var kind) || kind.Length == 0 ||
            f["id"] is not JsonValue i || !i.TryGetValue<string>(out var id) || id.Length == 0 ||
            f["name"] is not JsonValue n || !n.TryGetValue<string>(out var name) || name.Length == 0 ||
            f["payload"] is not JsonObject)
            throw new InvalidDataException();
        bool hasTimeout = f.ContainsKey("timeoutMs"), hasSeq = f.ContainsKey("seq"), hasReply = f.ContainsKey("replyTo");
        if (hasTimeout != (kind == "command") || hasSeq != (kind == "event") || hasReply != (kind is "result" or "error"))
            throw new InvalidDataException();
        if (kind == "command" && (f["timeoutMs"]!.GetValue<int>() is < 1 or > 120000))
            throw new InvalidDataException();
        // Every inbound frame comes from the host, so its id and replyTo are always h:<n>.
        // (p:<n> is our own prefix and must never appear on an inbound frame.)
        if (id.Length < 3 || id[0] != 'h' || id[1] != ':' || !long.TryParse(id.AsSpan(2), out long seq) || seq < 1 ||
            id != $"h:{seq}") throw new InvalidDataException();
        if (kind is "result" or "error")
        {
            string replyTo = f["replyTo"]!.GetValue<string>();
            if (replyTo.Length < 3 || replyTo[0] != 'p' || replyTo[1] != ':' || !long.TryParse(replyTo.AsSpan(2), out long rseq) || rseq < 1 ||
                replyTo != $"p:{rseq}") throw new InvalidDataException();
        }
    }

    private async Task<int> Serve()
    {
        // Data lives beside the plugin binary so a portable install stays self-contained.
        string root = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(root);
        store = new NoteStore(root);

        var writer = Task.Run(Write);
        try
        {
            Emit(new() { ["kind"] = "command", ["name"] = "plugin.hello", ["timeoutMs"] = 5000, ["payload"] = Identity() });
            var frames = Lines().GetEnumerator();
            var first = Task.Run(frames.MoveNext);
            bool got;
            try { got = await first.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { return 5; }   // host never answered hello
            if (!got) return 0;   // EOF before hello reply: host is gone, exit quietly.
            Validate(frames.Current, true);
            // Host must reply to hello before any business frame.
            if (frames.Current.Str("kind") != "result" || frames.Current.Str("name") != "plugin.hello") return 5;
            // Catalog is plugin-initiated and full-snapshot. Revision increases per instance.
            Emit(new()
            {
                ["kind"] = "command", ["name"] = "tools.catalog", ["timeoutMs"] = 5000,
                ["payload"] = new JsonObject { ["revision"] = 1, ["items"] = Catalog() }
            });
            while (!shutdown)
            {
                var read = Task.Run(frames.MoveNext);
                if (await Task.WhenAny(read, writer, broken.Task) != read) return 5;
                if (!await read) return 0;   // EOF: host closed the pipe, exit quietly.
                // read.Result is true here: a frame is available in frames.Current.
                var f = frames.Current;
                Validate(f, false);
                if (f.Str("kind") is "result" or "error")
                {
                    continue;
                }
                if (f.Str("kind") == "event")
                {
                    if (f.Str("name") == "rpc.cancel")
                    {
                        lock (requests) if (requests.TryGetValue(f["payload"]!.AsObject().Need("requestId"), out var r)) r.Cancel();
                    }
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

    // Static catalog for this build. Schema keywords are limited to what the host accepts:
    // type, properties, required, additionalProperties, items, enum, title, description.
    private static JsonArray Catalog() => new()
    {
        (JsonNode)Tool("write", "新建或整体覆盖一篇文本。name 是相对路径，如 diary/2026-12-20.md；text 是完整内容。",
            ("name", "string", "文本名称或相对路径", true), ("text", "string", "完整文本内容", true)),
        (JsonNode)Tool("append", "在已有文本末尾追加内容；文件不存在时新建。",
            ("name", "string", "文本名称或相对路径", true), ("text", "string", "要追加的内容", true)),
        (JsonNode)Tool("read", "读取文本内容。默认最多 20000 字符，可用 limit 调整；truncated 为 true 表示未读完。",
            ("name", "string", "文本名称或相对路径", true), ("limit", "integer", "最多读取的字符数，1 到 100000", false)),
        (JsonNode)Tool("delete", "删除一篇文本。返回 deleted=false 表示文件本来就不存在。",
            ("name", "string", "文本名称或相对路径", true)),
        (JsonNode)Tool("list", "列出已保存的文本，可按前缀过滤。",
            ("prefix", "string", "名称前缀，如 diary/", false))
    };

    private static JsonObject Tool(string name, string description, params (string Key, string Type, string Doc, bool Required)[] props)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var (key, type, doc, req) in props)
        {
            properties[key] = new JsonObject { ["type"] = type, ["description"] = doc };
            if (req) required.Add((JsonNode)JsonValue.Create(key));
        }
        return new JsonObject
        {
            ["name"] = name, ["description"] = description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object", ["properties"] = properties, ["required"] = required, ["additionalProperties"] = false
            }
        };
    }

    private void Dispatch(JsonObject f)
    {
        string name = f.Need("name");
        // plugin.shutdown must be honoured even under load: reply first, then exit.
        if (name == "plugin.shutdown")
        {
            Emit(new()
            {
                ["kind"] = "result", ["replyTo"] = f.Need("id"), ["name"] = name, ["payload"] = new JsonObject()
            });
            shutdown = true;
            return;
        }
        if (name == "plugin.ping")
        {
            Emit(new()
            {
                ["kind"] = "result", ["replyTo"] = f.Need("id"), ["name"] = name, ["payload"] = new JsonObject()
            });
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
        if (name == "tools.catalog")
        {
            // Host never sends this; it is plugin-initiated. Reply unsupported to stay honest.
            Emit(new()
            {
                ["kind"] = "error", ["replyTo"] = f.Need("id"), ["name"] = name,
                ["payload"] = new JsonObject { ["code"] = "unsupported_method", ["message"] = "目录由插件主动上报", ["retryable"] = false, ["details"] = new JsonObject() }
            });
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
            if (p["arguments"] is not JsonObject args) throw new Fault("invalid_argument");
            JsonNode? value = local switch
            {
                "write" => Write(args),
                "append" => Write(args, append: true),
                "read" => Read(args),
                "delete" => Delete(args),
                "list" => List(args),
                _ => throw new Fault("tool_not_found")
            };
            if (req.Deadline.IsCancellationRequested) throw req.Expired;
            req.Reply(new() { ["callId"] = callId, ["value"] = value });
        }
        catch (Fault e) { req.Reply(error: e); }
        catch (OperationCanceledException) { req.Reply(error: req.Expired); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Text.Json.JsonException)
        { req.Reply(error: new("internal_error")); }
        catch { req.Reply(error: new("internal_error")); }
        finally { lock (requests) requests.Remove(req.Id); }
    }

    private JsonNode Write(JsonObject args, bool append = false)
    {
        string name = Arg(args, "name"), text = Arg(args, "text");
        store.Write(name, text, append);
        var info = new FileInfo(store.Resolve(name));
        return new JsonObject { ["name"] = name, ["bytes"] = info.Length, ["appended"] = append };
    }

    private JsonNode Read(JsonObject args)
    {
        string name = Arg(args, "name");
        int limit = args["limit"] is JsonValue v && v.TryGetValue<int>(out int l) && l is >= 1 and <= 100_000 ? l : 20_000;
        var (text, truncated) = store.Read(name, limit);
        return new JsonObject { ["name"] = name, ["text"] = text, ["truncated"] = truncated };
    }

    private JsonNode Delete(JsonObject args)
    {
        string name = Arg(args, "name");
        bool deleted = store.Delete(name);
        return new JsonObject { ["name"] = name, ["deleted"] = deleted };
    }

    private JsonNode List(JsonObject args)
    {
        string prefix = args["prefix"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        if (prefix.Length > 200 || prefix.Any(char.IsControl)) throw new Fault("invalid_argument");
        var files = store.List(prefix);
        return new JsonObject { ["files"] = files, ["count"] = files.Count };
    }

    private static string Arg(JsonObject args, string key)
    {
        if (args[key] is not JsonValue v || !v.TryGetValue<string>(out var s) || s.Length == 0)
            throw new Fault("invalid_argument");
        return s;
    }
}
