#!/usr/bin/env python3
"""生成 Saynextor 插件脚手架：plugin.json + csproj + 可握手的最小 Program.cs。
用法: python new_plugin.py <id> <role> --out <目录> [--namespace <命名空间>]
role ∈ animation|provider|tools。生成后放入 src/Animations|Providers|Tools/<Name>/，
发布脚本按目录内 plugin.json 自动发现。协议见 references/rpc.md。
骨架已实现：分帧/单写循环/hello/ping/shutdown/rpc.cancel/错误信封；业务在 TODO 处填。
"""
import argparse
import json
import pathlib
import re
import sys

RIDS = ["win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"]

PROTOCOL_CS = r'''using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace __NS__;

internal sealed class Fault(string code, string? field = null) : Exception(code)
{
    public JsonObject Body() => new()
    {
        ["code"] = Message,
        ["retryable"] = Message is "network_error" or "busy" or "timeout",
        ["message"] = Message,
        ["details"] = field == null ? new JsonObject() : new JsonObject { ["field"] = field }
    };
}

// JSON Lines over stdin/stdout: one UTF-8 JSON object per line, LF terminated.
// stdout carries protocol only; diagnostics go to stderr.
internal static class Protocol
{
    public const int Limit = 1024 * 1024;
    public const long Max = 9007199254740991;

    public static JsonObject Parse(byte[] bytes)
    {
        string text = new UTF8Encoding(false, true).GetString(bytes);
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return JsonNode.Parse(text)!.AsObject();
    }

    public static string? Str(this JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static string Need(this JsonObject o, string key) =>
        o.Str(key) is { Length: > 0 } s ? s : throw new Fault("invalid_argument", key);

    public static JsonObject Identity() => new()
    {
        ["id"] = "__ID__", ["role"] = "__ROLE__",
        ["version"] = typeof(Protocol).Assembly.GetName().Version!.ToString(3),
        ["protocolMajor"] = 1, ["protocolMinor"] = 1,
        ["capabilities"] = new JsonArray(__CAPS__)
    };
}

internal sealed class Request(JsonObject frame, Action<JsonObject> emit) : IDisposable
{
    public string Id => frame.Need("id");
    public string Name => frame.Need("name");
    public string? Sid => frame.Str("sessionId");
    public JsonObject Payload => frame["payload"]!.AsObject();
    public readonly CancellationTokenSource Deadline = new(frame["timeoutMs"]!.GetValue<int>());
    private bool cancelled;
    public void Cancel() { cancelled = true; Deadline.Cancel(); }
    public Fault Expired => new(cancelled ? "cancelled" : "timeout");
    public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Reply(JsonObject? result = null, Fault? error = null)
    {
        if (!Done.TrySetResult()) return;
        JsonObject response = new()
        {
            ["kind"] = error == null ? "result" : "error", ["replyTo"] = Id,
            ["name"] = Name, ["payload"] = error?.Body() ?? result ?? new JsonObject()
        };
        if (Sid != null) response["sessionId"] = Sid;
        emit(response);
    }
    public void Dispose() => Deadline.Dispose();
}
'''

PROGRAM_CS = r'''using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using static __NS__.Protocol;

namespace __NS__;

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
__ONREADY__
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
__DISPATCH__
        Emit(new()
        {
            ["kind"] = "error", ["replyTo"] = f.Need("id"), ["name"] = name,
            ["payload"] = new JsonObject { ["code"] = "unsupported_method", ["message"] = "不支持的方法", ["retryable"] = false, ["details"] = new JsonObject() }
        });
    }
__BUSINESS__
}
'''

TOOLS_ONREADY = r'''        // Catalog is plugin-initiated and full-snapshot; revision increases per instance.
        Emit(new()
        {
            ["kind"] = "command", ["name"] = "tools.catalog", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject { ["revision"] = 1, ["items"] = Catalog() }
        });'''

TOOLS_DISPATCH = r'''        if (name == "tool.invoke")
        {
            var req = new Request(f, Emit);
            lock (requests)
            {
                if (requests.Count >= 32) { req.Reply(error: new("busy")); return; }
                requests.Add(req.Id, req);
            }
            _ = Task.Run(() => Invoke(req));
            return;
        }'''

TOOLS_BUSINESS = r'''
    // Schema keywords limited to the host whitelist: type, properties, required,
    // additionalProperties, items, enum, title, description, default. Root must be object.
    private static JsonArray Catalog() => new()
    {
        (JsonNode)new JsonObject
        {
            ["name"] = "echo", ["description"] = "原样返回传入的 text，用于联通性验证。",
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string", ["description"] = "要回显的文本" } },
                ["required"] = new JsonArray("text"), ["additionalProperties"] = false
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
            if (p["arguments"] is not JsonObject args) throw new Fault("invalid_argument");
            JsonNode? value = local switch
            {
                "echo" => new JsonObject { ["text"] = args.Need("text") },
                // TODO: add tools here; keep names in sync with Catalog().
                _ => throw new Fault("tool_not_found")
            };
            if (req.Deadline.IsCancellationRequested) throw req.Expired;
            req.Reply(new() { ["callId"] = callId, ["value"] = value });
        }
        catch (Fault e) { req.Reply(error: e); }
        catch (OperationCanceledException) { req.Reply(error: req.Expired); }
        catch { req.Reply(error: new("internal_error")); }
        finally { lock (requests) requests.Remove(req.Id); }
    }'''

PROVIDER_ONREADY = r'''        // Provider has no subscription rights; upstream events are published directly.
        // TODO: publish session.state / provider.connection / caption.changed / audio.level
        // as events with per-topic seq (extend Write() to assign seq for kind=event).'''

PROVIDER_DISPATCH = r'''        var r = new Request(f, Emit);
        try
        {
            var p = r.Payload;
            switch (name)
            {
                case "provider.describe":
                    if (p.Count != 0) throw new Fault("invalid_argument", "payload");
                    var d = Identity();
                    d.Remove("role");
                    d["displayName"] = "__ID__";
                    d["configVersion"] = 1;
                    // TODO: declare the real config schema (secret fields use format:"secret").
                    d["configSchema"] = new JsonObject
                    {
                        ["type"] = "object", ["required"] = new JsonArray("apiKey"), ["additionalProperties"] = false,
                        ["properties"] = new JsonObject
                        {
                            ["apiKey"] = new JsonObject { ["type"] = "string", ["title"] = "API 密钥", ["format"] = "secret", ["minLength"] = 1 }
                        }
                    };
                    r.Reply(d);
                    return;
                case "provider.configure":
                    if (p["config"] is not JsonObject c || c.Need("apiKey").Length == 0)
                        throw new Fault("invalid_argument", "apiKey");
                    r.Reply(new() { ["valid"] = true });
                    return;
                case "session.start":
                case "session.input":
                case "session.interrupt":
                case "session.stop":
                    // TODO: implement upstream session lifecycle (references/provider.md).
                    throw new Fault("unsupported_capability");
                case "session.tools":
                    // TODO: adapt qualified tool names to the upstream and ack {revision}.
                    throw new Fault("unsupported_capability");
                default:
                    throw new Fault("unsupported_method");
            }
        }
        catch (Fault e) { r.Reply(error: e); }'''

ANIMATION_ONREADY = r'''        // Subscribe after hello; the response snapshot restores the current view.
        Emit(new()
        {
            ["kind"] = "command", ["name"] = "events.subscribe", ["timeoutMs"] = 5000,
            ["payload"] = new JsonObject
            {
                ["topics"] = new JsonArray("session.state", "provider.connection", "audio.level",
                    "caption.changed", "tools.count", "wake.detected", "audio.output.level")
            }
        });'''

ANIMATION_DISPATCH = r'''        // TODO: render events from the host (kind=event branch in Serve) and drive a
        // transparent topmost Avalonia window. Reference: src/Animations/Atom/Program.cs
        // links its pipe into an Avalonia app; this console skeleton only settles protocol.'''


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("id")
    ap.add_argument("role", choices=["animation", "provider", "tools"])
    ap.add_argument("--out", required=True)
    ap.add_argument("--namespace", default=None)
    args = ap.parse_args()
    if not re.fullmatch(r"[a-z][a-z0-9-]*", args.id) or args.id == "host":
        sys.exit("id must match ^[a-z][a-z0-9-]*$ and not be 'host'")
    out = pathlib.Path(args.out)
    if out.exists() and any(out.iterdir()):
        sys.exit(f"output directory not empty: {out}")
    out.mkdir(parents=True, exist_ok=True)
    name = "".join(w.capitalize() for w in args.id.split("-"))
    group = {"animation": "Animations", "provider": "Providers", "tools": "Tools"}[args.role]
    ns = args.namespace or f"Netor.Saynextor.{group}.{name}"
    asm = f"{args.id}.{args.role}"

    manifest = {
        "id": args.id, "role": args.role, "version": "0.0.1", "protocolMajor": 1,
        "entrypoints": {rid: f"{rid}/{asm}" + (".exe" if rid.startswith("win-") else "")
                        for rid in RIDS},
    }
    (out / "plugin.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")

    caps = '"events.initialSnapshot"' if args.role == "animation" else ""
    protocol = (PROTOCOL_CS.replace("__NS__", ns).replace("__ID__", args.id)
                .replace("__ROLE__", args.role).replace("__CAPS__", caps))
    (out / "Protocol.cs").write_text(protocol, encoding="utf-8")

    onready, dispatch, business = {
        "tools": (TOOLS_ONREADY, TOOLS_DISPATCH, TOOLS_BUSINESS),
        "provider": (PROVIDER_ONREADY, PROVIDER_DISPATCH, ""),
        "animation": (ANIMATION_ONREADY, ANIMATION_DISPATCH, ""),
    }[args.role]
    program = (PROGRAM_CS.replace("__NS__", ns).replace("__ONREADY__", onready)
               .replace("__DISPATCH__", dispatch).replace("__BUSINESS__", business)
               .replace("__ID__", args.id))
    (out / "Program.cs").write_text(program, encoding="utf-8")

    output_type = "WinExe" if args.role == "animation" else "Exe"
    csproj = f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>{output_type}</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <AssemblyName>{asm}</AssemblyName>
    <RootNamespace>{ns}</RootNamespace>
    <Version>0.0.1</Version>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsAotCompatible>true</IsAotCompatible>
  </PropertyGroup>
  <ItemGroup>
    <None Update="plugin.json" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" />
  </ItemGroup>
</Project>
"""
    (out / f"{ns}.csproj").write_text(csproj, encoding="utf-8")

    readme = f"""# {args.id} · {args.role} 插件

由 saynextor-plugin-dev 技能脚手架生成。骨架已实现握手/心跳/退出/分帧/错误信封；
业务在 TODO 处实现，协议见技能 references/rpc.md 与 references/{args.role}.md。

## 验证

```powershell
dotnet build -c Debug   # 需用户明确要求构建
python <技能>/scripts/probe_plugin.py bin/Debug/net10.0/{asm}.exe --manifest plugin.json
```

放入 `src/{group}/{name}/` 后由 `scripts/publish.cmd -j {args.id}` 发布。
"""
    (out / "README.md").write_text(readme, encoding="utf-8")
    print(f"created {out}")
    for f in sorted(out.iterdir()):
        print("  " + f.name)
    return 0


if __name__ == "__main__":
    sys.exit(main())
