using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using static Netor.Saynextor.Tools.Command.Protocol;

namespace Netor.Saynextor.Tools.Command;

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
            ["payload"] = new JsonObject { ["revision"] = 1, ["items"] = Catalog() }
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

    // Schema keywords limited to the host whitelist: type, properties, required,
    // additionalProperties, items, enum, title, description, default. Root must be object.
    private static JsonArray Catalog() => new()
    {
        (JsonNode)new JsonObject
        {
            ["name"] = "run",
            ["description"] = "在宿主进程中执行一条 Shell 命令并返回结果，不做任何权限或目录限制。" +
                "script 是要执行的命令文本，多行按顺序在同一 Shell 进程内执行，使用当前平台 Shell 语法，含空格的路径要加引号。" +
                "workingDirectory 可选，缺省为插件进程当前目录；不存在时返回 invalid_argument。" +
                "timeoutMs 可选，1000 到 30000，缺省 20000；超时后结束整棵进程树并返回 exitCode -1 与 timedOut true。" +
                "stdin 可选，写入子进程标准输入的文本。" +
                "输出编码自动识别：严格 UTF-8 优先，否则按系统 ANSI 代码页（中文 Windows 为 GBK）解码，统一以 UTF-8 返回；stdoutEncoding/stderrEncoding 标明实际编码。" +
                "返回 {exitCode, stdout, stderr, stdoutEncoding, stderrEncoding, stdoutTruncated, stderrTruncated, timedOut, shell}；" +
                "stdout 与 stderr 各最多保留 200 KiB（UTF-8），超出部分丢弃并标记 truncated。非零 exitCode 不视为调用失败。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["script"] = new JsonObject { ["type"] = "string", ["description"] = "要执行的命令文本，1 到 8192 字符，多行按顺序执行" },
                    ["workingDirectory"] = new JsonObject { ["type"] = "string", ["description"] = "初始工作目录，缺省为插件进程当前目录" },
                    ["timeoutMs"] = new JsonObject { ["type"] = "integer", ["description"] = "执行上限毫秒数，1000 到 30000，缺省 20000" },
                    ["stdin"] = new JsonObject { ["type"] = "string", ["description"] = "写入子进程标准输入的文本" }
                },
                ["required"] = new JsonArray("script"),
                ["additionalProperties"] = false
            }
        }
    };
    private async Task Invoke(Request req)
    {
        try
        {
            await Task.Yield();
            req.Deadline.Token.ThrowIfCancellationRequested();
            var p = req.Payload;
            string local = p.Need("name"), callId = p.Need("callId");
            if (p["arguments"] is not JsonObject args) throw new Fault("invalid_argument", "arguments");
            JsonNode? value = local switch
            {
                "run" => await Run(args, req.Deadline.Token),
                _ => throw new Fault("tool_not_found")
            };
            if (req.Deadline.IsCancellationRequested) throw req.Expired;
            req.Reply(new() { ["callId"] = callId, ["value"] = value });
        }
        catch (Fault e) { req.Reply(error: e); }
        catch (OperationCanceledException) { req.Reply(error: req.Expired); }
        // details 只放定位信息：记录异常类型名，不透出消息（可能含路径或环境内容）。
        catch (Exception e) { req.Reply(error: new("internal_error", e.GetType().Name)); }
        finally { lock (requests) requests.Remove(req.Id); req.Dispose(); }
    }

    private static async Task<JsonNode> Run(JsonObject args, CancellationToken ct)
    {
        // 目录声明 additionalProperties:false，执行时自行拒绝多余键（宿主也会校验）。
        foreach (var key in args.Select(static kv => kv.Key))
        {
            if (key is not ("script" or "workingDirectory" or "timeoutMs" or "stdin"))
                throw new Fault("invalid_argument", key);
        }

        if (args["script"] is not JsonValue s || !s.TryGetValue<string>(out var script) ||
            script.Length == 0 || script.Length > CommandRunner.MaxScriptChars)
            throw new Fault("invalid_argument", "script");

        string workingDirectory = Environment.CurrentDirectory;
        if (args["workingDirectory"] is { } wd)
        {
            if (wd is not JsonValue w || !w.TryGetValue<string>(out var wds) || wds.Length == 0 || wds.Length > 1024)
                throw new Fault("invalid_argument", "workingDirectory");
            try { workingDirectory = Path.GetFullPath(wds); }
            catch (Exception e) when (e is ArgumentException or PathTooLongException or NotSupportedException)
            { throw new Fault("invalid_argument", "workingDirectory"); }
            if (!Directory.Exists(workingDirectory)) throw new Fault("invalid_argument", "workingDirectory");
        }

        int timeoutMs = 20_000;
        if (args["timeoutMs"] is { } t)
        {
            if (t is not JsonValue tv || !tv.TryGetValue<int>(out timeoutMs) || timeoutMs is < 1000 or > 30_000)
                throw new Fault("invalid_argument", "timeoutMs");
        }

        string? stdin = null;
        if (args["stdin"] is { } i)
        {
            if (i is not JsonValue iv || !iv.TryGetValue<string>(out var text) || text.Length > 1_000_000)
                throw new Fault("invalid_argument", "stdin");
            stdin = text;
        }

        // 命令超时与宿主 deadline 共同约束同一次执行；宿主先到期时以宿主为准（回 timeout/cancelled）。
        var (shellName, shellPath) = CommandRunner.ResolveShell();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeoutMs);
        CommandResult result;
        try
        {
            result = await CommandRunner.RunAsync(
                shellPath,
                CommandRunner.BuildArguments(shellName, script),
                workingDirectory,
                stdin,
                limit.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        ct.ThrowIfCancellationRequested();

        return new JsonObject
        {
            ["exitCode"] = result.ExitCode,
            ["stdout"] = result.Stdout,
            ["stderr"] = result.Stderr,
            ["stdoutEncoding"] = result.StdoutEncoding,
            ["stderrEncoding"] = result.StderrEncoding,
            ["stdoutTruncated"] = result.StdoutTruncated,
            ["stderrTruncated"] = result.StderrTruncated,
            ["timedOut"] = result.TimedOut,
            ["shell"] = shellName
        };
    }
}
