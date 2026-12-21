using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Orca;

/// <summary>12 个工具的目录声明与分发。schema 只用宿主白名单关键字。</summary>
internal static class Tools
{
    internal static async Task<JsonNode?> Dispatch(string name, JsonObject args, CancellationToken ct) => name switch
    {
        "tasks" => await Tasks(args, ct),
        "task_read" => await TaskRead(args, ct),
        "task_show" => await TaskShow(args, ct),
        "task_new" => await TaskNew(args, ct),
        "task_send" => await TaskSend(args, ct),
        "task_wait" => await TaskWait(args, ct),
        "agents" => await Agents(args, ct),
        "worktree_create" => await WorktreeCreate(args, ct),
        "worktree_list" => await WorktreeList(args, ct),
        "worktree_activate" => await WorktreeActivate(args, ct),
        "git" => await Git(args, ct),
        "app" => await App(args, ct),
        "terminal" => await Terminal(args, ct),
        _ => throw new Fault("tool_not_found")
    };

    // ---- 参数校验 helpers ----

    internal static void Keys(JsonObject args, params string[] allowed)
    {
        foreach (var kv in args)
            if (Array.IndexOf(allowed, kv.Key) < 0) throw new Fault("invalid_argument", kv.Key);
    }

    internal static string Str(JsonObject args, string key, int max = 1024)
    {
        var s = args.Need(key);
        if (s.Length > max) throw new Fault("invalid_argument", key);
        return s;
    }

    internal static string? Opt(JsonObject args, string key, int max = 1024)
    {
        if (args[key] is null) return null;
        var s = args.Str(key);
        if (s is null || s.Length == 0 || s.Length > max) throw new Fault("invalid_argument", key);
        return s;
    }

    internal static int Int(JsonObject args, string key, int min, int max, int fallback)
    {
        if (args[key] is null) return fallback;
        if (args[key] is not JsonValue v || !v.TryGetValue<int>(out var n) || n < min || n > max)
            throw new Fault("invalid_argument", key);
        return n;
    }

    internal static bool Flag(JsonObject args, string key)
    {
        if (args[key] is null) return false;
        if (args[key] is not JsonValue v || !v.TryGetValue<bool>(out var b)) throw new Fault("invalid_argument", key);
        return b;
    }

    internal static string Enum(JsonObject args, string key, string[] allowed, string? fallback = null)
    {
        var s = Opt(args, key) ?? fallback ?? throw new Fault("invalid_argument", key);
        if (Array.IndexOf(allowed, s) < 0) throw new Fault("invalid_argument", key);
        return s;
    }

    // ---- A. 监控 ----

    private static async Task<JsonNode> Tasks(JsonObject args, CancellationToken ct)
    {
        Keys(args, "limit");
        int limit = Int(args, "limit", 1, 50, 10);
        var reply = await OrcaRunner.RunAsync(["worktree", "ps", "--limit", limit.ToString()], ct);
        var r = reply.Require();
        var items = new JsonArray();
        foreach (var w in (r["worktrees"] as JsonArray ?? []).OfType<JsonObject>())
            items.Add((JsonNode)(Project.Worktree(w, withAgents: true)));
        return new JsonObject
        {
            ["worktrees"] = items,
            ["totalCount"] = r["totalCount"]?.GetValue<int>() ?? items.Count,
            ["truncated"] = r["truncated"]?.GetValue<bool>() ?? false
        };
    }

    private static async Task<JsonNode> TaskRead(JsonObject args, CancellationToken ct)
    {
        Keys(args, "sessionId", "limit");
        var id = Str(args, "sessionId", 128);
        int limit = Int(args, "limit", 1, 100, 20);
        var reply = await OrcaRunner.RunAsync(["agent", "read", id, "--limit", limit.ToString()], ct);
        var r = reply.Require();
        // 对话条目结构随 agent 类型变化：保留 role/text 投影，未知结构截断透传。
        var entries = new JsonArray();
        if (r["entries"] is JsonArray raw)
        {
            foreach (var e in raw.OfType<JsonObject>().Take(limit))
            {
                var o = new JsonObject();
                Project.Put(o, "role", e["role"]?.GetValue<string>() ?? e["kind"]?.GetValue<string>());
                Project.Put(o, "text", Project.Text(e["text"] ?? e["content"] ?? e["message"], 2000));
                if (o.Count == 0) o["raw"] = Project.Text(e.ToJsonString(), 2000);
                entries.Add((JsonNode)o);
            }
        }
        var result = new JsonObject { ["entries"] = entries };
        Project.Put(result, "state", r["state"]?.GetValue<string>());
        if (entries.Count == 0) result["raw"] = Project.Text(r.ToJsonString(), 8000);
        return result;
    }

    private static async Task<JsonNode> TaskShow(JsonObject args, CancellationToken ct)
    {
        Keys(args, "sessionId");
        var id = Opt(args, "sessionId", 128);
        if (id is null)
        {
            var list = (await OrcaRunner.RunAsync(["agent", "list"], ct)).Require();
            var items = new JsonArray();
            foreach (var a in (list["agents"] as JsonArray ?? []).OfType<JsonObject>().Take(50))
                items.Add((JsonNode)(Project.Agent(a)));
            return new JsonObject { ["agents"] = items };
        }
        var r = (await OrcaRunner.RunAsync(["agent", "show", id], ct)).Require();
        return new JsonObject { ["detail"] = Project.Text(r.ToJsonString(), 8000) };
    }

    // ---- B. 发起 / 追加 ----

    private static async Task<JsonNode> TaskNew(JsonObject args, CancellationToken ct)
    {
        Keys(args, "worktree", "prompt", "agent", "model", "effort");
        var worktree = Str(args, "worktree", 512);
        var prompt = Str(args, "prompt", 8000);
        var agent = Opt(args, "agent", 64);
        var argv = new List<string> { "agent", "launch", "--worktree", worktree, "--prompt", prompt };
        if (agent is not null) { argv.Add("--agent"); argv.Add(agent); }
        if (Opt(args, "model", 128) is string model) { argv.Add("--model"); argv.Add(model); }
        if (Opt(args, "effort", 16) is string effort) { argv.Add("--effort"); argv.Add(effort); }
        var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
        return new JsonObject { ["result"] = Project.Text(r.ToJsonString(), 4000) };
    }

    private static async Task<JsonNode> TaskSend(JsonObject args, CancellationToken ct)
    {
        Keys(args, "sessionId", "text", "now");
        var id = Str(args, "sessionId", 128);
        var text = Str(args, "text", 8000);
        var argv = new List<string> { "agent", "send", id, text };
        if (Flag(args, "now")) argv.Add("--now");
        var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
        // requestId 用于 task_wait；不同版本字段位置可能不同，做兜底搜索。
        string? requestId = r["requestId"]?.GetValue<string>() ?? r["send"]?["requestId"]?.GetValue<string>()
            ?? r["mutation"]?["requestId"]?.GetValue<string>();
        var result = new JsonObject { ["result"] = Project.Text(r.ToJsonString(), 2000) };
        Project.Put(result, "requestId", requestId);
        return result;
    }

    private static async Task<JsonNode> TaskWait(JsonObject args, CancellationToken ct)
    {
        Keys(args, "requestId", "timeoutSeconds");
        var id = Str(args, "requestId", 128);
        int seconds = Int(args, "timeoutSeconds", 1, 25, 20);
        // orca wait 预算必须小于宿主 deadline：给进程收尾留 4 秒余量。
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(seconds * 1000 + 4000);
        var reply = await OrcaRunner.RunAsync(
            ["agent", "wait", id, "--timeout", seconds.ToString()], limit.Token);
        ct.ThrowIfCancellationRequested();
        // timed_out（exit 2）是正常结果：任务仍在执行，可再次调用本工具继续等。
        var r = reply.Ok ? reply.Result as JsonObject ?? new JsonObject() : null;
        var result = new JsonObject
        {
            ["exitCode"] = reply.ExitCode,
            ["state"] = r?["state"]?.GetValue<string>() ?? (reply.ExitCode == 2 ? "timed_out" : reply.Error?.Str("code")),
            ["result"] = Project.Text((r ?? reply.Error)?.ToJsonString(), 2000)
        };
        return result;
    }

    private static async Task<JsonNode> Agents(JsonObject args, CancellationToken ct)
    {
        Keys(args, "agent");
        var agent = Opt(args, "agent", 64);
        if (agent is null)
        {
            var r = (await OrcaRunner.RunAsync(["agent", "installed"], ct)).Require();
            var items = new JsonArray();
            foreach (var a in (r["agents"] as JsonArray ?? []).OfType<JsonObject>())
                items.Add((JsonNode)(new JsonObject
                {
                    ["id"] = a["id"]?.GetValue<string>(),
                    ["name"] = a["name"]?.GetValue<string>(),
                    ["default"] = a["default"]?.GetValue<bool>() ?? false
                }));
            return new JsonObject { ["agents"] = items };
        }
        var m = (await OrcaRunner.RunAsync(["agent", "models", "--agent", agent], ct)).Require();
        var models = new JsonArray();
        foreach (var x in (m["models"] as JsonArray ?? []).OfType<JsonObject>().Take(100))
            models.Add((JsonNode)(new JsonObject
            {
                ["id"] = x["id"]?.GetValue<string>(),
                ["label"] = Project.Text(x["label"], 120),
                ["default"] = x["isDefault"]?.GetValue<bool>() ?? false
            }));
        return new JsonObject { ["agent"] = agent, ["models"] = models };
    }

    // ---- C. 工作树 ----

    private static async Task<JsonNode> WorktreeCreate(JsonObject args, CancellationToken ct)
    {
        Keys(args, "name", "repo", "baseBranch", "agent", "prompt", "model");
        var name = Str(args, "name", 128);
        var repo = Str(args, "repo", 512);
        // 默认跳过 setup 脚本，防止超出宿主 30 秒预算；需要环境初始化时用 terminal 工具补跑。
        var argv = new List<string> { "worktree", "create", "--name", name, "--repo", repo, "--setup", "skip" };
        if (Opt(args, "baseBranch", 256) is string b) { argv.Add("--base-branch"); argv.Add(b); }
        if (Opt(args, "agent", 64) is string agent)
        {
            argv.Add("--agent"); argv.Add(agent);
            if (Opt(args, "prompt", 8000) is string prompt) { argv.Add("--prompt"); argv.Add(prompt); }
            if (Opt(args, "model", 128) is string model) { argv.Add("--model"); argv.Add(model); }
        }
        var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
        var w = r["worktree"] as JsonObject;
        var result = new JsonObject { ["result"] = Project.Text(r.ToJsonString(), 3000) };
        if (w is not null) result["worktree"] = Project.Worktree(w, withAgents: false);
        return result;
    }

    private static async Task<JsonNode> WorktreeList(JsonObject args, CancellationToken ct)
    {
        Keys(args, "repo", "worktree", "limit");
        if (Opt(args, "worktree", 512) is string sel)
        {
            var one = (await OrcaRunner.RunAsync(["worktree", "show", "--worktree", sel], ct)).Require();
            var w = one["worktree"] as JsonObject;
            var result = new JsonObject();
            if (w is not null) result["worktree"] = Project.Worktree(w, withAgents: true);
            else result["result"] = Project.Text(one.ToJsonString(), 4000);
            return result;
        }
        int limit = Int(args, "limit", 1, 100, 30);
        var argv = new List<string> { "worktree", "list", "--limit", limit.ToString() };
        if (Opt(args, "repo", 512) is string repo) { argv.Add("--repo"); argv.Add(repo); }
        var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
        var items = new JsonArray();
        foreach (var w in (r["worktrees"] as JsonArray ?? []).OfType<JsonObject>())
            items.Add((JsonNode)(Project.Worktree(w, withAgents: false)));
        return new JsonObject { ["worktrees"] = items };
    }

    private static async Task<JsonNode> WorktreeActivate(JsonObject args, CancellationToken ct)
    {
        Keys(args, "worktree");
        var sel = Str(args, "worktree", 512);
        var r = (await OrcaRunner.RunAsync(["worktree", "activate", "--worktree", sel], ct)).Require();
        return new JsonObject { ["activated"] = true, ["result"] = Project.Text(r.ToJsonString(), 1000) };
    }

    // ---- D. git（orca CLI 无 commit/push 子命令，解析工作树路径后直接跑 git）----

    private static async Task<JsonNode> Git(JsonObject args, CancellationToken ct)
    {
        Keys(args, "worktree", "action", "message");
        var sel = Str(args, "worktree", 512);
        var action = Enum(args, "action", ["status", "commit", "push", "commit_push"]);
        var shown = (await OrcaRunner.RunAsync(["worktree", "show", "--worktree", sel], ct)).Require();
        var path = (shown["worktree"] as JsonObject)?["path"]?.GetValue<string>()
            ?? throw new Fault("invalid_argument", "worktree");
        path = path.Replace('/', Path.DirectorySeparatorChar);
        if (!Directory.Exists(path)) throw new Fault("invalid_argument", "worktree");

        var steps = new JsonArray();
        async Task<JsonObject> Step(string[] argv)
        {
            var res = await GitRunner.RunAsync(path, argv, ct);
            ct.ThrowIfCancellationRequested();
            var o = new JsonObject
            {
                ["command"] = "git " + string.Join(' ', argv),
                ["exitCode"] = res.TimedOut ? -1 : res.ExitCode,
                ["stdout"] = OrcaRunner.Truncate(res.Stdout, 8000),
                ["stderr"] = OrcaRunner.Truncate(res.Stderr, 2000),
                ["timedOut"] = res.TimedOut
            };
            steps.Add((JsonNode)o);
            return o;
        }

        if (action == "status")
        {
            await Step(["status", "--short", "--branch"]);
            return new JsonObject { ["path"] = path, ["steps"] = steps };
        }

        bool committed = false;
        if (action is "commit" or "commit_push")
        {
            var message = Str(args, "message", 2000);
            // 提交前不构建不编译（全局规范）。add -A 后无暂存变更则跳过 commit。
            await Step(["add", "-A"]);
            var staged = await GitRunner.RunAsync(path, ["diff", "--cached", "--quiet"], ct);
            ct.ThrowIfCancellationRequested();
            if (staged.ExitCode == 0)
                steps.Add((JsonNode)(new JsonObject { ["command"] = "git commit", ["skipped"] = true, ["reason"] = "无变更" }));
            else
            {
                var commit = await Step(["commit", "-m", message]);
                if (commit["exitCode"]!.GetValue<int>() != 0)
                    return new JsonObject { ["path"] = path, ["steps"] = steps, ["ok"] = false };
                committed = true;
            }
        }

        if (action is "push" or "commit_push")
        {
            var push = await Step(["push"]);
            if (push["exitCode"]!.GetValue<int>() != 0)
                return new JsonObject { ["path"] = path, ["steps"] = steps, ["ok"] = false, ["committed"] = committed };
        }
        return new JsonObject { ["path"] = path, ["steps"] = steps, ["ok"] = true, ["committed"] = committed };
    }

    // ---- E. Orca 软件 ----

    private static async Task<JsonNode> App(JsonObject args, CancellationToken ct)
    {
        Keys(args, "action");
        var action = Enum(args, "action", ["status", "open"], "status");
        if (action == "open")
        {
            var opened = await OrcaRunner.RunAsync(["open"], ct);
            if (!opened.Ok) opened.Require();
        }
        var r = (await OrcaRunner.RunAsync(["status"], ct)).Require();
        var app = r["app"] as JsonObject;
        var runtime = r["runtime"] as JsonObject;
        return new JsonObject
        {
            ["appRunning"] = app?["running"]?.GetValue<bool>() ?? false,
            ["runtimeState"] = runtime?["state"]?.GetValue<string>(),
            ["reachable"] = runtime?["reachable"]?.GetValue<bool>() ?? false,
            ["appVersion"] = runtime?["appVersion"]?.GetValue<string>(),
            ["graphState"] = (r["graph"] as JsonObject)?["state"]?.GetValue<string>()
        };
    }

    private static async Task<JsonNode> Terminal(JsonObject args, CancellationToken ct)
    {
        Keys(args, "action", "worktree", "handle", "command", "text", "title", "limit");
        var action = Enum(args, "action", ["create", "send", "read", "close", "list"]);
        switch (action)
        {
            case "create":
            {
                var worktree = Str(args, "worktree", 512);
                var argv = new List<string> { "terminal", "create", "--worktree", worktree };
                if (Opt(args, "title", 128) is string title) { argv.Add("--title"); argv.Add(title); }
                if (Opt(args, "command", 8000) is string command) { argv.Add("--command"); argv.Add(command); }
                var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
                var t = r["terminal"] as JsonObject;
                return new JsonObject
                {
                    ["handle"] = t?["handle"]?.GetValue<string>(),
                    ["title"] = t?["title"]?.GetValue<string>()
                };
            }
            case "send":
            {
                var handle = Str(args, "handle", 128);
                var text = Str(args, "text", 8000);
                var r = (await OrcaRunner.RunAsync(
                    ["terminal", "send", "--terminal", handle, "--text", text, "--enter"], ct)).Require();
                var send = r["send"] as JsonObject;
                return new JsonObject
                {
                    ["accepted"] = send?["accepted"]?.GetValue<bool>() ?? false,
                    ["requestId"] = send?["prompt"]?["requestId"]?.GetValue<string>()
                };
            }
            case "read":
            {
                var handle = Str(args, "handle", 128);
                int limit = Int(args, "limit", 1, 200, 40);
                var r = (await OrcaRunner.RunAsync(
                    ["terminal", "read", "--terminal", handle, "--limit", limit.ToString()], ct)).Require();
                var t = r["terminal"] as JsonObject;
                var lines = new JsonArray();
                foreach (var l in (t?["tail"] as JsonArray ?? []).OfType<JsonValue>())
                    lines.Add((JsonNode)(OrcaRunner.Truncate(l.GetValue<string>(), 1000)));
                return new JsonObject
                {
                    ["status"] = t?["status"]?.GetValue<string>(),
                    ["lines"] = lines,
                    ["truncated"] = t?["truncated"]?.GetValue<bool>() ?? false
                };
            }
            case "close":
            {
                var handle = Str(args, "handle", 128);
                var r = (await OrcaRunner.RunAsync(["terminal", "close", "--terminal", handle], ct)).Require();
                return new JsonObject { ["closed"] = true, ["ptyKilled"] = (r["close"] as JsonObject)?["ptyKilled"]?.GetValue<bool>() ?? false };
            }
            default: // list
            {
                var argv = new List<string> { "terminal", "list" };
                if (Opt(args, "worktree", 512) is string worktree) { argv.Add("--worktree"); argv.Add(worktree); }
                var r = (await OrcaRunner.RunAsync([.. argv], ct)).Require();
                var items = new JsonArray();
                foreach (var t in (r["terminals"] as JsonArray ?? []).OfType<JsonObject>().Take(50))
                    items.Add((JsonNode)(new JsonObject
                    {
                        ["handle"] = t["handle"]?.GetValue<string>(),
                        ["title"] = Project.Text(t["title"], 120),
                        ["status"] = t["status"]?.GetValue<string>(),
                        ["worktree"] = Project.Text(t["worktreeId"], 160)
                    }));
                return new JsonObject { ["terminals"] = items };
            }
        }
    }
}
