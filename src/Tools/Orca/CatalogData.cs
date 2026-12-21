using System.Text.Json.Nodes;

namespace Netor.Saynextor.Tools.Orca;

/// <summary>tools.catalog 目录：13 个工具，静态 revision=1。schema 只用宿主白名单关键字。</summary>
internal static class CatalogData
{
    private static JsonObject Schema(JsonObject properties, params string[] required)
    {
        var s = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["additionalProperties"] = false
        };
        if (required.Length > 0) s["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray());
        return s;
    }

    private static JsonObject S(string description) => new() { ["type"] = "string", ["description"] = description };
    private static JsonObject I(string description) => new() { ["type"] = "integer", ["description"] = description };
    private static JsonObject B(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Tool(string name, string description, JsonObject schema) => new()
    {
        ["name"] = name, ["description"] = description, ["inputSchema"] = schema
    };

    internal static JsonArray Items() =>
    [
        (JsonNode)Tool("tasks",
            "总览 Orca 正在执行的任务：每个工作树的仓库、分支、路径、状态和其上 agent 会话（sessionId、state、原始指令、最后回复摘要）。" +
            "语音播报任务进度的首选入口。state 为 working 表示仍在执行，done 表示已结束。limit 缺省 10，最多 50。",
            Schema(new JsonObject { ["limit"] = I("返回工作树数量上限，1 到 50，缺省 10") })),

        (JsonNode)Tool("task_read",
            "读取某个任务会话的对话记录（最新 N 条，含助手回复全文摘要）。sessionId 从 tasks 或 task_show 获得。" +
            "返回 state 为 working 表示最新一轮未完成，回复可能还没出来。limit 缺省 20，最多 100。",
            Schema(new JsonObject
            {
                ["sessionId"] = S("任务的 Orca 会话 ID（orca_session_id），从 tasks 工具获得"),
                ["limit"] = I("读取最新条目数，1 到 100，缺省 20")
            }, "sessionId")),

        (JsonNode)Tool("task_show",
            "查询任务会话状态。给 sessionId 时返回该会话详情（在哪个工作树、什么状态）；不给时列出全部会话（sessionId、agent、state、标题、最后回复摘要）。",
            Schema(new JsonObject { ["sessionId"] = S("可选，任务的 Orca 会话 ID；缺省列出全部会话") })),

        (JsonNode)Tool("task_new",
            "在已有工作树里发起一个新的 agent 任务。worktree 用 selector（如 name:分支名、path:路径、branch:分支，从 tasks/worktree_list 获得）。" +
            "agent 缺省用 Orca 默认（本机 codex），可用 agents 工具查询。prompt 是任务指令全文。立即返回，不等待完成；用 tasks/task_read 跟进。",
            Schema(new JsonObject
            {
                ["worktree"] = S("工作树 selector，如 name:xxx、branch:xxx、path:E:/repo"),
                ["prompt"] = S("任务指令全文，1 到 8000 字符"),
                ["agent"] = S("可选 agent ID，如 codex、claude、gemini；缺省用 Orca 默认"),
                ["model"] = S("可选模型 ID，从 agents 工具查询"),
                ["effort"] = S("可选推理力度，如 low、medium、high")
            }, "worktree", "prompt")),

        (JsonNode)Tool("task_send",
            "给已有任务会话追加一条消息（继续指挥正在跑或已结束的 agent）。立即返回 requestId，不等待回复；" +
            "用 task_wait 等待本轮结束，再用 task_read 读回复。now 为 true 时打断当前轮立即插入（慎用）。",
            Schema(new JsonObject
            {
                ["sessionId"] = S("任务的 Orca 会话 ID"),
                ["text"] = S("消息全文，1 到 8000 字符"),
                ["now"] = B("true 表示打断当前轮立即插入；缺省 false 排队")
            }, "sessionId", "text")),

        (JsonNode)Tool("task_wait",
            "等待 task_send 发起的那一轮结束。requestId 从 task_send 返回值获得。" +
            "state 为 done 表示已结束（outcome success 才算成功回答）；timed_out 表示仍在执行，可再次调用继续等。" +
            "timeoutSeconds 缺省 20，最多 25（受宿主 30 秒预算限制）。结束后用 task_read 读回复。",
            Schema(new JsonObject
            {
                ["requestId"] = S("task_send 返回的 requestId"),
                ["timeoutSeconds"] = I("本次等待秒数，1 到 25，缺省 20")
            }, "requestId")),

        (JsonNode)Tool("agents",
            "查询本机可用 agent 与模型。不给 agent 参数时列出已安装的 agent CLI（id、名称、是否默认）；" +
            "给 agent（如 codex）时列出该 agent 可用的模型 ID。",
            Schema(new JsonObject { ["agent"] = S("可选 agent ID；给出时查该 agent 的模型列表") })),

        (JsonNode)Tool("worktree_create",
            "创建新的 Orca 工作树（git worktree），可同时带起一个 agent 任务。repo 用 selector（name:仓库名 或 path:路径）。" +
            "默认跳过环境 setup 脚本以保证 30 秒内返回；需要初始化时用 terminal 工具补跑。" +
            "破坏性操作（删除工作树）本插件不提供。",
            Schema(new JsonObject
            {
                ["name"] = S("新工作树名称（通常也是分支名），1 到 128 字符"),
                ["repo"] = S("仓库 selector，如 name:Netor.Futures 或 path:E:/Netor.me/Netor.Futures"),
                ["baseBranch"] = S("可选基线分支，缺省仓库默认分支"),
                ["agent"] = S("可选，创建工作树后立即启动的 agent ID"),
                ["prompt"] = S("可选，随 agent 启动的任务指令"),
                ["model"] = S("可选模型 ID")
            }, "name", "repo")),

        (JsonNode)Tool("worktree_list",
            "列出 Orca 管理的工作树，或查看单个详情。给 worktree selector 时返回该工作树详情（含 agent 会话）；" +
            "否则列出全部（可按 repo 过滤）。返回的 selector 字段可直接用于其他工具。",
            Schema(new JsonObject
            {
                ["repo"] = S("可选仓库 selector 过滤"),
                ["worktree"] = S("可选工作树 selector；给出时查单个详情"),
                ["limit"] = I("列表数量上限，1 到 100，缺省 30")
            })),

        (JsonNode)Tool("worktree_activate",
            "让 Orca 软件打开并显示某个工作树（切换用户正在看的界面）。worktree 用 selector。",
            Schema(new JsonObject { ["worktree"] = S("工作树 selector") }, "worktree")),

        (JsonNode)Tool("git",
            "在工作树里执行 git 操作。action=status 查看变更；commit 提交全部变更（需 message，无变更自动跳过）；" +
            "push 推送当前分支；commit_push 先提交再推送。提交前不做任何构建编译。" +
            "每步返回 exitCode/stdout/stderr，失败如实返回不重试。push 属外发操作，执行前应获得用户同意。",
            Schema(new JsonObject
            {
                ["worktree"] = S("工作树 selector，如 name:xxx、path:E:/repo"),
                ["action"] = S("status、commit、push、commit_push 之一"),
                ["message"] = S("提交说明，action 为 commit 或 commit_push 时必填")
            }, "worktree", "action")),

        (JsonNode)Tool("app",
            "查询或启动 Orca 软件。action=status（缺省）返回 app 是否运行、runtime 是否就绪；" +
            "action=open 启动 Orca 并等待就绪。其他工具报 unavailable 时先调用本工具 open。",
            Schema(new JsonObject { ["action"] = S("status 或 open，缺省 status") })),

        (JsonNode)Tool("terminal",
            "操作 Orca 管理的终端，适合跑超过 30 秒的长命令（构建、发布）。" +
            "action=create 在工作树建终端（可带 command 立即执行），返回 handle；" +
            "send 向终端发送文本并回车；read 读最新输出（status 为 exited 表示命令已结束）；close 关闭终端；list 列出终端。" +
            "长命令流程：create → 定期 read 直到 exited。",
            Schema(new JsonObject
            {
                ["action"] = S("create、send、read、close、list 之一"),
                ["worktree"] = S("create/list 时的工作树 selector"),
                ["handle"] = S("send/read/close 时的终端 handle，从 create 或 list 获得"),
                ["command"] = S("create 时可选的立即执行命令"),
                ["text"] = S("send 时发送的文本，自动附加回车"),
                ["title"] = S("create 时可选的终端标题"),
                ["limit"] = I("read 时返回行数，1 到 200，缺省 40")
            }, "action"))
    ];
}
