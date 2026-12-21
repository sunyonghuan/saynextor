# Provider 模型目录契约 · RPC 1.1 可选扩展

[契约目录](README.md) · [配置声明](配置声明契约.md) · [语音供应商](语音供应商契约.md) · [错误码](错误码与异常处理.md) · [余额查询](Provider余额查询契约.md)

**架构决定：**模型目录是供应商可用模型的只读快照，与音色目录（provider.voices.list）同构，不是会话指标、余额或工具。采用宿主到 Provider 的定向命令 `provider.models.list`，**仅在用户要用时拉取**：进入供应商设置页或显式刷新，绝不启动预取、定时轮询或会话中拉取。首个远端适配目标为 MOSS；阿里云上游无模型列表 API，首版用内置静态镜像并明示数据日期。本文定稿仅限契约，默认不启用，不表示现行 Schema 或程序已支持。

## 背景与证据

现行缺陷（2026-12-22 确认）：Moss 的 model 字段是 configSchema 静态 enum（moss-live-1.1 / 1.1-2026-12-03 / 1.0），Config() 校验同样写死；官方模型总览页当前仅列 MOSS-Live-1.1，静态 enum 疑似已过时。阿里云用 Protocol.Models 静态表（8 模型，官方计费页镜像+实测）。上游模型上新与下架频繁，静态数据必然过时，故立本契约。

- MOSS：已查证 `GET https://api.mosi.cn/v1/models`（Bearer Key，与 Live 会话同一 Key 体系；platform.moss.cn/docs，2026-12-22）。OpenAI 风格列表，无分页参数，无能力/价格字段，返回该 Key 全部模型（含 TTS/VL 等）。Provider 须按官方文档的实时系列（`moss-live-` 前缀）过滤；该前缀映射是 Provider 维护的静态语义映射，须随官方文档核对。原始响应样例尚未归档，实施前必须补档（见实施门槛）。
- 阿里云：无公开模型列表 API 的已查证依据。目录来自离线镜像 [AliyunVoice 存盘文档](../AliyunVoice/README.md)（含 model-pricing，抓取 2026-12-22）。镜像是人工维护的静态资料，不是运行时抓取。
- **禁止运行时抓取 HTML 页面**（帮助中心、控制台、定价页）：页面结构无契约保障，且违反"不猜读自然语言"原则。资料更新只能走离线人工核对与镜像修订。不拼接猜测端点、不探测服务；不复用余额契约的 OAuth 通道，不经过工具插件或事件总线。

## 能力协商

能力字符串统一为 `models.list`，以下三处必须一致，缺一即视为未声明：①plugin.hello 请求 capabilities；②宿主 hello 回复的能力交集；③同实例 provider.describe 结果 capabilities。仅对宿主核验过身份的受信 role=provider 实例、Ready 且协商 RPC 1.1 后生效。未声明时宿主**不得试发**，按「展示归属」降级；误调返回 `unsupported_method`。重启重新协商，不重放。能力不是授权，也不证明远端可用。

## 命令表

|命令|payload|初始预算|成功结果|
|---|---|---:|---|
|provider.models.list|`{config,cursor?,filter?}`，可选项为字符串|30 秒|`{items,nextCursor,source,updatedAt}`|

宿主→目标 Provider，无 sessionId。config 只在对应实例定向通道传递，secret 由主程序按地址与配置归属注入，与 voices.list 同规则；static 实现不得要求密钥有效、不得联网。cursor 为上一页返回的不透明字符串（≤4096）；filter ≤256 字符，按 id/name 不区分大小写子串匹配。空数组合法，末页 nextCursor 为 null。不占设备、不暂停待机、不阻塞会话命令或心跳。同实例并发 models.list 互斥，后到返回 `busy`；与 voices.list 相互独立可并行。

## 返回类型

result.payload 为 Saynextor 内部快照，非上游响应示例：

|字段|约束|
|---|---|
|items|数组，单页 ≤150，元素见下表；空数组合法|
|nextCursor|字符串或 null，末页 null|
|source|必填字符串，`remote` 或 `static`，见「数据源分级」|
|updatedAt|必填字符串，UTC ISO 8601；remote 为本次取得时间，static 为镜像核对日期|

items 元素：

|字段|约束|
|---|---|
|id|必填字符串 1..256，无空白/控制字符，不含密钥；稳定模型 ID，会话 config.model 原样传回|
|name|必填字符串 1..256，无控制字符，不含密钥；纯展示名，**不得拼接价格/能力注释**|
|toolCalling|可选布尔；缺失表示未知，不补 false|
|pricing|可选数组，结构化价格，见下；缺失表示未知，不补零|
|recommended|可选布尔，供应商标注的推荐项|
|notes|可选字符串 ≤200，展示备注（如"需业务空间"）|
|requiresConfig|可选字符串数组，引用 configSchema.properties 中已声明的字段名（如 workspaceId），宿主据此提示前置配置|

pricing 元素为 `{channel,amount,currency,unit}`：

- channel：枚举 `input_text` / `output_text` / `input_audio` / `output_audio`，只收录上游语义明确的计费通道；
- amount：十进制字符串，匹配 `[0-9]+(?:\.[0-9]+)?`，按上游精度原样保留，不经浮点、不舍入、不含指数或单位；
- currency：ISO 4217 代码（如 CNY），不混入代币或积分；
- unit：枚举 `1m_tokens` / `minute` / `second`，表示 amount 对应的计费单位；地域差异价格须注明地域（notes 或省略非默认地域项）。

同一模型内 channel+unit 组合不得重复；无法确认币种、单位或通道语义的价格项整项省略。已提供字段不得为 null、空白或非法值；快照不合法整包拒收。

## 拉取时机（核心约束）

仅两种触发：**进入语音供应商设置页**（describe 确认已声明能力后）拉取一次；**用户显式点击刷新**。无定时轮询、无启动预取、无会话启动自动刷新、无失败自动重试。加载中禁用重复点击；按页面代次与供应商丢弃迟到响应（对齐配置声明契约的表单规则）。刷新失败保留带 updatedAt 的旧快照并提示失败；从未成功则显示未知。切换供应商、离页或实例退出即取消在途请求并清空展示。结果仅驻留页面内存，不持久化、不自动保存。模型变更后宿主可重拉 voices.list（音色依赖模型系列），但不重拉 models.list。

## 数据源分级

|source|含义|updatedAt|义务|
|---|---|---|---|
|remote|本次经上游接口取得（MOSS GET /v1/models）|本次取得成功时间|失败按错误处理，不伪造|
|static|Provider 内置离线镜像（阿里云首版）|镜像核对日期（首版 2026-12-22）|维护者至少每 30 天对照官方文档核对一次并修订镜像；每次发布前必须核对|

界面必须标注来源：remote 显示获取时间；static 显示「静态镜像 · 日期」，宿主对 updatedAt 距今超 30 天的 static 目录显示「镜像超过 30 天未核对」提示。static 不得伪装 remote；remote 失败不得静默回落 static 冒充最新；remote 返回空目录显示空态并提示检查 Key 权限，**不回退静态 enum 掩盖**。镜像修订须同步更新 updatedAt 与存盘依据。

## 下架与成员校验

- **configure 只做格式校验**（非空、长度、字符集），不做目录成员校验：目录可能滞后、分页未取全或离线，保存不应被目录可用性阻塞。现行 Moss/Aliyun 的写死白名单校验须按此改造。
- 会话启动时上游拒绝已选模型 → `invalid_argument`，`details.field="model"`（不新增错误码），message 用固定文案提示刷新目录。宿主按 field=model 且 session.start 上下文提示「模型可能已下架，请在供应商设置刷新目录」。
- 已保存配置中的旧模型 ID **不静默替换**；不在当前目录时显示「不在当前目录」离线提示（对齐 voiceId 旧 ID 规则），保留原值直到用户显式更改。

## 展示归属

模型目录属于语音供应商页配置表单的 model 字段。configSchema 的 model 字段以 `x-source:"provider.models.list"` 标记动态来源（对齐音色的 x-source 规则）；宿主用目录渲染下拉，价格/工具/推荐由结构化字段渲染，**拼名方案（价格/（工具）拼进名称或 description）仅为无契约支持时的过渡降级**，新宿主+新插件不得再用。会话只传模型 ID，不传展示元数据。价格展示标注「参考价，以供应商账单为准」，不做金额换算或消费估算，不与余额/用量统计混算。

## 校验与安全

密钥只经定向 config 传递、不回显、不写日志；items 的 id/name 不得包含密钥子串（Provider 自查，同 voices.list）。filter/cursor 超限回 `invalid_argument` 并指字段。static 实现不联网、不要求密钥有效。宿主仅按本地策略投影已校验保存的配置，不取草稿或旧地址凭据。

## 错误处理

沿用[错误信封](错误码与异常处理.md)：未声明能力误调 `unsupported_method`；payload 不合规 `invalid_argument`（details.field）；并发 `busy`；上游鉴权失败 `auth_failed`；暂时不可用 `timeout` / `network_error`（retryable=true，仍需手动刷新）；用户取消 `cancelled`；快照不合法 `protocol_error`。业务失败不破坏语音连接。message 用本地固定文案，不透传上游原文。

## 样例

成功（static，阿里云，示意）：

```json
{"kind":"result","id":"p:6","name":"provider.models.list","replyTo":"h:5","payload":{"items":[{"id":"qwen-audio-3.1-realtime-flash","name":"Qwen-Audio-3.1-Realtime-Flash","toolCalling":true,"recommended":true,"pricing":[{"channel":"input_audio","amount":"6","currency":"CNY","unit":"1m_tokens"},{"channel":"output_audio","amount":"12","currency":"CNY","unit":"1m_tokens"}]}],"nextCursor":null,"source":"static","updatedAt":"2026-12-22T00:00:00Z"}}
```

下架模型启动失败（示意）：

```json
{"kind":"error","id":"p:9","name":"session.start","replyTo":"h:8","sessionId":"s1","payload":{"code":"invalid_argument","message":"模型不可用，请在供应商设置刷新模型目录。","retryable":false,"details":{"field":"model"}}}
```

## 验收

离线替身必须覆盖：空目录、分页游标、迟到响应按代次丢弃、并发 busy、下架模型启动失败与提示、static 日期与超 30 天提示、remote 失败保留旧快照、未声明能力不试发且回退 enum/description、configure 不做成员校验、密钥不回显。probe_plugin.py 扩展点（仅列出不实现）：describe 声明 models.list 时调用一次并校验 items/id/name/字符集/上限、nextCursor、source 枚举、updatedAt ISO 8601、pricing 数量字符串与枚举；static 供应商离线可验；remote 供应商离线预期结构化错误而非崩溃；未声明能力的供应商不发命令，仅核验回退 schema。真实联调（MOSS /v1/models 含 live 系列确认）须另获明确许可。

## 实施门槛与分期

- P1 本契约定稿（本文）。
- P2 宿主：能力协商、设置页集成（进页拉取/显式刷新/代次丢弃）、static 徽标与超期提示、下架提示、x-source 渲染。
- P3 Moss Provider：remote 实现。门槛：归档 /v1/models 原始响应样例；真实确认列表含 live 系列 ID；`moss-live-` 前缀过滤映射随官方文档核对；移除 Config() 写死白名单。
- P4 Aliyun Provider：静态表迁到结构化 items（含 pricing/toolCalling/recommended/requiresConfig），声明 models.list；保留 configSchema description 拼名作为旧宿主降级；镜像 30 天核对义务落到维护流程。
- 旧宿主+新插件：configSchema 静态 enum/description 双轨保留；新宿主+旧插件：回退 enum/description。依据不足时不声明能力，不得以探测或实际授权补齐资料。