# orca · Orca 任务编排工具插件

`tools` 角色插件。封装本机 Orca CLI（实测 v1.4.311）：监控正在执行的任务、发起新任务、管理工作树、git 提交推送、操作 Orca 软件与终端。直接调用 `orca.exe --json`（不经 Shell），解析后按白名单投影裁剪返回。

宿主对模型暴露为 `orca.tasks`、`orca.task_new` 等 13 个工具。

## 前提

- 本机已安装 Orca 且 `orca` 在 PATH（Windows 优先解析同目录 `orca.exe`，避免 `.cmd` Shell 包装）。
- Orca runtime 需在运行；未运行时工具返回 `unavailable`，先调 `orca.app {action:"open"}`。
- git 操作需要 `git` 在 PATH。
- 测试钩子 `SAYNEXTOR_ORCA_EXE` 可指定 orca 可执行文件路径（仅测试设置）。

## 工具（13 个）

| 工具 | 底层命令 | 说明 |
|---|---|---|
| `tasks` | `worktree ps --limit N` | 任务总裁览：工作树 + agent 会话（sessionId/state/prompt/最后回复摘要）。语音播报首选 |
| `task_read` | `agent read <id> --limit N` | 读任务对话记录；state=working 表示最新轮未完成 |
| `task_show` | `agent show <id>` / `agent list` | 单会话详情；无 id 列全部会话 |
| `task_new` | `agent launch --worktree --prompt [--agent --model --effort]` | 在已有工作树发起新任务，立即返回 |
| `task_send` | `agent send <id> <text> [--now]` | 追加消息，返回 requestId；now=true 打断当前轮 |
| `task_wait` | `agent wait <requestId> --timeout ≤25` | 轮询等待；timed_out 是 result，可反复调 |
| `agents` | `agent installed` / `agent models --agent` | 查可用 agent 与模型 ID |
| `worktree_create` | `worktree create --name --repo --setup skip [--agent --prompt]` | 建工作树可同时带起任务；默认跳过 setup 防超预算 |
| `worktree_list` | `worktree list [--repo]` / `worktree show --worktree` | 列表/详情；返回 selector 可直接复用 |
| `worktree_activate` | `worktree activate --worktree` | 让 Orca 打开某工作树（切换界面） |
| `git` | `worktree show` 解析路径 → 直接 `git status/add/commit/push` | action=status/commit/push/commit_push；提交前不构建不编译；无变更跳过 commit |
| `app` | `status` / `open` | 查询/启动 Orca |
| `terminal` | `terminal create/send/read/close/list` | 长命令（>30s 构建发布）走这里：create → 定期 read 直到 exited |

## 关键设计

- **30 秒预算**：宿主 `tool.invoke` 上限 30s。`task_wait` 的 timeoutSeconds 上限 25（留收尾余量）；`worktree_create` 默认 `--setup skip`；更长操作拆成"发起 + 轮询"（send→wait、terminal create→read）。
- **selector 直通**：`name:xxx`、`branch:xxx`、`path:E:/repo`、`identity:wt2:...`、`active` 原样传给 orca。`tasks`/`worktree_list` 返回的 `selector` 字段已按输出形态选好（ps 用 address.worktree，list 回退 identity:/path:）。
- **输出投影**：白名单字段 + 文本截断（回复摘要 500 字、preview 200 字、对话条目 2000 字），实测 tasks 3 工作树帧约 4 KB，远低于 1 MiB 协议上限。
- **错误映射**：orca 的 selector_ambiguous/not_found 等归 `invalid_argument`（details.field 保留原错误码）；runtime 不可达归 `unavailable`；CLI 超时归 `timeout`。`task_wait` 的 timed_out（exit 2）与 git 非零退出都是 result 不是 error。
- **git 方案**：orca CLI 无 commit/push 子命令，`worktree show` 解析 selector→path 后直接跑 git（`-c i18n.logOutputEncoding=utf-8`）。push 失败（凭据/网络）如实返回 stderr 不重试。
- **破坏性操作不提供**：worktree rm、terminal close --all、orchestration reset 不在目录内。

## 协议

- 握手后主动上报 `tools.catalog`，revision 固定 1（目录静态）。
- `inputSchema` 只用宿主白名单关键字；参数白名单/范围在执行时自行校验。
- stdout 只走协议帧；orca/git 子进程输出全部重定向，超时结束整棵进程树（JobObject）。
- 在途 `tool.invoke` ≥ 32 回 `busy`。`plugin.shutdown` 先回 `{}` 再退出；stdin EOF 静默退出（退出码 0）。
- 输出解码复用 Command 的 UTF-8 优先/Windows ANSI 回退策略。

## 本地验证

```powershell
# 协议级回归（模拟宿主，无需 Orca 运行）
python docs/skills/saynextor-plugin-dev/scripts/probe_plugin.py src/Tools/Orca/bin/Debug/net10.0/orca.tools.exe --manifest src/Tools/Orca/plugin.json

# 功能回归（需本机 Orca 运行中；只读实测 + terminal 全生命周期 + 参数校验，25 项）
python tests/Integration/ToolsLink/orca-protocol-check.py src/Tools/Orca/bin/Debug/net10.0/orca.tools.exe
```

## 边界

- 不做权限约束（与 command 插件一致）；不可逆操作的确认由系统提示词制度约束（push 前应获用户同意）。
- `task_new`/`task_send` 的 prompt/text 上限 8000 字符；更长任务书建议先写文件再让 agent 读。
- `agent read` 条目结构随 agent 类型变化，未识别结构以截断 raw 透传。
- 远程 Orca（--environment/--pairing-code）暂不支持，仅本机 local。
- browser/computer-use/orchestration/automations 等 Orca 能力不在 v1 范围。
