# Provider 余额查询契约 · RPC 1.1 可选扩展

[契约目录](README.md) · [生命周期](插件生命周期契约.md) · [配置](配置声明契约.md) · [使用统计](../ui/页面交互与验收规范.md)

**架构决定：**余额是供应商账户快照，不是语音会话指标或模型工具。采用宿主到 Provider 的定向命令，首个适配目标为 MOSS。本文定稿仅限契约，默认不启用，不表示现行 Schema 或程序已支持。

## 证据与依赖

依据 MOSS [MCP](https://platform.moss.cn/docs/mcp)、[授权](https://platform.moss.cn/docs/mcp/auth)、[工具](https://platform.moss.cn/docs/mcp/tools)：只确认 `https://moss-mcp.moss.cn/mcp`（Streamable HTTP）经 OAuth 登录后可免费调用 `get_usage`，查询可用积分（已扣冻结）、冻结积分及今日、本月等用量。未见公开 HTTP Key 余额接口文档。不得拼接猜测端点、探测服务、抓取控制台或用语音 Key 代替 OAuth。

- 宿主仅依赖通用 RPC、插件生命周期和展示模型，不引用供应商程序集、MCP/OAuth SDK，不解析上游报文。Provider 不引用宿主 UI 或 Tools；MOSS Provider 内部封装专用客户端，负责授权、回调校验、查询和归一化。只允许上述业务端点和 `get_usage`，授权服务须按官方信任关系单独校验，禁止凭据跨目标转发。
- [工具插件](工具插件契约.md)继续独占通用 MCP 工具接入。此专用账户通道不依赖 `src/Tools/Mcp` 安装、启用或配置，不共享连接、凭据、授权或工具目录；不注册工具，不经过 `tool.request`、模型、订阅或事件总线。模型不能发起授权或刷新。

## 能力与凭据模式

**默认关闭。**沿用 [RPC 基础](RPC基础通信契约.md) 与[配置声明](配置声明契约.md)。仅对宿主核验过安装身份、版本和路径的受信 `role=provider` 实例，在 Ready 且协商 RPC 1.1 后检查以下条件：

1. `plugin.hello` 请求的 `capabilities:string[]`、宿主回复的能力交集及同实例 `provider.describe` 结果的 `capabilities` 必须都含 `balance.query` 和同一个且仅一个模式标记（下表）。握手仍只交换能力字符串，不带配置值。不能靠交集过滤掉双模式后任选其一。
2. `provider.describe` 结果扩展 `balance` 对象，须精确匹配下表一行；`credentialMode`、`endpointMode` 为字符串，`configFields` 为无重复字段名数组（集合精确相等）。这是余额专用白名单，不是整个 `configSchema` 的授权。

|模式标记|`balance` 对象|`provider.balance.query` 的完整 payload（占位示例）|
|---|---|---|
|`balance.oauth`（MOSS）|`{"credentialMode":"oauth","endpointMode":"fixed","configFields":[]}`|`{}`|
|`balance.apiKey`（未来其他 Provider）|`{"credentialMode":"apiKey","endpointMode":"fixed","configFields":["apiKey"]}`|`{"config":{"apiKey":"<仅示意>"}}`|
|`balance.apiKey`（未来其他 Provider）|`{"credentialMode":"apiKey","endpointMode":"custom","configFields":["apiKey","endpoint"]}`|`{"config":{"apiKey":"<仅示意>","endpoint":"https://billing.example.invalid/usage"}}`|

3. Key 模式须有官方 Key 查询依据和宿主独立批准的 Provider、版本、配置版本、模式、目标及字段策略。白名单字段须在 `configSchema.properties` 中同名声明：`apiKey` 为 `type:string, format:secret`，`endpoint` 为非秘密字符串。仅有语音 Key、地址字段或插件自报能力均不构成授权。MOSS 只允许第一行，绝不读取或传入 `voice.moss.apiKey`。

未就绪与不支持分开提示。1.0、旧端、声明缺失、矛盾、未知或超范围均不支持，不试发、不猜测、不切换认证方式。重启重新协商，不重放。能力不是授权，也不证明远端可用。

### Key 的单次传递边界

- 仅在用户手动刷新并明确同意本次向指定 Provider 和目标发送该配置的 Key 后，宿主才从该 Provider **已校验保存**的同一配置版本、同一地址快照投影白名单。值须非空且归属可证；不取草稿、默认值、旧地址凭据、会话或其他供应商配置。拒绝整包设置、额外字段、别名和顶层凭据。
- 固定端点由受信 Provider 内置，宿主核对批准的固定目标及 Key 归属，**不传 URL**。自定义端点仅限已受信且用户明确授权的完整 HTTPS 地址，双方核对规范化主机、端口、路径及证书信任策略，Provider 连接时验证 TLS 证书；禁止用户信息、查询串、片段、重定向或换目标转发。地址、配置、实例或信任变化即作废，重新核验和确认。不满足时宿主拒发，Provider 也须独立校验请求和目标，不合规则不联网。
- 只经绑定实例定向管道发送，Key 仅供本次请求鉴权，不拼入 URL、不缓存、不另存，结束即释放。禁止用 `configure`、语音会话或其他命令预注入、补取或复用余额凭据。

## 四个定向命令

**`provider.balance.query` 是余额及消费的唯一入口**，一次返回同一账户快照，不另设消费、刷新或凭据命令。均宿主→目标 Provider，无 `sessionId`、账户标识或工具参数；仅 query 按上表取 payload，其余均为 `{}`。不要求语音会话、音频设备或另行校验语音配置；不暂停待机、不切换语音供应商、不阻塞停止或心跳。

|命令|初始预算|成功结果（result.payload）与边界|
|---|---:|---|
|`provider.balance.status`|5 秒|仅 OAuth，`{authorized:boolean}`；只读本实例本地授权，不联网，不保证远端仍有效。|
|`provider.balance.authorize`|120 秒|仅 OAuth，用户单独确认后由 Provider 拉起系统浏览器；校验完成才返回 `{"authorized":true}`，不附带查询。|
|`provider.balance.query`|30 秒|两模式均仅手动刷新一次，返回下述对象；OAuth 未授权返回 `auth_failed`，不打开浏览器。|
|`provider.balance.disconnect`|5 秒|仅 OAuth，先使本地授权代次失效，取消相关操作并清除凭据，幂等返回 `{"authorized":false}`；不声称已撤销服务端授权。|

Key 模式不发另三条，误调返回 `unsupported_capability`，不模拟登录或删除保存的 Key。宿主仅按本地策略及配置归属显示“配置待完善 / 可申请刷新”，不表示 Key 已通过远端验证。点击后经上述单次授权才可发送；拒绝则结束本次操作。

## 查询返回类型

查询成功结果为 Saynextor **内部**快照，非 MOSS 响应示例：

|字段|约束|
|---|---|
|`accountSource`|必填字符串，`oauth` 表示独立授权账户，`apiKey` 表示本次目标和 Key 所属计费账户（非单 Key 消耗）；必须与协商模式一致，不返回账户标识。|
|`available`、`unit`|均为必填字符串；可用量为精确十进制字符串，单位为非空展示文本，MOSS 为“积分”。不再扣冻结，不折算现金。|
|`frozen`、`usedToday`、`usedMonth`|可选，同单位十进制字符串；只映射语义明确的冻结量、供应商口径今日及本月用量。缺失不补零，不按本地时间重算。|
|`queriedAt`|必填字符串，Provider 成功取得本次结果的 UTC ISO 8601 时间，不代表上游结算时间。|

数量的完整字符串须匹配 `-?[0-9]+(?:\.[0-9]+)?`，按上游十进制精度原样保留，不经浮点、不舍入、不截断、不含指数、分组或单位。全部数量共用一个单位和倍率；货币使用明确的 ISO 4217 代码，不能混入代币数或其他币种。今日、本月分别为供应商计费日、自然月起至本次上游统计时点的累计消费，不是滚动 24 小时、30 天或本地会话统计。无法确认周期、账户或同单位映射的可选项省略。

不假设上游字段名、嵌套、内容类型、精度或时区，不猜读自然语言、不透传原文。必填信息无法可靠取得则整次失败。**唯一例外见下节「MOSS 文本快照例外」，不适用于任何其他 Provider。**可选项缺省表示未知，不补零、不保留上次该项；仅明确的零（如 `"0.00"`）显示为零。已提供字段不得为 `null`、空白、错误类型或非法值，来源不符或快照不合法均整包拒收。

以下为两次不同查询的终态示例，分别为成功（冻结为零、本月未知）与授权失效；命令和响应均不带 `sessionId`：

```json
{"kind":"result","id":"p:8","name":"provider.balance.query","replyTo":"h:7","payload":{"accountSource":"oauth","available":"125.7500","unit":"积分","frozen":"0.00","usedToday":"2.2500","queriedAt":"2026-12-19T08:30:00Z"}}
```

```json
{"kind":"error","id":"p:9","name":"provider.balance.query","replyTo":"h:8","payload":{"code":"auth_failed","message":"账户授权已失效，请重新连接。","retryable":false,"details":{"stage":"query"}}}
```

## 使用统计与授权边界

1. 独立卡片按供应商展示，不跨账户汇总、不写本地用量历史，历史筛选与回放不触发查询。MOSS 固定标明“**MOSS MCP 授权账户积分，未核验与语音 Key 同账户**”。不能据此推算当前 Key 的余额或费用。
2. 仅 OAuth：进入页面最多读取本地 status，未知或读取失败禁用刷新，不视作已授权。未授权显示“连接账户”和用途说明，禁用刷新；先说明将打开官方登录、授权范围和数据用途，用户确认才授权。拒绝或取消不查询。授权后显示“待刷新”、刷新及断开入口。更换账户先断开。远端撤权由用户在官方账户侧办理。
3. 仅手动刷新；加载时禁用重复点击，同实例授权与查询互斥，OAuth 状态读取与状态变更串行，冲突返回 `busy`，断开优先。无启动、登录后、定时、会话结束刷新或自动重试。成功整体替换快照并显示查询时间；同一 OAuth 授权下临时失败可保留带时间的“上次结果，刷新失败”，否则显示未知。授权失效立即清空；OAuth 提示重新连接，Key 模式提示检查配置，不启动 OAuth。Key 快照标注“本次配置的 Key 所属计费账户”。
4. 离页、切换目标、Key 配置或信任变化、断开或实例退出时清空展示，取消在途操作。按供应商、实例、模式、授权或配置代次、页面代次及请求关联验收结果；过期只丢弃。遵循 `rpc.cancel` 和单终态，超时不表示远端已撤销；OAuth 授权或断开结果不确定时重新读取本地状态，不自动查询。

## 错误与隐私

沿用[错误信封](错误码与异常处理.md)：`unsupported_method` / `unsupported_capability` 降级；`invalid_argument` 表示 payload、字段或地址不合规，`details.field` 仅指示已知字段名；`auth_failed` 表示授权缺失、失效或被拒，清除无效 OAuth 授权但不删除宿主保存的 Key；`cancelled` 用户取消；`busy` 并发或限流；`timeout` / `network_error` 暂时不可用；`plugin_exited` 实例失效；不可解析或语义不明用 `internal_error`。业务失败不破坏语音连接。仅临时故障标记 retryable，仍需手动操作。message 使用本地固定文案，details 仅允许固定阶段名或上述字段名。

OAuth 授权凭据的存储方式**由 Provider 自行决定**（2026-12-22 修订，用户明确授权）：宿主不规定介质，也不读取该存储。
MOSS 现采用**明文持久化**到插件自有目录 `<插件目录>/data/balance-oauth.json`（仅 issuer/accessToken/clientId），
以便重启后免重复授权；正常退出保留，**断开或授权失效即删除盘上副本**。
不保存 refresh_token。凭据仍不得进入宿主 RPC、命令行、宿主 settings、日志、诊断或遥测。授权码、令牌、回调参数和敏感链接不得进入宿主 RPC、命令行、设置、日志、诊断或遥测；浏览器仅承载官方授权流程，不传访问或刷新令牌。Key 和自定义地址仅在本扩展约定的 query 请求中传递，禁止回显或写入日志、诊断、事件、遥测、命令行及新增存储。原始上游内容不得外发或落盘；快照仅经定向结果进入宿主页面内存，不记录、不播报。

## 实施门槛

- 先确认产品接受独立 OAuth 账户口径及实例退出后重新授权；若目标必须是语音 Key 所属账户，等待官方同账户证明或 Key 查询契约，不以 MCP 结果替代。
- 取得官方桌面客户端注册、最小权限、回调安全和取消流程依据，以及官方字段规范或获准的脱敏样本，确认单位和映射。核对跨平台浏览器回调及 NativeAOT 依赖。依据不足时不声明能力；不得以探测或实际授权补齐本轮资料。
- 实施阶段同步协议入口、方法 Schema、成功/错误/无效样例、角色与能力校验，再接入 Provider 和统计页。以离线替身覆盖降级、授权取消与失效、缺字段、零值、重复刷新、迟到结果及敏感数据隔离。真实联调须另获明确许可。

## 实施状态（2026-12-22）

MOSS OAuth 模式已落地，默认关闭语义不变（未协商到能力即不支持）。

**已完成**
- 协议层：`src/Protocol/v1/方法/provider.balance.{status,authorize,query,disconnect}.schema.json`，
  协议入口并入 12 个分支，`provider.describe` 结果扩展 `balance` 白名单；样例成功 50 行、错误 44 行、无效 24 行，
  Draft 2020-12 逐行校验 0 mismatch。
- 宿主：`PluginPeer.HasBalanceQuery`（异或保证唯一模式）、`AckCapabilities` 回显交集、
  `ReadBalanceMode` 精确校验三行白名单（非法类型返回 null，不抛异常）。
- MOSS Provider：`Balance.cs` 实现发现链校验、RFC 7591 动态注册（public client，仅 authorization_code）、
  PKCE S256、RFC 8252 loopback 回调、state 与 RFC 9207 iss 校验、MCP Streamable HTTP 调 `get_usage`；
  `BalanceSnapshot.cs` 为归一化纯函数。凭据仅实例内存，不保存 refresh_token。
- 宿主页面：`Balance.cs` 的 `WalletSession` 持有长驻 peer（OAuth 凭据随实例存活），
  代次关联与过期丢弃、断开优先、临时失败保留上次结果、授权失效立即清空；
  连接走内联二次确认并说明用途，离页取消并释放。
- 测试：`tests/Unit/BalanceContractTests.cs` 45 项全通过；官方探针 15/15；
  RPC 实测四命令应答与降级均符合契约。

**真实联调结论（2026-12-22，用户明确授权）**

OAuth 与 MCP 传输层全部打通并验证：授权成功、status 翻转、会话建立（2025-06-18）、
未授权 auth_failed 不开浏览器、disconnect 幂等、非法 payload 与未知方法降级均正确。

**但 `get_usage` 无结构化输出**：`tools/list` 描述符无 `outputSchema`，
`tools/call` 仅返回英文散文（`Available credits: 766.81 (0.00 frozen)` …），
无 `structuredContent`、无 JSON 文本块。样本见
[MOSS MCP 存盘](../../common/MOSS/MCP/get-usage-live-sample.json)。

已按用户决策采用**方案 2**：新增下节「MOSS 文本快照例外」，仅限 MOSS。
最终联调真实取数成功：`available=766.81`、`frozen=0.00`、`usedToday=178.59`、
`usedMonth=186.10`、`unit=积分`；重复刷新数值稳定且 `queriedAt` 递增；
断开后 query 回到 `auth_failed`。7 日均值与估算天数未映射，原文未外泄。

**其他待办**
- 阿里云仍显示未接入：其官方余额接口属费用中心 BssOpenApi，只认 AccessKey，
  详见 [阿里云余额接入调研结论](../阿里云余额接入调研结论.md)。

**新证据**：官方《授权与计费》明确 MCP 与直接调用 API「同一账户和同一积分余额」。
但仍未证明某个具体语音 Key 与该 OAuth 登录账号同属一个账户，故展示文案保留保守口径。
依据存盘见 [MOSS MCP](../../common/MOSS/MCP/README.md)。

## MOSS 文本快照例外（2026-12-22 修订，仅限 MOSS）

**背景**：真实联调确认 MOSS `get_usage` 的 `tools/list` 描述符**无 `outputSchema`**，
`inputSchema` 为空且无格式参数，`tools/call` 只返回英文散文，无 `structuredContent`。
样本：[MOSS MCP 存盘](../../common/MOSS/MCP/get-usage-live-sample.json)。
在官方补齐结构化输出前，本节为**唯一**允许解析文本的通道。

**适用边界（硬性）**

1. 仅 `id=moss` 且协商模式为 `balance.oauth` 的受信实例，仅 `get_usage` 一个工具。
   其他 Provider、其他工具、Key 模式一律仍适用「不猜读自然语言」，不得援引本节。
2. 优先级不变：存在 `structuredContent` 或 JSON 文本块时**必须**走结构化路径；
   只有两者都不存在时才允许文本解析。官方一旦提供结构化输出，文本分支应停用。
3. 解析结果仍须满足本章全部数量与字段约束：十进制字符串原样保留、不经浮点、
   缺失省略不补零、单位固定「积分」、`accountSource=oauth`。

**受控解析规则（全匹配才接受）**

锚定以下**固定英文标签**，区分大小写，按序出现在同一段文本中：

|快照字段|标签锚点|必填性|
|---|---|---|
|`available`|`Available credits: <num>`|必填|
|`frozen`|`(<num> frozen)`|可选|
|`usedToday`|`Used today: <num>`|可选|
|`usedMonth`|`used this month: <num>`|可选|

- `<num>` 必须完整匹配 `-?[0-9]+(?:\.[0-9]+)?`，且不得紧邻其他数字或小数点。
- **`available` 缺失或非法 → 整次失败**（`protocol_error`），不返回部分快照。
- 可选项标签缺失 → 省略该字段；标签存在但数值非法 → **整次失败**，不静默丢弃。
- 同一标签出现多次 → 整次失败（取值歧义）。
- 文本含多个 `text` 块时，只接受**恰好一个**匹配块；零个或多个均整次失败。
- 不翻译、不改写、不把 7 日均值或估算天数映射为任何字段（契约无对应项）。
- 不透传原文：原文不得进入快照、日志、诊断、事件或遥测。

**失效与风险**

上游文案、标签、语言或顺序变更即可能使解析失败；这是**已知且接受**的风险。
失败时按临时故障处理（保留带时间的上次结果或显示未知），**不得**放宽规则去凑数值。
维护义务：每次真实联调须核对标签仍匹配；官方提供 `outputSchema` 后应移除本例外。
