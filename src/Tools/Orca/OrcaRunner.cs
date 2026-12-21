using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Orca;

/// <summary>一次 orca CLI 调用的解析结果。Ok=false 时 Error 携带 orca 的错误对象。</summary>
internal sealed record OrcaReply(bool Ok, int ExitCode, JsonNode? Result, JsonObject? Error, string Raw)
{
    /// <summary>把 orca 错误映射为统一错误码；selector/参数类错误归 invalid_argument。</summary>
    public JsonObject Require()
    {
        if (Ok) return Result as JsonObject ?? new JsonObject();
        var code = Error?.Str("code") ?? "internal_error";
        var mapped = code switch
        {
            "selector_ambiguous" or "selector_not_found" or "invalid_selector" or "invalid_argument"
                or "not_found" or "worktree_not_found" or "agent_not_found" or "terminal_not_found" => "invalid_argument",
            "runtime_unreachable" or "runtime_not_running" or "app_not_running" => "unavailable",
            "busy" => "busy",
            "timeout" or "timed_out" => "timeout",
            _ => "internal_error"
        };
        var fault = new Fault(mapped, code);
        throw fault;
    }
}

/// <summary>直接调用 orca.exe（不经 Shell），解析 --json 输出；复用 Command 的进程树终止与解码。</summary>
internal static class OrcaRunner
{
    private static string? cached;

    internal static string Resolve()
    {
        if (cached is not null) return cached;
        // 测试钩子：仅测试设置，正常部署走 PATH。
        var env = Environment.GetEnvironmentVariable("SAYNEXTOR_ORCA_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return cached = env;
        var found = CommandRunner.FindOnPath("orca");
        if (found is null) throw new Fault("unavailable", "orca");
        // Windows 上 PATH 可能先命中 orca.cmd；优先同目录 orca.exe，避免 Shell 包装。
        if (OperatingSystem.IsWindows() && found.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            var exe = Path.ChangeExtension(found, ".exe");
            if (File.Exists(exe)) found = exe;
            else throw new Fault("unavailable", "orca");
        }
        return cached = found;
    }

    /// <summary>运行 orca 子命令。arguments 不含 "orca" 与 "--json"（自动追加）。</summary>
    internal static async Task<OrcaReply> RunAsync(string[] arguments, CancellationToken ct, string? workingDirectory = null)
    {
        var exe = Resolve();
        var argv = new string[arguments.Length + 1];
        arguments.CopyTo(argv, 0);
        argv[^1] = "--json";
        var result = await CommandRunner.RunAsync(exe, argv,
            workingDirectory ?? Environment.CurrentDirectory, null, ct);
        ct.ThrowIfCancellationRequested();
        if (result.TimedOut) throw new Fault("timeout", "orca");
        return Parse(result);
    }

    internal static OrcaReply Parse(CommandResult result)
    {
        var text = result.Stdout.TrimStart('\uFEFF').Trim();
        if (text.Length == 0)
            return new OrcaReply(false, result.ExitCode, null,
                new JsonObject { ["code"] = "empty_output", ["message"] = Truncate(result.Stderr, 400) }, result.Stderr);
        try
        {
            var node = JsonNode.Parse(text);
            if (node is JsonObject o)
            {
                bool ok = o["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                return new OrcaReply(ok, result.ExitCode, o["result"], o["error"] as JsonObject, text);
            }
        }
        catch (System.Text.Json.JsonException) { }
        return new OrcaReply(false, result.ExitCode, null,
            new JsonObject { ["code"] = "bad_output", ["message"] = Truncate(text, 400) }, text);
    }

    internal static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>在指定目录直接运行 git（orca CLI 无 commit/push 子命令）。</summary>
internal static class GitRunner
{
    internal static async Task<CommandResult> RunAsync(string workingDirectory, string[] arguments, CancellationToken ct)
    {
        var git = CommandRunner.FindOnPath("git") ?? throw new Fault("unavailable", "git");
        // git 输出统一 UTF-8，避免本地化消息乱码。
        var argv = new string[arguments.Length + 2];
        argv[0] = "-c"; argv[1] = "i18n.logOutputEncoding=utf-8";
        arguments.CopyTo(argv, 2);
        return await CommandRunner.RunAsync(git, argv, workingDirectory, null, ct);
    }
}

/// <summary>输出投影：白名单字段 + 文本截断，保证回复帧远低于 1 MiB。</summary>
internal static class Project
{
    public const int TextCap = 500;
    public const int PreviewCap = 200;

    public static string? Text(JsonNode? node, int cap = TextCap) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0
            ? OrcaRunner.Truncate(s, cap) : null;

    public static void Put(JsonObject o, string key, JsonNode? value)
    {
        if (value is not null) o[key] = value;
    }

    public static JsonObject Agent(JsonObject a)
    {
        var o = new JsonObject();
        Put(o, "sessionId", a["orcaSessionId"]?.GetValue<string>());
        Put(o, "kind", a["kind"]?.GetValue<string>());
        Put(o, "agent", a["agent"]?.GetValue<string>() ?? a["agentType"]?.GetValue<string>());
        Put(o, "state", a["state"]?.GetValue<string>());
        Put(o, "title", Text(a["title"] ?? a["conversationName"], 120));
        Put(o, "prompt", Text(a["prompt"], 200));
        Put(o, "lastMessage", Text(a["lastAssistantMessage"]));
        Put(o, "repo", a["repo"]?.GetValue<string>());
        Put(o, "workspace", a["workspace"]?.GetValue<string>());
        if (a["updatedAt"] is JsonValue t && t.TryGetValue<long>(out var ms))
            o["updatedAt"] = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("yyyy-MM-dd HH:mm:ss");
        return o;
    }

    public static JsonObject Worktree(JsonObject w, bool withAgents)
    {
        var o = new JsonObject();
        Put(o, "repo", w["repo"]?.GetValue<string>());
        Put(o, "name", w["displayName"]?.GetValue<string>());
        Put(o, "path", w["path"]?.GetValue<string>());
        Put(o, "branch", (w["branch"]?.GetValue<string>() ?? "").Replace("refs/heads/", ""));
        Put(o, "status", w["workspaceStatus"]?.GetValue<string>());
        Put(o, "isMain", w["isMainWorktree"]?.GetValue<bool>());
        Put(o, "terminals", w["liveTerminalCount"]?.GetValue<int>());
        Put(o, "comment", Text(w["comment"], 200));
        Put(o, "preview", Text(w["preview"], PreviewCap));
        // ps 输出带 address.worktree；list 输出只有 identity.key，两者都是合法 selector。
        var selector = w["address"]?["worktree"]?.GetValue<string>()
            ?? (w["identity"]?["key"] is JsonValue k && k.TryGetValue<string>(out var key) ? "identity:" + key : null)
            ?? (w["path"] is JsonValue p && p.TryGetValue<string>(out var path) ? "path:" + path : null);
        Put(o, "selector", Text(selector, 160));
        if (withAgents && w["agents"] is JsonArray agents)
        {
            var list = new JsonArray();
            foreach (var a in agents.OfType<JsonObject>().Take(10)) list.Add((JsonNode)Agent(a));
            o["agents"] = list;
        }
        return o;
    }
}
