# MCP Provider 设计与执行方案

## 1. 目标与边界

本方案实现 `src/Tools/Mcp`，将多个 MCP Server 聚合为一个 Tools 插件，复用现有 Tools 插件协议和 Host `ToolScope`。主程序不实现 MCP 协议、不选择 MCP 工具、不决定调用顺序，也不改写调用参数和结果；主程序只负责现有协议下的工具目录同步与调用透传。

MCP Provider 负责：

- 读取启动目录下的 MCP 配置；
- 管理 MCP Server 的启动、连接、重载和退出；
- 完成 MCP 初始化和工具发现；
- 将 MCP 工具映射为现有 Tools 目录；
- 根据工具名称路由调用；
- 将参数、结果、错误、超时和取消在两套协议之间转换；
- 隔离单个 MCP Server 的故障。

不在本阶段实现：语音侧的管理工具、额外权限审批、调用策略、任务调度器、结果缓存、工具内容缓存和主程序侧 MCP 协议代码。

> 2026-12-22 更新：宿主已新增「MCP 设置」页面（一级导航，仅在 mcp 工具已安装且启用时显示）。宿主仍不读写 MCP 配置文件、不实现 MCP 协议，只通过 `mcp.tools` 的 CLI（`list`/`show`/`add`/`remove`/`test`）管理配置并展示结果。

## 2. 调用原则

调用链固定为：

```text
AI 模型 → 语音 Provider → Host tool.request → MCP Tools Provider → MCP Server
```

Host 仅透传当前工具调用。调用哪一个工具、调用参数、是否并行或串行、是否继续调用，由 AI 模型决定。MCP Provider 不增加跨 Server 的串行队列、不合并调用、不重试业务调用、不改变 AI 的调用决策。

MCP Provider 只对单个 MCP Server 的底层连接执行协议所需的串行写入和响应匹配，避免同一 stdio/WebSocket 连接上的 JSON-RPC 帧交叉；不同 Server 之间不互相阻塞。

## 3. 配置与管理

配置保存在配置根下的 `data/mcp/`。配置根优先取环境变量 `SAYNEXTOR_DATA_ROOT`，其次按标准布局 `<host>/plugins/<id>/<rid>/` 推导出的宿主目录，最后回退到 `AppContext.BaseDirectory`。宿主启动时设置 `SAYNEXTOR_DATA_ROOT=宿主目录`，worker 与 CLI 继承同一变量，因此发布版与调试版的配置都在宿主目录 `data/mcp/`，不随插件包更新丢失：

```text
<root>/data/mcp/
```

旧版本写在插件目录 `data/mcp/` 的配置，在 worker 或 CLI 启动时自动迁移到 `<root>/data/mcp/`（目标已存在则不覆盖）。

MCP Provider 支持保存多个 MCP 配置。每个 MCP 使用一个独立配置文件，文件名使用稳定的 `serverId`，例如：

```text
AppContext.BaseDirectory/data/mcp/github.json
AppContext.BaseDirectory/data/mcp/filesystem.json
```

单个 MCP 配置文件示例：

```json
{
  "version": 1,
  "id": "github",
  "displayName": "GitHub",
  "enabled": true,
  "transport": "stdio",
  "command": "npx",
  "arguments": ["-y", "example-mcp-server"],
  "workingDirectory": null,
  "environment": {}
}
```

CLI 负责配置管理：添加、修改、删除、列出、测试和触发重载。CLI 是同一 `mcp.tools.exe` 的配置管理命令模式；宿主「MCP 设置」页也调用它（`list`/`show`/`add`/`remove`/`test`），宿主本身不读写配置文件；CLI 参数模式不启动 Tools RPC，直接复用相同配置存储代码和 `AppContext.BaseDirectory/data/mcp` 路径。添加多个 MCP 时生成多个独立文件；修改和删除只影响对应 `serverId` 的文件。MCP Provider 不提供配置编辑工具，不让语音模型修改 MCP 配置。

配置校验要求：

- `version` 必须受支持；
- `id` 是稳定路由标识，不能为空且不能重复；
- `id` 必须与配置文件名一致，防止文件与路由身份错配；
- `displayName` 仅用于展示，不参与路由；
- `command`、参数、工作目录和环境变量按结构化字段保存；
- 单个配置文件损坏时只标记对应 MCP 无效，不阻塞其他 MCP；`AppContext.BaseDirectory/data/mcp` 目录不可读时按整体配置错误处理；
- 配置读取失败必须返回可诊断的摘要，不记录密钥和环境变量值；
- 非 JSON 配置文件、临时文件和未知扩展名不参与加载。

Provider 扫描 `AppContext.BaseDirectory/data/mcp` 中的配置文件，目录中的每个有效文件代表一个 MCP；不使用单一聚合配置文件。
## 4. 启动清缓存与重载

本节中清理范围仅限内存运行态，不删除配置文件或用户数据。

### 4.1 启动清缓存

Provider 启动时先清理所有内存中的 MCP 状态，再读取配置。MCP 配置文件是持久化配置，但当前阶段不做持久化工具目录缓存，因此“清缓存”定义为：

- 清空 Server 实例表；
- 清空工具目录和公开名称映射；
- 清空 MCP request 映射；
- 清空上一代连接的取消源和错误状态；
- 不复用上一次运行留下的工具目录；
- 重新启动 Server、初始化并发现工具后，才发布新的完整 `tools.catalog`。

不得在清理后继续向 Host 暴露旧工具。新的目录使用新的 generation/revision 发布。

### 4.2 必需的 reload 机制

Provider 必须支持运行中重载，且重载必须是“先清旧、再建新”的完整快照流程：

1. 收到配置变化或显式 reload 请求；配置目录 watcher 必须能触发 reload；独立 CLI 的显式 reload 需通过本机控制接口触发，并由实现步骤定下 IPC 形式（不得通过语音工具调用）；
2. 合并短时间内的重复触发，避免重复重载；
3. 标记旧 generation 为 draining；
4. 停止旧 Server 连接，取消其未完成 MCP 请求；
5. 清空旧工具目录、名称映射和 request 映射；
6. 读取并校验 `AppContext.BaseDirectory/data/mcp/*.json`；
7. 启动新的 Server 并重新完成初始化、工具发现；
8. 生成新的完整目录并发送 `tools.catalog`；
9. 新目录生效后，旧 generation 不得再接受调用。

Provider 监听自身 `AppContext.BaseDirectory/data/mcp` 目录，采用 `FileSystemWatcher` 配合短 debounce；CLI 写入对应 MCP 文件时使用临时文件加原子替换，避免 Provider 读到半截 JSON。Provider 通过 Windows Named Pipe 提供显式 reload 控制通道；管道名由规范化 Provider 安装目录 SHA-256 确定，仅允许当前用户访问。CLI 可请求当前运行实例立即重载，不依赖等待文件事件；Provider 未运行时 CLI 明确返回 `provider_not_running`。新建、修改和删除文件都触发 reload。若配置变化后新配置无效，Provider 保留“无旧工具、明确错误”的状态，不能继续使用与配置不一致的旧工具。

重载期间不强行等待正在执行的调用；旧调用按取消/断连结果结束，新调用只能使用新目录。Provider 不自动重试业务调用。

## 5. 工具名称与重名处理

Host 只接受 `[A-Za-z][A-Za-z0-9_]*` 作为插件工具名（`src/Host/Netor.Saynextor.Core/ToolScope.cs` 的 `Catalog()` 校验），因此含点号的 `mcp.<serverId>.<mcpToolName>` 无法发布。Provider 改为上报**编码后的 local 名**，Host 自行拼接 `mcp.` 前缀：

```text
local = mcp_<N>_<serverId 转 _>_<mcpToolName>
Host 看到的全名 = mcp.<local>
```

其中 `N` 是 `serverId` 把 `-` 替换为 `_` 之后的十进制长度。

示例：

| serverId | mcpToolName | 上报的 local |
|---|---|---|
| `magpie` | `web_search` | `mcp_6_magpie_web_search` |
| `my-server` | `dbx_list_connections` | `mcp_9_my_server_dbx_list_connections` |

规则：

- 不同 Server 的同名工具允许共存，编码为单射，长度前缀保证不产生碰撞；
- 同一 Server 返回重复工具名时，拒绝该 Server 的本次目录；
- `serverId` 重复时配置无效；`serverId` 字符集为 `[a-z][a-z0-9-]*`，允许连字符；
- MCP 工具名字符集为 `[A-Za-z][A-Za-z0-9_]*`，不符合时拒绝该工具并记录原因，不自动猜测改名；
- 还原 `(serverId, mcpToolName)` 依靠 Provider 内部 `Mappings` 按完整名反查，**禁止用分隔符拆分**，因为工具名本身可含下划线；`McpToolCatalog.DecodePublicLocal` 仅用于诊断与测试；
- 目录发生变化时递增 revision，并发送完整快照，不发送局部猜测目录。

## 6. MCP 调用与错误处理

Provider 收到 Host 的 `tool.invoke` 后：

1. 按公开名称查找 Server 和原始 MCP 工具名；
2. 校验工具仍属于当前 generation；
3. 原样传递 JSON arguments；
4. 为该次调用建立 Host callId、MCP request id、deadline 和取消令牌映射；
5. 等待对应 MCP 响应；
6. 原样返回可表示的 MCP result；
7. 将连接失败、超时、取消、协议错误和 Server 退出映射为现有结构化错误。

Provider 不缓存工具调用结果，不自动重试，不对调用进行跨工具排序，不限制 AI 的并发意图。单个 Server 的连接写入和响应读取必须保证 request id 一一对应。

工具描述、参数 Schema 和结果只在协议允许的范围内透传；密钥、环境变量和内部进程命令不进入工具结果或普通日志。

## 7. 退出与故障隔离

- 单个 MCP Server 启动失败：该 Server 的工具不可用，其他 Server 继续工作；
- 单个 MCP Server 断开：撤下该 Server 的工具，并发布新的完整目录；
- Provider 收到 Host shutdown：先停止接受新调用，再取消/结束各 Server，最后退出；
- Host 关闭或工具插件被禁用：所有 MCP 子进程和连接必须释放；
- 不允许 MCP Server 的 stderr 污染 Provider stdout RPC 通道；
- 诊断日志只记录 serverId、工具公开名、错误码和状态；不得记录完整 command、arguments、environment 或 MCP 工具参数，不记录密钥、完整命令参数或工具参数。

## 8. 交付验收

至少验证：

1. 空配置启动后能完成 Tools 握手并发布空目录；
2. 单个 stdio MCP Server 能初始化、发现工具并被调用；
3. 多个 Server 的同名工具按 `serverId` 共存；
4. 同一 Server 的重复工具名不会静默覆盖；
5. 启动时不会复用旧目录或旧连接；
6. 修改配置后 reload 能先撤下旧工具，再发布新完整目录；
7. reload 期间旧调用能结束，新调用不会进入旧 Server；
8. Host 超时和取消能终止对应 MCP 调用；
9. 单个 Server 失败不会导致其他 Server 或 Host 会话退出；
10. Provider 关闭时没有遗留 MCP 子进程；
11. 目录、调用和错误均符合现有 Tools 插件契约；
12. 验证使用真实 Provider 进程和集成测试，不以静态检查替代运行验证。

## 9. 发布与整包接入

MCP Tools 是新的 `tools` 插件包，不能只新增源码目录。必须同步：

- 创建 `src/Tools/Mcp/plugin.json`，使用 `id=mcp`、`role=tools`、`version=0.0.1`、`protocolMajor=1`；Windows 入口命名为 `mcp.tools.exe`，其他 RID 使用 `mcp.tools`。
- 将 `src/Tools/Mcp/Netor.Saynextor.Tools.Mcp.csproj` 加入 `Netor.Saynextor.sln`。
- 将 MCP 项目加入 `scripts/Publish-WinX64.ps1` 的 Release NativeAOT 发布列表。
- 修改 `scripts/Pack-WinX64.ps1` 的审核清单、入口映射和 inventory 预期，使 `plugins/mcp/plugin.json` 与 `plugins/mcp/win-x64/mcp.tools.exe` 进入正式包。
- 发布包仍禁止包含私有 `settings`；`data/mcp/*.json` 是运行后由 CLI/用户配置产生的数据，不应写入源码发布白名单或预置真实配置。
- 正式发布仍使用 `scripts/Publish-WinX64.ps1`，输出 `outputs/rpc11-portable-时间戳`，再由 `Pack-WinX64.ps1` 生成 `outputs/bundle-portable-win-x64-时间戳/Saynextor`。

## 10. 实现顺序
先建立配置模型、MCP 会话和工具映射，再接入现有 Tools RPC，最后实现 reload、故障清理和集成验证。每一步只交付一个可验收结果，避免同时改 Host、Provider 和测试基础设施造成调用链难以定位。




















