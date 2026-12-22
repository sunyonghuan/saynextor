# MOSS MCP 与 OAuth 官方依据存盘

抓取日期：2026-12-22。来源：MOSS 开放平台文档（platform.moss.cn）与其 OAuth 发现端点。
用途：[Provider 余额查询契约](../../../0.0.1/contracts/Provider余额查询契约.md) 的实施依据。

## 文件

| 文件 | 内容 | 来源 |
|---|---|---|
| mcp-overview | MCP Server 概览、地址、鉴权、连接客户端 | https://platform.moss.cn/docs/mcp |
| mcp-auth | 授权与计费、登录授权四步、免费工具清单 | https://platform.moss.cn/docs/mcp/auth |
| mcp-tools | 工具列表，含 `get_usage` 语义 | https://platform.moss.cn/docs/mcp/tools |
| callback-rules | 回调安全规则（异步任务 webhook，非 OAuth 回调） | https://platform.moss.cn/docs/errors-and-limits/callback-rules |
| oauth-protected-resource | RFC 9728 受保护资源元数据 | https://moss-mcp.moss.cn/.well-known/oauth-protected-resource |
| oauth-authorization-server | RFC 8414 授权服务器元数据 | https://platform.moss.cn/.well-known/oauth-authorization-server/api/v1 |

`.html` 为原始页面，`.md` 为正文纯文本转换。

## 关键事实

### 1. 账户口径（重要，优于契约原假设）

官方《授权与计费》明确：

> MCP Server 通过 MOSS 账号登录授权，调用从**同一账户**的积分扣除，与直接调用 API 同价。
> 扣费账户：与直接调用 API 使用**同一账户和同一积分余额**。

契约原文写的是「未核验与语音 Key 同账户」。本次官方文档已给出同账户表述，
但仍未证明「某个具体语音 Key 与该 OAuth 登录账号属于同一账户」——用户可能用不同账号登录。
因此展示文案保留保守口径，不宣称已核验。

### 2. `get_usage` 语义（免费工具）

> 查看可用积分（**已扣除冻结**）、冻结积分、今日和本月已用（**按北京时间**），
> 以及近 7 天日均消耗和按此估算的可用天数。

映射到契约快照：
- `available` ← 可用积分（已扣冻结，**不再二次扣减**）
- `frozen` ← 冻结积分
- `usedToday` / `usedMonth` ← 今日/本月已用，供应商口径为北京时间
- `unit` ← `"积分"`
- 近 7 天日均与估算可用天数**不映射**（契约无对应字段，且非账户快照必需项）

### 3. OAuth 能力（满足桌面客户端实施门槛）

受保护资源元数据指向授权服务器 `https://platform.moss.cn/api/v1`。
授权服务器元数据关键字段：

| 字段 | 值 | 意义 |
|---|---|---|
| `authorization_endpoint` | `https://platform.moss.cn/api/v1/oauth/authorize` | 浏览器授权入口 |
| `token_endpoint` | `https://platform.moss.cn/api/v1/oauth/token` | 换取令牌 |
| `registration_endpoint` | `https://platform.moss.cn/api/v1/oauth/register` | **支持动态客户端注册（RFC 7591）** |
| `revocation_endpoint` | `https://platform.moss.cn/api/v1/oauth/revoke` | 撤销（RFC 7009） |
| `code_challenge_methods_supported` | `["S256"]` | **PKCE 必需** |
| `token_endpoint_auth_methods_supported` | `["none"]` | **public client，无需 client_secret** |
| `grant_types_supported` | `["authorization_code","refresh_token"]` | 授权码 + 刷新 |
| `authorization_response_iss_parameter_supported` | `true` | 回调须校验 `iss`（RFC 9207） |

结论：无需向官方申请固定 client_id，可动态注册；public client + PKCE 适合桌面端；
回调走 loopback（`http://127.0.0.1:<port>/`），符合 OAuth 原生应用惯例（RFC 8252）。

注意：`callback-rules` 那篇讲的是**异步任务 webhook**，禁止 localhost/私网，
与 OAuth 的 loopback 回调是两回事，不要混用其约束。

### 4. 授权管理

控制台「配置 › API 与 MCP」的 MCP 页可查看、断开已授权客户端；断开后需重新授权；
每个账号最多 200 条连接。远端撤权由用户在官方侧办理，与契约一致。

## 真实联调结果（2026-12-22，用户明确授权）

样本存盘：[get-usage-live-sample.json](get-usage-live-sample.json)

### 已验证通过

- OAuth 全链路成功：发现链 → 动态注册 → PKCE S256 → loopback 回调 → state/iss 校验 → 换取令牌。
  `provider.balance.authorize` 返回 `{authorized:true}`，`status` 由 false 翻转为 true。
- MCP 会话建立正常：`initialize` HTTP 200（protocolVersion `2025-06-18`，
  serverInfo `moss-mcp/dev`）→ `notifications/initialized` HTTP 202 → `tools/call` HTTP 200。
- 未授权时 `query` 返回 `auth_failed` 且不打开浏览器；`disconnect` 幂等；
  非法 payload 返回 `invalid_argument`；未知方法 `unsupported_method`。
- 进程退出后授权清除，需重新授权（与契约预期一致）。

### 阻塞项：get_usage 只返回自然语言，无结构化输出

`tools/list` 中 `get_usage` 的描述符**没有 `outputSchema`**
（对比 `generate_image` 有完整 outputSchema），`inputSchema` 为空对象、无任何可选参数。

`tools/call` 实际返回：

```json
{"content":[{"type":"text","text":"Available credits: 766.81 (0.00 frozen)\nUsed today: 178.59; used this month: 186.10\nAverage over the last 7 days: 25.88 per day; at this rate the available credits last about 29 days.\n"}]}
```

即英文散文，**没有** `structuredContent`，也没有 JSON 文本块。

契约《查询返回类型》明确要求：「不猜读自然语言、不透传原文」，
且「必填信息无法可靠取得则整次失败」。因此当前实现返回 `protocol_error` 是**正确行为**，
不是缺陷——它拒绝了对自然语言做正则猜测。

### 已解决：受控文本解析（方案 2，仅限 MOSS）

用户选定方案 2 并明确「只合适 MOSS」。契约已新增
[MOSS 文本快照例外](../../../0.0.1/contracts/Provider余额查询契约.md) 章节，
限定 `id=moss` + `balance.oauth` + `get_usage`，结构化优先，全匹配才接受。

实现：`BalanceSnapshot.FromMossText`，锚定 `Available credits:` / `(<num> frozen)` /
`Used today:` / `used this month:`，区分大小写。关键规则：
**标签存在但数值非法必须整次失败**，不得因严格正则不匹配而当作标签缺失静默省略
（首版实现有此缺陷，已由测试捕获并修正为「宽松捕获标签 + 独立数值校验」）。

### 最终联调结果（真实取数成功）

```
authorize            → {"authorized":true}
query-1              → {"accountSource":"oauth","available":"766.81","unit":"积分",
                        "frozen":"0.00","usedToday":"178.59","usedMonth":"186.10",
                        "queriedAt":"2026-12-22T08:59:30Z"}
query-2（重复刷新）    → 同上数值，queriedAt 递增（每次真实取数）
disconnect           → {"authorized":false}
query-after-disconnect → auth_failed「账户授权已失效，请重新连接。」stage=query
```

7 日均值与估算天数未映射（契约无对应字段）。原文未进入快照或日志。

### 维护义务

官方一旦提供 `outputSchema` / `structuredContent`，应移除文本例外分支。
每次真实联调须核对英文标签仍匹配；上游改文案即失效，届时按临时故障处理，不放宽规则。

## 凭据持久化（2026-12-22，用户明确授权不加密）

存储位置：`<插件目录>/data/balance-oauth.json`，明文 JSON，仅
`issuer` / `accessToken` / `clientId` 三个字段。不保存 refresh_token。

- 构造 `Balance` 时载入；只认 `issuer == https://platform.moss.cn/api/v1` 的凭据。
- 授权成功后落盘；**正常退出保留**（`Dispose` 只清内存，不删盘）。
- **断开或授权失效即删除**盘上副本（`Clear` = 清内存 + 删文件）。
- 文件损坏或不可读视为未授权，不影响语音链路。
- 绝不写入宿主 settings、日志、诊断或遥测。

风险提示：明文令牌等同于账号凭据，拿到该文件即可调用该账户的计费工具。
便携包携带该目录时需注意分发范围。
