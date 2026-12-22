# Saynextor RPC v1 · 报文索引

[契约说明](../../../docs/0.0.1/contracts/README.md) · [协议入口](协议入口.schema.json) · [消息信封](消息信封.schema.json) · [错误 payload](错误信息.schema.json) · [事件报文](事件报文.schema.json) · [插件清单](插件清单.schema.json) / [清单示例](样例/插件清单.json)

采用 Draft 2020-12。协议入口涵盖本版全部已知报文，按方法也可只加载对应文件。先读通用信封，未知方法返回 unsupported_method。身份由宿主按实际连接绑定，方向前缀不能替代角色校验。新增方法时同步更新入口、分项和样例。

[成功调用](样例/成功调用.jsonl) 和 [错误调用](样例/错误调用.jsonl) 每两行对应一次独立请求，分别以 result 或队列饱和 busy 结束。两份文件不能连续重放。[无效请求](样例/无效请求.jsonl) 每方法一条，按表顺序故意缺字段、破坏空参数或填写无效模式。[事件](样例/事件.jsonl) 为独立帧；[握手与订阅](握手与订阅.jsonl) 为连续场景。

|方法 Schema|请求方→目标|顶层 sessionId|建议超时 ms|两份调用文件行号|
|---|---|---|---:|---|
|[plugin.hello](方法/plugin.hello.schema.json)|插件→宿主|不带|5000|1–2|
|[plugin.ping](方法/plugin.ping.schema.json)|宿主→插件|不带|3000|3–4|
|[plugin.shutdown](方法/plugin.shutdown.schema.json)|宿主→插件|不带|3000|5–6|
|[events.subscribe](方法/events.subscribe.schema.json)|插件→宿主|不带|5000|7–8|
|[provider.describe](方法/provider.describe.schema.json)|宿主→Provider|不带|5000|9–10|
|[provider.configure](方法/provider.configure.schema.json)|宿主→Provider|不带|5000|11–12|
|[provider.voices.list](方法/provider.voices.list.schema.json)|宿主→Provider|不带|30000|13–14|
|[provider.voices.preview](方法/provider.voices.preview.schema.json)|宿主→Provider|不带|30000|15–16|
|[tools.catalog](方法/tools.catalog.schema.json)|Tools→宿主|不带|5000|17–18|
|[session.tools](方法/session.tools.schema.json)|宿主→Provider|不带|5000|19–20|
|[session.start](方法/session.start.schema.json)|宿主→Provider|必填|30000|21–22|
|[session.stop](方法/session.stop.schema.json)|宿主→Provider|必填|5000|23–24|
|[interaction.start](方法/interaction.start.schema.json)|Animation→宿主|不带|30000|25–26|
|[interaction.hangup](方法/interaction.hangup.schema.json)|Animation→宿主|必填|5000|27–28|
|[interaction.text](方法/interaction.text.schema.json)|Animation→宿主|必填|5000|29–30|
|[session.input](方法/session.input.schema.json)|宿主→Provider|必填|5000|31–32|
|[interaction.interrupt](方法/interaction.interrupt.schema.json)|Animation→宿主|必填|5000|33–34|
|[session.interrupt](方法/session.interrupt.schema.json)|宿主→Provider|必填|5000|35–36|
|[tool.request](方法/tool.request.schema.json)|Provider→宿主|必填|30000|37–38|
|[tool.invoke](方法/tool.invoke.schema.json)|宿主→Tools|必填|30000|39–40|
|[provider.balance.status](方法/provider.balance.status.schema.json)|宿主→Provider|不带|5000|41–42|
|[provider.balance.authorize](方法/provider.balance.authorize.schema.json)|宿主→Provider|不带|120000|43–44|
|[provider.balance.query](方法/provider.balance.query.schema.json)|宿主→Provider|不带|30000|45–46|
|[provider.balance.disconnect](方法/provider.balance.disconnect.schema.json)|宿主→Provider|不带|5000|47–48|

会话身份、订阅范围、replyTo 与请求匹配、deadline、去重、配置及工具动态参数由宿主和对应插件按上下文校验。内部事件和 doctor CLI 不属于标准流 RPC。安装路径仍须检查实际路径未逃逸包目录。可选扩展字段不能改变已定义语义。

复核：仓库根目录执行 `python -m json.tool src/Protocol/v1/协议入口.schema.json` 检查语法，再以 Draft 2020-12 校验器逐行检查样例。错误调用是合法报文，只有无效请求应被拒绝。跨进程与跨语言验证留到软件开发完成后。

## RPC 1.1 反馈事件

新增 wake.detected 和 audio.output.level；旧连接保持 1.0 主题范围。

[反馈事件决策](../../../docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](../../../docs/0.0.1/插件开发与订阅示例.md)

## RPC 1.1 可选账户能力（默认关闭）

新增 provider.balance.status / authorize / query / disconnect 四条宿主→Provider 定向命令，
以及 provider.describe 结果的可选 balance 对象（凭据模式白名单）。
仅对协商 RPC 1.1、且 hello 请求、宿主能力交集、describe 三处同时声明
`balance.query` 与唯一模式标记的受信 Provider 生效；1.0 与旧端不支持，不试发、不降级猜测。

`provider.balance.query` 是余额及消费的唯一入口，仅手动刷新一次；
status/authorize/disconnect 仅 OAuth 模式，Key 模式误调返回 unsupported_capability。
成功快照的数量为十进制字符串，按上游精度原样保留；可选字段缺失即省略，不补零。

成功调用 41–48 行为 OAuth 正常路径与 Key 模式示例，49–50 行为 Key 模式固定端点查询；
错误调用 41–44 行为授权失效与 Key 模式误调。契约见
[Provider 余额查询契约](../../../docs/0.0.1/contracts/Provider余额查询契约.md)，
官方依据见 [MOSS MCP 存盘](../../../docs/common/MOSS/MCP/README.md)。
