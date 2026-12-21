# 工具管线（role=tools）

对齐源码：`src/Tools/Notes/{Program,Protocol,NoteStore}.cs`（最小参考）、`src/Tools/Mcp/`、宿主 `ToolScope.cs`/`ToolSchema.cs`。先读 `rpc.md`。

## 1. 职责边界

- 发现并暴露工具、执行 `tool.invoke` 返回结果。MCP/HTTP 等实现细节留在工具进程内，宿主不感知。
- 宿主按用户启用/停用插件路由，**不逐次弹窗授权**。停用立即撤目录、取消未完成请求（tool_disabled 结算），已发生副作用不保证撤销。
- 0..N 个已启用实例并行；工具故障不关闭语音会话。已启用 tools 可订阅 `session.state`（仅此一个主题）。

## 2. tools.catalog（插件→宿主，握手后主动上报）

```jsonl
{"kind":"command","id":"p:2","name":"tools.catalog","timeoutMs":5000,"payload":{"revision":1,"items":[{"name":"read","description":"读取文本内容。","inputSchema":{"type":"object","properties":{"name":{"type":"string","description":"相对路径"}},"required":["name"],"additionalProperties":false}}]}}
```

- `revision` 正整数按实例递增（静态目录固定 1 即可）；宿主对 `rev ≤ 已收` 回 `conflict`。全量快照，重名/非法声明**整批拒绝**。成功回 `{revision}`。
- `name`：`^[A-Za-z][A-Za-z0-9_]*$`（本地名）。宿主加 `<pluginId>.` 前缀成限定名；`host` 命名空间保留，`host.hangup` 内置不可覆盖。
- `description` 非空字符串，写给模型看：用途、参数含义、返回结构、边界。
- 宿主发来的 `tools.catalog` 回 unsupported_method（目录只能插件主动上报）。

## 3. inputSchema 子集（宿主 ToolSchema 白名单，超出即整批拒绝）

允许关键字：`type` `properties` `required` `additionalProperties` `items` `enum` `title` `description` `default`。

- 根必须 `type:"object"`；嵌套支持 object/array/string/integer/number/boolean/null。
- `required` 为不重复字符串数组；`additionalProperties` 为布尔；`enum` 非空数组；`items` 仅 array 且为合法子 schema。
- **不支持** minLength/maximum/pattern/format/$ref 等——写了会被拒，约束放 description 并在执行时自行校验（回 invalid_argument）。
- 宿主调用前按同一子集校验实参（required 缺失、类型不符、additionalProperties:false 时多余键都拒绝）。

## 4. tool.invoke（宿主→插件）

请求：`{name(本地名，已去前缀),callId,arguments}` + 顶层 sessionId，timeoutMs 为外层剩余预算（≤30000）。

- 成功：`{callId,value}`，value 任意 JSON 值；callId 原样返回。错误按 rpc.md §7。
- 在途 ≥32 回 `busy`；从收帧计时，到期回 `timeout`；收到 `rpc.cancel {requestId}`（requestId=invoke 命令的 h:n id）尽力终止并回 `cancelled`。
- 同会话同 callId 由宿主去重，插件无需缓存；不同会话不复用。
- 数据落自己包内 `data/` 目录（参考 NoteStore：拒绝绝对路径/`..`/反斜杠/控制字符，原子写）。不读用户其他文件、不联网除非工具本职。

## 5. 调用全链路

```
Provider ──tool.request{callId,name:限定名,arguments}──▶ 宿主
宿主: 校验会话/启用/schema → 去前缀
宿主 ──tool.invoke{callId,name:本地名,arguments}──▶ Tools
Tools ──result{callId,value}──▶ 宿主 ──result{callId,value}──▶ Provider
```

两段 RPC 各自 replyTo 配对；内层超时不得超过外层剩余。结果只回原连接，不广播。未注册名 `tool_not_found`，已停用 `tool_disabled`，参数/名称与在途冲突 `conflict`。

## 6. 验收

- `python scripts/probe_plugin.py <exe> --manifest plugin.json`：握手→catalog 校验（名称/schema 子集/revision）→ping→invoke 首工具（空参，result 或结构化 error 均合法）→shutdown。
- 真实宿主链路：`dotnet run --project tests/Integration/ToolsLink -c Release -- <exe路径>`（需用户明确要求构建）。
- MCP 类工具的配置管理 CLI 参考 `src/Tools/Mcp/Program.cs`（list/add/remove），与 RPC worker 模式分离。