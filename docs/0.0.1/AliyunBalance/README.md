# 阿里云余额/额度接口调研存盘

抓取日期：2026-12-22。来源：阿里云帮助中心（help.aliyun.com）。
抓取方式：文档正文内嵌于页面 `window.__ICE_PAGE_PROPS__` 的 `docDetailData.storeData.data.content`；
产品目录树取自 `https://help.aliyun.com/help/json/menupath.json?alias=<产品别名>&website=cn&language=zh`。
`.json` 为 `{code,data:{alias,content}}` 原始正文，`.md` 为纯文本转换。

## 结论摘要

阿里云**有**官方账户余额查询接口，但**不在百炼（Model Studio）产品下**，而在「费用与成本」BssOpenApi；
且**只支持阿里云 AccessKey 签名，不支持百炼语音 API Key（`sk-`）**。详见 [余额接入调研结论](../阿里云余额接入调研结论.md)。

| 文件 | 标题 | 原始页面 |
|---|---|---|
| query-account-balance | QueryAccountBalance - 查询用户账户余额信息 | https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-queryaccountbalance |
| get-fund-account-available-amount | GetFundAccountAvailableAmount - 查询资金账户可用金 | https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2023-09-30-getfundaccountavailableamount |
| bss-endpoint | BssOpenApi 服务接入点 | https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-endpoint |
| monitor-account-balances | 监控账户余额（可用额度口径） | https://help.aliyun.com/zh/user-center/monitor-account-balances |
| bill-query-and-cost-management | 账单查询与成本管理 | https://help.aliyun.com/zh/model-studio/bill-query-and-cost-management |
| get-billing-overview | GetBillingOverview - 查询账单概览 | https://help.aliyun.com/zh/model-studio/api-modelstudio-2026-02-10-getbillingoverview |
| get-subscription-stats | GetSubscriptionStats - 获取订阅席位与额度统计 | https://help.aliyun.com/zh/model-studio/get-subscription-stats |
| token-plan-api-authentication | Token Plan API 认证 | https://help.aliyun.com/zh/model-studio/token-plan-api-authentication |
| token-plan-usage-quota | Token Plan 用量与额度 | https://help.aliyun.com/zh/model-studio/token-plan-usage-quota |
| new-free-quota | 新人免费额度 | https://help.aliyun.com/zh/model-studio/new-free-quota |

## 关键事实

1. `QueryAccountBalance`（BssOpenApi 2017-12-14，RPC 风格）无请求参数，返回
   `Data.AvailableAmount`（可用额度）、`AvailableCashAmount`（现金余额）、`CreditAmount`（信控额度）、
   `MybankCreditAmount`、`QuotaLimit`、`Currency`（CNY/USD/JPY），均为**字符串**。
   RAM 权限点 `bss:DescribeAcccount`（官方拼写如此，三个 c）。
2. 公网接入地址：中国站 `business.aliyuncs.com`；国际站 `business.ap-southeast-1.aliyuncs.com`。
3. 可用额度口径（官方公式）：`现金余额 + 信控额度 + 信控退款 - 当月未结清 - 历史未结清`，
   **可能为负**；**不含代金券/储值卡**。
4. 百炼侧只有**消费**类接口（`GetBillingOverview`/`GetBillingTrend`，按月账单金额），
   以及 Token Plan 的 `GetSubscriptionStats`（`SeatRemainingCredits` 剩余 Credits），
   **都不是账户余额**；三者均要求 AccessKey 签名（ACS3-HMAC-SHA256），明确不支持 `Authorization: Bearer {API_KEY}`。
5. 百炼免费额度是**按模型独立的 Token 额度**，只能在控制台查看，文档未提供余额查询 OpenAPI。
6. Token Plan 文档明确：「免费额度、资源包、节省计划和账户余额：属于阿里云百炼按量计费体系，与 Token Plan 额度相互独立」。
