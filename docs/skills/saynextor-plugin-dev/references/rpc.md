# RPC v1.1 公共协议（三管线共用）

对齐源码：`src/Host/Netor.Saynextor.PluginRuntime/{JsonLines,PluginPeer,Rpc,Subscriptions,PluginCatalog}.cs`；Schema：`src/Protocol/v1/消息信封.schema.json`、`方法/*.schema.json`。

## 1. 传输与分帧

- 宿主独占子进程 stdin（下行）/stdout（上行），双方均可发起命令。stderr 由宿主持续排空，仅作脱敏日志。
- 每行一个 UTF-8 无 BOM JSON 对象，发送 LF，接收兼容 CRLF。单行上限 **1 MiB**（不含终止符），累计读取即检查。写后立即 flush。
- 非法 UTF-8、重复键、非法 JSON、超限、半帧 EOF 都是协议故障：断开/退出，不尝试恢复。不得把一次 read 当一帧。
- 音频载荷永不经过 RPC。

## 2. 信封

必填 `kind,id,name,payload`（前三非空字符串，payload 为对象）。kind 与扩展字段的搭配是**强校验**，多带或少带都断连：

| kind | timeoutMs | seq | replyTo | 说明 |
|---|---|---|---|---|
| command | 必填 1..86400000 | 禁止 | 禁止 | 至多一个终态 result/error |
| event | 禁止 | 必填 ≥1 | 禁止 | 无应答 |
| result | 禁止 | 禁止 | 必填=命令 id | name 原样返回 |
| error | 禁止 | 禁止 | 必填=命令 id | payload 见 §7 |

- id：插件 `p:n`、宿主 `h:n`，n 为正十进制、按连接与方向独立递增，**写出时**分配，上限 2^53−1。接收方校验入站 id 严格递增（重复/倒序即断连）。
- 会话消息顶层带 `sessionId`（非空字符串），响应原样带回。工具业务 `callId` 在 payload，不能代替 replyTo。
- 事件 `seq` 按连接、方向、主题独立从 1 递增，合并可跳号。宿主转发的事件另带全局 `revision`。
- 可选扩展字段允许忽略；未知方法回 `unsupported_method`。身份由宿主绑定管道，payload 不能覆盖。

## 3. 握手与生命周期

```
插件启动 ──p:1 command plugin.hello──▶ 宿主
        ◀──h:1 result {instanceId,protocolMajor,protocolMinor,capabilities}──
        （此后才允许业务帧）
```

- `plugin.hello` payload：`{id,role,version,protocolMajor:1,protocolMinor,capabilities:string[]}`。启动起 **5 秒**内完成，否则宿主回收。
- **身份逐字校验**：`id/role/version` 必须等于 `plugin.json` 的对应值；`version` 用程序集版本三段式（`Assembly.GetName().Version!.ToString(3)`），csproj `<Version>` 与清单 `version` 保持一致（发布脚本会把两者统一改写为发布版本）。
- 协商：`protocolMajor` 必须 1；`protocolMinor = min(本端,对端)`，当前上限 1。宿主 hello 应答的 `capabilities` 是**协商后子集**：仅 animation 且 minor≥1 且声明了 `events.initialSnapshot` 时返回 `["events.initialSnapshot"]`，其余一律 `[]`（provider 的 doctor/voices.list 等能力不在 hello 应答里复述，插件不得因应答缺失而报错）。
- 心跳：宿主每 **10 秒**发 `plugin.ping {}`，插件 **3 秒**内回 `{}`；连续 2 次超时判失联回收。
- 退出：宿主发 `plugin.shutdown {reason}` → 插件清理后回 `{}` 并退出，**3 秒**未退出被强杀。stdin EOF 必须自行释放设备/资源退出（退出码 0）。
- 异常退出重启预算：1、2、4 秒延迟，60 秒内至多 3 次；不兼容/主动停用/配置错误不自动重启。
- 进程状态：starting → handshaking → ready → draining → stopped / failed。ready 只表示可通信。

## 4. 超时与取消

- 发送方从入队计时，写出时把**剩余预算**写进 timeoutMs；接收方从收帧计时。调用方截止时间最终有效。
- 建议值：普通 5000；`session.start`/`interaction.start`/工具链/voices.list 30000；ping/shutdown 3000。
- 超时只结算一次，迟到响应丢弃；超时/退出不代表远端未执行，有副作用的调用不自动重放。
- `rpc.cancel {requestId}` 是**事件**（无应答），双向可用：目标未执行则取消并以 `cancelled` 结算原命令；执行中尽力终止；已完成忽略。取消不保证撤销副作用。

## 5. 流控（宿主实测实现值）

- 每连接每方向：普通队列 128 条或 2 MiB，控制队列 16 条或 2 MiB（响应/取消/停止/心跳走控制）。另有每通道 +16 帧且 +1 MiB 应急余量，用尽即断开慢连接。
- 每端普通在途上限 32；接收侧在途命令 ≥32 回 `busy`（shutdown/ping/stop 例外）。
- 队列满水位持续 2 秒、或单次写停滞 2 秒 → 断开该实例。队列按实例隔离。
- `audio.level`/`audio.output.level` 仅保留最新值，常规合并间隔 ≥50 ms；播放终止的 0 值优先清除待发非零。可靠事件不可静默丢失。

## 6. 事件订阅（events.subscribe）

- 插件→宿主命令，**原子全量替换**；`{topics:[]}` 清空。未知/重复/越权主题**整批** `invalid_argument`，旧订阅保留。
- 权限：animation 见 `animation.md` 主题表；**已启用** tools 仅 `session.state`；provider 调用回 `unsupported_method`。
- 成功响应：`{topics,revision,sessionId,snapshot}`。snapshot 只含所选主题最新 payload（未产生者省略）；`sessionId` 为当前会话或 null。
- 客户端规则：收到成功响应才替换旧视图；先用 snapshot 初始化，再丢弃 `revision ≤ 快照 revision`、同主题 `seq ≤ 已见 seq` 的帧。重订/重连重新取快照，无历史重播；宿主重启 revision 重置。
- 声明 `events.initialSnapshot` 且协商 1.1 时，宿主等待首次订阅响应**写出**（5 秒）才认为动画就绪；该能力不自动登记任何主题。

## 7. 错误码

error payload：`{code:string,message:string,retryable:boolean,details?:object}`。分支依据 code；details 只放 field/stage/callId 等定位信息，不放原始请求/上游响应/密钥。retryable 表示条件改变后可重发，不授权自动重放。

| code | 语义 |
|---|---|
| incompatible_version / identity_mismatch | 握手拒绝，停止自动重启 |
| protocol_error / frame_too_large | 分帧不可继续，断开 |
| invalid_argument / unsupported_method / unsupported_capability | 修字段或按能力降级 |
| invalid_state / stale_session / conflict | 刷新状态；拒绝旧会话/冲突调用 |
| busy / timeout / cancelled / plugin_exited | 结束等待；不代表远端未执行 |
| tool_disabled / tool_not_found | 更新目录，不转发 |
| device_unavailable / network_error / auth_failed | 查设备/连接/配置 |
| internal_error | 未知异常，脱敏诊断 |

## 8. 插件清单与发现

`plugins/<包目录>/plugin.json`（≤1 MiB，拒绝重复键）：

```json
{"id":"notes","role":"tools","version":"0.0.1","protocolMajor":1,
 "entrypoints":{"win-x64":"win-x64/notes.tools.exe","linux-x64":"linux-x64/notes.tools",
                "win-arm64":"win-arm64/notes.tools.exe","linux-arm64":"linux-arm64/notes.tools",
                "osx-x64":"osx-x64/notes.tools","osx-arm64":"osx-arm64/notes.tools"}}
```

- id `^[a-z][a-z0-9-]*$`，`host` 保留；role ∈ provider/animation/tools；按 (role,id) 判重，重复双方全部隔离。
- 可选 `displayName`（展示名）与 `description`（简介）：界面显示用，缺省回退 id / “未提供简介”；超长（60/1000）或空白即清单无效。工具页对每个工具插件空闲时做一次短暂握手探测其 `tools.catalog` 项数，以「扳手图标 + N」显示（探测中 …，未知 ?，悬停有全称提示）。
- entrypoints 键为 RID，值为**包内相对路径**（拒绝 `..`、盘符、反斜杠、控制字符、链接）；清单放 RID 目录**外**一层。Windows 入口须 .exe，Unix 须执行位。无当前 RID 入口不回退其他平台。
- 扫描根：`AppContext.BaseDirectory/plugins` 与 `AppContext.BaseDirectory/data/plugins`，仅一级包目录，不递归。
- 发布布局：`plugins/<id>/plugin.json` + `plugins/<id>/<RID>/<id>.<role>[.exe]` + 该 RID 运行依赖。

## 9. 构建约定

- net10.0；`src/Directory.Build.props` 统一 `PublishAot=true`。程序集名 `<id>.<role>`。
- 动画用 Avalonia.Desktop + Avalonia.Themes.Fluent **12.2.0**；`<IsAotCompatible>true</IsAotCompatible>`。
- 分帧读取复用源码链接：`<Compile Include="../../Host/Netor.Saynextor.PluginRuntime/JsonLines.cs" Link="JsonLines.cs" />`（不引用宿主程序集）。
- csproj 需 `<None Update="plugin.json" CopyToOutputDirectory="PreserveNewest" CopyToPublishDirectory="PreserveNewest" />`。
- 反射/动态序列化不用于 AOT 路径；System.Text.Json.Nodes 手写帧即可（参考 Notes/Protocol.cs）。
- 真实链路回归：`tests/Integration/ToolsLink`（宿主 PluginPeer 驱动 tools）、`tests/Integration/PluginEvents`（订阅/快照/慢消费者）。