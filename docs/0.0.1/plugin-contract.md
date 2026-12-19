# 插件开发约定（提案，未实现）

## 本地 RPC 与版本

建议首版用宿主启动的子进程 stdin/stdout 双向传输，一行一条 UTF-8 JSON；stdout 专用于协议，stderr 用于脱敏日志。音频载荷不经过该接口。备选为本地命名管道/Unix domain socket。协议定稿应提供机器可读 schema、跨语言示例和兼容用例，不要求插件引用 C# 宿主程序集。

启动时子程序发送 `plugin.hello`：`id`、`role`、插件自身 `version`、`protocolMajor`、`protocolMinor`、`capabilities`。插件版本用于展示/升级；协议版本用于兼容协商，两者不可混为一谈。主版本不兼容则拒绝，次版本按共同能力降级。宿主结合安装清单和实际启动路径识别进程，不信任消息自报身份。

消息区分 `command/event/result/error`，包含唯一 `id`、`name`、`payload`，响应 `replyTo`；会话消息带 `sessionId`，会话事件带发布者递增 `seq`。宿主按订阅和插件启用状态路由；慢订阅者使用独立有界队列，音量等状态可合并，命令和工具结果不可丢。旧会话迟到结果丢弃；有副作用工具调用不自动重放。

## Provider 元信息与设置表单

Provider 启动后必须提供机器可读清单（`provider.describe`），包含 `id`、显示名、本身 `version`、RPC 协议版本、能力及配置 schema。主程序读取 schema 动态生成固定风格设置表单，无需 Provider 自带 UI。字段至少支持：

- `string`、`integer`、`number`、`boolean`、枚举；标题、说明、必填、默认值、排序和分组。
- URL/域名、端口、区域、模型、音色等普通值；`secret` 类型用于 API 密钥。主程序安全存储，并在配置界面按用户要求回显完整已保存值，方便核对；提供显式显示/隐藏切换，避免肩窥。写入日志、错误和普通诊断输出时仍必须脱敏。
- 条件可见/必填（例如启用自定义 URL 后显示 URL）；schema 变更时保留兼容字段值，未知字段不得默默发送。

示意（非冻结 schema）：

```json
{"id":"moss","role":"provider","version":"1.2.0","protocolMajor":1,
 "configSchema":{"type":"object","properties":{
   "endpoint":{"type":"string","format":"uri","title":"服务地址","required":true},
   "apiKey":{"type":"string","format":"secret","title":"密钥","required":true},
   "voiceId":{"type":"string","title":"音色","x-source":"provider.voices"}}}}
```

配置变更走 `provider.configure`，Provider 校验字段及跨字段约束并返回结构化错误（错误路径、错误码、用户可读消息），成功后主程序原子保存。配置 schema 用 JSON Schema 子集或等价跨语言标准，明确支持词汇和版本；不能直接把任意厂商 JSON Schema/HTML/脚本当作可信 UI。

## 音色目录

当能力声明 `voices.list` 时，Provider 暴露 `provider.voices.list`，接受当前非 secret 配置、分页游标、筛选和取消/超时语义，返回 `{items:[{id,name,locale,style,preview?}],nextCursor,source,updatedAt}`。稳定选择值使用不可变 `id`，UI 展示 `name`；不得将显示名当持久键。列表为空与服务错误需区分，支持网络分页/缓存；密钥由主程序从安全存储注入，返回结果和日志必须脱敏。用户保存音色后，主程序把 `voiceId` 作为配置更新给 Provider。

静态音色或离线 Provider 可在声明中提供列表；动态远端列表应按需拉取，主程序展示加载、重试、无结果/鉴权失败，并保留已选但当前不可用的值供用户诊断。音色列表不得隐式创建计费会话；如果供应商只在会话中提供音色目录，必须在能力/错误中明示。

## Provider 诊断

可选 `doctor` CLI 与设置页“测试连接”共用同一套验证逻辑，不启用实时音频、不占用声卡、不注册会话。调用示意（Provider 所在安装目录，PowerShell）：

```powershell
$configJson | .\moss.provider.exe doctor --config-stdin --json
```

配置经 stdin 传入，密钥不进入命令行、日志或输出。检查配置、域名解析（IP 可跳过）、TCP、按端点协议执行 TLS、供应商认证/握手；TCP 可达不代表密钥有效。厂商限制导致无法验证时标记 `not_testable`，不可伪报通过。可能计费的探测必须告知用户并取得确认。JSON 结果逐阶段列状态、耗时和脱敏错误。建议退出码：0 全部必测通过、2 配置错误、3 网络失败、4 鉴权拒绝、5 协议错误、6 超时、7 不可验证。

## 事件路由及工具

主程序是事件中转站，按订阅和插件启用状态选择投递对象，不全量广播。比如 Provider 的 `session.state` 可广播给 Animation；`audio.level` 可合并；`tool.request` 由主程序按已启用插件和工具清单路由到指定 Tools，结果按 `{sessionId,callId}` 原路回 Provider。密钥仅给当前 Provider；工具参数/结果不发给其他插件。

Tools 握手时发送 `tools.catalog`：工具名、输入 schema、所需能力说明。用户可在主程序选择启用哪些 Tools 插件；启用的插件工具可被会话直接调用，主程序不实施逐次授权/确认。调用 `tool.invoke` 有 deadline、取消和结构化结果；名称以插件 ID 限定，避免冲突。MCP Tools 在自身进程通过 HTTP 连接服务，发现并映射工具；主程序负责用户启用/停用插件，不作逐次工具授权。

## 首轮验收（待执行）

- 使用两种语言实现插件：主版本不兼容被拒；同主版本不同插件版本能协商；stdout 污染、异常退出和慢事件消费者被隔离。
- Provider schema 动态生成 URL、secret、音色选择等控件；secret 重启后仍在安全存储且用户可主动回显完整值；schema 升级不丢兼容设置。
- 音色分页、空列表、超时、错误密钥、缓存过期、旧 voiceId 不可用均表现可诊断；同一工具调用按 callId 路由且参数/结果不广播。
- doctor 对有效配置、无效域名、错误密钥、不可达 IP、超时输出正确状态码和脱敏结果；确认不会打开麦克风或产生未确认的计费行为。
- 唤醒由主程序负责；切换 Provider 先停止旧进程、释放设备，再启动新进程。目标平台分别验证；跨平台为契约目标，不是既成事实。


