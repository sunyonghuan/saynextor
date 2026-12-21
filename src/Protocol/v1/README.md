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

会话身份、订阅范围、replyTo 与请求匹配、deadline、去重、配置及工具动态参数由宿主和对应插件按上下文校验。内部事件和 doctor CLI 不属于标准流 RPC。安装路径仍须检查实际路径未逃逸包目录。可选扩展字段不能改变已定义语义。

复核：仓库根目录执行 `python -m json.tool src/Protocol/v1/协议入口.schema.json` 检查语法，再以 Draft 2020-12 校验器逐行检查样例。错误调用是合法报文，只有无效请求应被拒绝。跨进程与跨语言验证留到软件开发完成后。

## RPC 1.1 反馈事件

新增 wake.detected 和 audio.output.level；旧连接保持 1.0 主题范围。

[反馈事件决策](../../../docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](../../../docs/0.0.1/插件开发与订阅示例.md)
