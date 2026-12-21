# MCP 工具接入（mcp 插件运维与 AI 快速添加）

对齐源码：`src/Tools/Mcp/{Program,McpConfig,McpConfigValidator,McpConfigStore,McpConfigWatcher,McpServerManager,McpToolCatalog}.cs`。先读 `rpc.md` 与 `tools.md`。本文所有行为均已实测（CLI help/add/list/remove、worker 目录上报、运行中热重载、tool.invoke 回环）。

## 1. 双模式入口

`mcp.tools[.exe]` 一个二进制两种模式：

- **无参数** = RPC worker，由宿主启动（stdio JSON Lines，见 tools.md）。不要手动无参运行后当 CLI 用。
- **带参数** = 配置管理 CLI，独立进程，直接读写配置文件，不需要宿主或 worker 在运行。

## 2. CLI 命令表（实测退出码）

| 命令 | 作用 | 退出码 |
|---|---|---|
| `mcp.tools.exe list` | 列出配置：`<id>\t<displayName>\t<enabled>` 每行一条；坏文件追加 `diagnostic\t<errorCode>` | 0 |
| `mcp.tools.exe add <jsonFile>` | 校验并写入一个 server 配置（同 id 覆盖） | 0 成功 / 2 invalid_config / 1 IO/JSON 错误 |
| `mcp.tools.exe remove <id>` | 删除配置 | 0 / 1 not_found |
| `mcp.tools.exe reload` | **未实现**：恒回 `unsupported: provider_not_running` | 3 |
| `mcp.tools.exe help`（也 `--help`/`-h`） | 完整帮助到 stdout：命令、配置字段、退出码、热重载说明 | 0 |
| 其他未知命令 | 打印 usage 到 stderr | 2 |

- **help 已实现**（2026-12-21）：`help`/`--help`/`-h` 输出完整帮助到 stdout、退出码 0，不触碰配置目录；带多余参数（如 `help extra`）仍走 usage 退出码 2。
- 错误码走 stderr 单行：`invalid_config` / `invalid_json` / `access_denied` / `unsupported_format` / `io_error` / `not_found`。
- 配置落在 **exe 所在目录** `data/mcp/<id>.json`（`AppContext.BaseDirectory`，与工作目录无关）。发布版即 `plugins/mcp/<RID>/data/mcp/`。

## 3. 配置 JSON 字段（McpConfigValidator 实测规则）

```json
{"Version":1,"Id":"my-server","DisplayName":"我的 MCP","Enabled":true,
 "Transport":"stdio","Command":"python","Arguments":["-X","utf8","server.py"],
 "WorkingDirectory":null,"Environment":{"KEY":"value"}}
```

| 字段 | 规则 |
|---|---|
| Version | 必须 1 |
| Id | `^[a-z][a-z0-9-]*$`；文件名必须 `<Id>.json`，否则 worker 报 identity_mismatch |
| DisplayName | 非空 |
| Enabled | 布尔；false 的 server 不启动 |
| Transport | `stdio` 或 `http`（区分大小写） |
| Command | stdio 必填（可执行名或路径） |
| Url | http 必填，绝对 http/https |
| Authorization | http 可选 Bearer token；不写日志不回显 |
| Arguments | 字符串数组，可省略（Normalize 补默认） |
| WorkingDirectory / Environment | 可选 |

## 4. AI 快速添加流程（推荐路径）

```powershell
# 1. 写配置 JSON 到临时文件（字段见上表）
# 2. add（独立 CLI，无需宿主运行）
& <mcp.tools.exe> add <jsonFile>     # 期待 stdout "added"、退出码 0
& <mcp.tools.exe> list               # 确认出现 <id>
# 3. 生效路径二选一：
#    a) worker 已在运行：McpConfigWatcher 监听 data/mcp/*.json，300ms 防抖后自动热重载，
#       tools.catalog revision 递增（实测 rev1→rev2），无需任何命令。
#    b) worker 未运行：宿主工具插件页启用 mcp 后，下次启动/会话自动加载。
# 4. 宿主侧前提：设置页「工具插件」启用 mcp（Prefs.EnabledTools），否则目录不进会话。
```

- **不要用 `reload` 命令**（未实现，恒退出码 3）；热重载靠文件监听自动完成。
- 会话中新增工具：宿主 ToolScope 合并目录 → `session.tools` 下发 Provider；MOSS 支持 `session.update` 热更新（实测代码路径），上游不支持时下次会话生效。
- 删除同理：`remove <id>` 后 watcher 自动收缩目录；宿主停用插件立即 `tool_disabled`。

## 5. 工具命名与路由（实测）

- worker 把 MCP 工具编码为本地名 `mcp_<len>_<serverId 连字符转下划线>_<原工具名>`（长度前缀保证可逆），如 server `mini` 的 `echo` → `mcp_4_mini_echo`。
- 宿主再加插件前缀，模型最终看到 `mcp.mcp_4_mini_echo`。
- 非法工具名（不匹配 `^[A-Za-z][A-Za-z0-9_]*$`）被静默丢弃；同 server 内重名 → 整个 server 组被拒（diagnostic duplicate_tool_name）。
- server 启动/发现失败只记 diagnostic（server_start_or_discovery_failed），**不影响其他 server**，worker 照常上报其余目录。

## 6. 已验证行为与已知边界

实测通过：CLI add/list/remove、非法配置拒绝（退出码 2）、worker 空目录合法上报、真实 MCP stdio server 发现与 `tool.invoke` 回环、运行中 add 触发热重载（revision 递增）、shutdown 干净退出。

边界（如实告知）：
- `reload` CLI 未实现（恒 3）；help 子命令已实现（stdout、退出码 0）。
- 空目录是合法状态：未配置任何 server 时 `tools.catalog items:[]`，不是故障。
- CLI 与 worker 各自独立读配置；CLI 修改后 worker 靠 watcher 感知，若 watcher 溢出（watcher_overflow）需重启 worker。
- http transport 的 Authorization 为明文存储于配置文件，与 MOSS 密钥同策略；不随包分发 data/。