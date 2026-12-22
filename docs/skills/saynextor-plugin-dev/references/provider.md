# 语音管线（role=provider）

对齐源码：`src/Providers/Moss/{Program,Protocol,Live,ToolRpc,Doctor,Preview}.cs`、宿主 `VoiceSession.cs`/`ToolScope.cs`。先读 `rpc.md`。

## 1. 职责边界

- 会话音频采集/播放、编解码、上游鉴权与双向协议全在 provider 进程；音频不经 RPC。不监听唤醒词（宿主负责）。
- 宿主是 sessionId 唯一分配者；进程重启不复用。同时只有 1 个会话 provider。
- provider **无事件订阅权**（events.subscribe 回 unsupported_method）；上行事件直接发布，宿主校验归并后转发。
- 设备交接：宿主先停唤醒监听并释放麦克风才发 session.start；stop 确认 released 后宿主才恢复监听。released=false 或超时 → 宿主进入 recovering 并回收进程。

## 2. 宿主→provider 命令

| 命令 | 前置 | 请求 payload | 成功 result | 超时 |
|---|---|---|---|---|
| provider.describe | 握手后 | `{}` | `{id,displayName,version,configVersion,protocolMajor,protocolMinor,capabilities,configSchema}` | 5000 |
| provider.configure | 同上 | `{config}` | `{valid:true}`（仅校验，不打开设备） | 5000 |
| provider.voices.list | 声明 voices.list | `{config,cursor?,filter?}` | `{items:[{id,name,locale,style,preview?}],nextCursor,source,updatedAt}` | 30000 |
| provider.voices.preview | — | **已废弃**，回 unsupported_method | 试听走 preview-once CLI（§5） | — |
| provider.balance.status | 声明 balance.query + balance.oauth | `{}` | `{authorized}`（只读本地，不联网） | 5000 |
| provider.balance.authorize | 同上，用户单独确认后 | `{}` | `{authorized:true}`（校验完成才返回） | 120000 |
| provider.balance.query | 声明 balance.query + 唯一模式标记 | OAuth `{}`；Key 模式按白名单 `{config}` | 账户快照，见下 | 30000 |
| provider.balance.disconnect | 仅 OAuth | `{}` | `{authorized:false}`（幂等） | 5000 |
| session.tools | 连接级，可会话前 | `{revision,items}`（合并全量，限定名） | `{revision}` | 5000（宿主启动窗口内等待 30s，见下） |
| session.start | idle | `{mode,config,inputDeviceId?,outputDeviceId?}` + sessionId | `{state:"listening"}`（上游与设备均就绪） | 30000 |
| session.input | listening | `{text}` + sessionId | `{accepted:true}`（需声明 session.text 能力） | 5000 |
| session.interrupt | thinking/speaking | `{responseId}` + sessionId | `{state:"listening"}`（清空待播队列） | 5000 |
| session.stop | starting/活动 | `{reason}` + sessionId | `{released:true}`（停播、关连接、释放设备） | 5000 |

- 设备 ID 字符串，`default` 表系统默认。mode 默认 voice；text 模式不传设备、不开音频，未声明 `session.text` 能力回 unsupported_capability，不得静默改开麦。
- describe 身份须与 hello 一致；`configVersion` 从 1 起独立递增。configSchema 为 JSON Schema 子集：string/integer/number/boolean/enum + title/description/required/default；`format:"secret"` 表密钥；`x-source:"provider.voices.list"` 表音色下拉。
- 校验失败 `invalid_argument` + `details.field` 指字段名，不回显原值。密钥由宿主定向注入，明文存宿主 `settings/settings.json`，provider 不持久化、不写日志。
- session.tools：上游不能热更新回 unsupported_capability（宿主提示下次会话生效）；名称/长度/字符集适配由 provider 负责，按会话保留可逆映射，无法无损表示回 unsupported_capability 并指明工具。
- session.tools 在会话启动窗口内（Connected 之前）必须**立即**回复 `{revision}`：校验后暂存该目录，随首个 `session.update` 送上游确认；窗口内多次到达只保留最新一份，被覆盖者回 `conflict`。会话建立后再到达的走热更新路径，确认可延后到 `session.updated` 回显。宿主单次等待预算 30 秒（与 session.start 一致）；超时/busy 时以 750ms 退避重发同一 `revision` 最多 2 次；重试收到 `conflict` 表示首次已被采纳，宿主视为已确认。`unsupported_capability` 不重试。provider 不要对同一连接并发确认，也不要把已确认的 revision 再判冲突。

## 3. provider→宿主上行

事件（p: 方向自配 seq，按主题从 1 递增；**不带 revision**，宿主转发时重分配）：

| 事件 | payload | 规则 |
|---|---|---|
| session.state | `{state,responseId?}` | 只上报 listening/thinking/speaking；thinking/speaking 必带 responseId；starting/stopping/recovering/idle 归宿主 |
| provider.connection | `{state}` | 五态见 animation.md §2；无 sessionId |
| audio.level | `{level}` | 麦克风 0..1；带 sessionId |
| caption.changed | `{segmentId,text,final}` | 全文替换语义；回答段用 `assistant:<responseId>`；final 必达 |
| audio.output.level (1.1) | `{level}` | 仅 speaking；采样实际播放消耗 PCM 峰值/32768；打断/排空/退出立即归零 |
| session.ended | `{reason,released}` | 主动断线/结束时清理后直发；宿主合并并发 stop，同会话收尾一次 |

命令：`tool.request {callId,name,arguments}`（command，带 sessionId，30000）。name 用宿主下发的**限定名**（`<pluginId>.<tool>` 或 `host.hangup`）；结果 `{callId,value}` 只回本连接。会话内按 callId 去重：同参数共享在途/缓存，参数冲突 `conflict`；超时不自动重试。`host.hangup` 参数 `{}`，宿主回 accepted 后自行下发 session.stop。

## 4. 会话时序（voice）

```
宿主: 停监听→释放麦克风→session.start
provider: 连接上游→打开设备→result{state:listening}
provider: session.state thinking{responseId} → speaking{responseId}
          caption.changed / audio.output.level 持续上报
          回答完→session.state listening（responseId 清空）
宿主: session.interrupt{responseId}→provider 清队列→result{state:listening}
宿主: session.stop{reason}→provider 停播/关连接/释放设备→result{released:true}
```

启动失败先清理再回 error（auth_failed/network_error/device_unavailable 等）；超时宿主进入停止流程。打断只终止当前回答，挂断终止整个会话。

## 5. 独立 CLI（不经 RPC，配置走 stdin 单行 JSON）

| CLI | 输入 | 退出码 |
|---|---|---|
| `doctor --config-stdin --json` | 完整配置对象 | 0 通过 / 2 配置 / 3 网络 / 4 鉴权 / 5 协议 / 6 超时 / 7 不可验证 |
| `preview-once --allow-billing --config-stdin --json` | 仅 `{apiKey,voiceId}`，多余字段无效 | 0 成功 / 2 输入 / 3 合成失败 / 4 音频异常 / 5 播放异常 |

- doctor 不打开设备、不计费、不提交密钥；TCP 可达不代表密钥有效，厂商限制标 not_testable。
- preview-once 用指定音色合成固定示例文本并播放后退出；每次产生一次 TTS 计费，`--allow-billing` 是显式确认；同一时刻仅一个试听进程，宿主在停止/离页/关窗时终止。
- 密钥不进命令行参数、日志与输出。无参数启动即 stdio RPC 模式。

## 6. 验收

- `python scripts/probe_plugin.py <exe> --manifest plugin.json`：握手→describe→configure（空配置应 invalid_argument 而非崩溃）→shutdown。不启动会话、不开设备、不计费。
- 真实语音联调按 `docs/0.0.1/真实语音联动前核对.md` 执行，需用户明确授权（计费/麦克风）。

## 7. 余额查询（RPC 1.1 可选，默认关闭）

契约：`docs/0.0.1/contracts/Provider余额查询契约.md`。MOSS 已实现，阿里云未接入。

- 能力协商三处必须一致：hello 请求 `capabilities`、宿主回复交集、同实例 describe 的 `capabilities`，
  均含 `balance.query` 且**恰好一个**模式标记（`balance.oauth` 或 `balance.apiKey`）。双模式或缺一即不支持。
- describe 结果扩展 `balance` 对象，须精确匹配三行之一：
  `{oauth,fixed,[]}` / `{apiKey,fixed,["apiKey"]}` / `{apiKey,custom,["apiKey","endpoint"]}`。
  这是余额专用白名单，不是整个 configSchema 的授权。
- 快照字段：`accountSource`、`available`、`unit`、`queriedAt` 必填；
  `frozen`/`usedToday`/`usedMonth` 可选。数量是十进制字符串，**原样保留上游精度**，
  不经浮点、不舍入、不含指数；缺失即省略，不补零。整数形态可无损接受，带小数点的 JSON number 拒收。
- 仅手动刷新一次，无启动/登录后/定时/自动重试。同实例授权与查询互斥（冲突 `busy`），断开优先。
  临时失败可保留带时间的上次结果；`auth_failed` 立即清空并要求重新连接。
- OAuth 凭据只在 Provider 实例内存，退出即清除，故宿主页面需持有长驻 peer；
  不保存 refresh_token。授权码、令牌、回调参数不得进入 RPC、日志、设置或遥测。
- MOSS 实现参考 `src/Providers/Moss/Balance.cs` 与 `BalanceSnapshot.cs`；
  归一化纯函数已抽离，离线替身见 `tests/Unit/BalanceContractTests.cs`。

### MOSS 文本快照例外（仅限 MOSS）

MOSS `get_usage` 无 `outputSchema`，只返回英文散文。契约已开一个**仅限 MOSS**的例外：
结构化优先（有 `structuredContent` 或 JSON 文本块必须走结构化），否则按固定英文标签解析
`Available credits:` / `(<num> frozen)` / `Used today:` / `used this month:`。
全匹配才接受：必填缺失、数值非法、标签重复、匹配块不唯一均整次失败。
**其他 Provider 一律不得援引此例外。** 实现见 `BalanceSnapshot.FromMossText`。

### 凭据存储由 Provider 自决

契约不规定 OAuth 凭据的存储介质，宿主也不读取。MOSS 选择明文持久化到
`<插件目录>/data/balance-oauth.json`（issuer/accessToken/clientId），重启免重复授权；
正常退出保留，断开或失效即删除。不保存 refresh_token，不写入宿主 settings 与日志。
