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

## 未验证项

- 未实际发起授权、未调用 `get_usage`（契约要求真实联调须另获明确许可）。
- `get_usage` 的**具体 JSON 字段名与嵌套结构**官方文档未给出，只描述了语义。
  实现时须在真实响应上核对，不得猜测字段名；无法可靠取得则整次失败。
