# Saynextor 主程序接入 MOSS Live

本页说明 0.0.1 工作区源码路径。尚未构建、发布、联机或验证设备。参见[契约](contracts/README.md)、[报文](../../src/Protocol/v1/README.md)、[供应商说明](../../src/Providers/Moss/README.md)。

## 部署受信插件

准备 .NET 10 SDK 和目标平台 NativeAOT 工具链。以下是后续获准发布时的示例命令，本轮未执行。以 Windows x64 为例，在仓库根目录分别发布：

```powershell
dotnet publish src/Host/Netor.Saynextor.App -c Release -r win-x64 -o out/host
dotnet publish src/Providers/Moss -c Release -r win-x64 -o out/provider
```

在 `out/host/plugins/moss/` 创建包。将 `out/provider/plugin.json`（源文件为 [plugin.json](../../src/Providers/Moss/plugin.json)）复制到包根，其余程序及运行依赖复制到对应 RID 子目录。以同架构 SDL2 ≥ 2.0.5 为例：

```text
out/host/Saynextor.exe
out/host/plugins/moss/plugin.json
out/host/plugins/moss/win-x64/moss.provider.exe
out/host/plugins/moss/win-x64/SDL2.dll
```

也可用设置页显示的用户插件根目录，两个根只装一份，重复身份都会隔离。清单不能只留在 RID 下。支持 win、linux、osx 的 x64 和 arm64，按当前 RID 替换发布参数和子目录。Unix 入口 `moss.provider` 需执行位；Linux 提供可解析的 `libSDL2.so`，macOS 提供 `libSDL2.dylib`，确认本机动态加载路径、签名与录音授权。不要用链接替代入口。SDL2 不随源码附送。重启后在设置检查隔离原因。宿主不提供沙箱或签名认证，只安装可信包。

## 首次调用

1. 普通启动只扫描清单。语音供应商 → 选择 moss → 读取配置。临时进程主动发 `plugin.hello`，宿主核对身份后请求 `provider.describe`。MOSS 此阶段不联网、不开设备。
2. 输入 API 密钥、选模型，按需点音色右侧刷新图标，使用当前未保存配置联网读取账号目录；可取消或重试。选择音色或保留供应商默认，按需填写回答规则和欢迎语（留空关闭）。点击校验并保存，`provider.configure` 仅验证格式，不代表上游鉴权成功。密钥默认遮盖，可显隐；固定端点校验保存后明文落盘。没有测试账户回退。`AppContext.BaseDirectory/settings/settings.json` 保存选择和按供应商区分的模型、音色稳定 ID（`voiceId`）、欢迎语、回答规则及版本，不要在这些普通文本字段填入凭据。
3. 核对默认麦克风、扬声器及系统权限。概述点击麦克风后，独立会话进程重新校验配置并发送 `session.start`。**此步会向上游发送音频，可能计费**。欢迎语由 MOSS 自行处理。启动前同步 `session.tools`，不调用 doctor 或 welcome-once。
4. 聆听时查看输入峰值；思考或说话时打断只取消当前 responseId。方形按钮或工具页挂断结束会话，关窗也等待清理。停止失败时回收子进程，以 released 或进程退出作为释放依据；都无法确认则保持恢复中。没有独立的系统设备探测。

## 对照源码与限制

- `src/Host/Netor.Saynextor.PluginRuntime/PluginPeer.cs`、`Rpc.cs`：管道、握手、心跳、关联、取消、限流；控制队列满直接断开，比契约建议的持续 2 秒更保守。未注册反向方法返回 unsupported_method。
- `src/Host/Netor.Saynextor.Core/VoiceSession.cs`：会话、连接、音量、旧实例隔离；`LocalSettings.cs` 只持久化白名单偏好。
- `src/Host/Netor.Saynextor.App/ProviderForm.cs`、`VoiceUi.cs`、`Pages.cs`、`SoundRing.cs`：字符串和枚举表单、EventHub 1.2.8 订阅、UI 线程刷新。保留 Arc 标题栏。试听限官方页面有明确 ID 映射的公开样音（见 Provider README）。未实现完整 JSON Schema、唤醒、外部动画或跨进程事件订阅。
- 后续验收：确认依赖和 AOT 兼容性，检查三平台部署、密钥遮盖与重启隔离、启动中挂断、欢迎语打断、断网和异常退出后重开设备。真实会话需另行授权。

## 工具调用接入与限制（静态审查）

- 依据 `contracts/工具插件契约.md`、`contracts/RPC基础通信契约.md` 和 `src/Protocol/v1/方法/` 下四个工具 Schema。`src/Host/Netor.Saynextor.App/Pages.cs` 按已启用 ID 选择受信 tools 包，通话时才启动；不把供应商配置发给工具。关闭开关撤销路由并取消在途调用，无法撤销已经产生的副作用。
- `src/Host/Netor.Saynextor.Core/VoiceSession.cs`、`ToolScope.cs`：每次开会话创建独立目录、调用表及取消域。工具进程通过 PluginPeer 走 hello、主动 tools.catalog、心跳、tool.invoke 和 shutdown；并行握手，不等慢插件。按实例递增 revision，合并限定名全量快照串行同步，确认后才路由。异常退出移除，当前未做自动重启，可重新启用。相同 callId 共用在途任务或已完成结果，冲突拒绝，不跨会话重试；单会话最多记录 4096 次调用。
- 参考实现 `src/Tools/Notes`（`notes.tools.exe`，插件 ID `notes`）：`tools` 角色，握手后主动上报静态目录（write / append / read / delete / list），文本落在插件自己的 `data/` 目录，拒绝任何逃出该目录的路径。已通过协议级回归（`Tests/Integration/ToolsLink/notes-protocol-check.py`）和真实 `PluginPeer` 链路测试（`Tests/Integration/ToolsLink`）。打包由 `scripts/Pack-WinX64.ps1` 固定清单哈希。
- `ToolSchema.cs` 仅支持显式 type、嵌套 properties、required、布尔 additionalProperties、items、enum 及部分注释字段；integer 按 Int64，未支持的约束整批拒绝。`host.hangup` 仅接受空对象。`src/Host/Netor.Saynextor.PluginRuntime/Rpc.cs` 单写循环刷出成功 result 后通知 VoiceSession，核对连接和会话再异步停止。停止中可重放同一挂断结果。处理反向请求不占用读循环，外层剩余时间约束内层 RPC。
- `docs/common/MOSS/WSS.md:58–59、236–240、325–353、489–517` 明确支持前台函数。`src/Providers/Moss/ToolRpc.cs`、`Program.cs` 将插件 ID 中短横线转 `_h`、分隔点转 `_d`，例如 `host_dhangup`，只按映射反查；超 64 字符或 128 项拒绝快照。反向命令出队时分配 p:id，按 replyTo、sessionId 和 callId 配对。使用 JsonNode 和基础类型，不新增反射序列化。
- `Live.cs`、`LiveTools.cs`、`Playback.cs`：启动前的本地确认只表示已接收目录。如指定音色，先等待 `voice_changed` 确认，再配置回答规则，随后单独发 session.update.session.tools，核对 session.updated.data.error 与 data.tools；拒绝或等候超过 2.5 秒不启用工具，继续普通语音，传输故障仍按连接失败处理。通话中整表更新经音频循环发送，超时后禁止继续更新以免误配迟到回执。仅同步函数，未声明后台任务、委派或异步副作用。慢工具可能拖延该轮回答。
- `response.function_call_arguments.done` 与 `response.done` 的 data.response.output 按 call_id 去重；arguments 是 JSON 字符串，转对象后交宿主校验。无需字幕判断。后台执行、单路写 WebSocket，conversation.item.create 回填 function_call_output，普通结果收到 conversation.item.created 后逐个以 response.call_ids 续答。挂断成功不续答，尽力在 session.close 前写结果，不保证云端已确认。未编译、测试、执行插件或进行真实语音验收；NativeAOT 和并发时序仍需另行验证。


### MOSS 本地配置修订

Windows、Linux、macOS 统一将固定端点 MOSS 的密钥以明文保存在主程序启动目录 `settings/settings.json` 的 `voice.moss.apiKey`。此规则取代旧的仅内存或 Windows 保护说明。原保护文件不再读取或迁移；旧用户首次需重新填写并校验保存。再次读取同版本配置时回填，默认掩码，可主动显示。不写日志、诊断或普通事件。

## 系统提示词和欢迎语

语音供应商 → MOSS → 读取配置 → 修改后校验并保存。沿用 v1 字段，原“回答规则”值保留。按供应商保存，手动开启和待机唤醒共用同一份配置，下一次新会话生效。

- 系统提示词 `instructions`：最多 16000 个 Unicode 字符，支持多行，非空时经 session.update 写入 session.instructions。留空使用新会话默认行为。它不是需要朗读的文案。
- 欢迎语 `welcomeText`：最多 2000 个 Unicode 字符。旧配置无字段时采用供应商默认值；显式空字符串或全空白禁用播报，不回退默认。启用时由 Provider 在会话初始化后通过 response.create 的 response.speech 播报一次。
- 验收：分别保存多行规则与自定义欢迎语，重启复核；清空欢迎语后保存重启，确认不播报且规则、音色保留。再清空提示词确认恢复默认。测试唤醒词及 doctor 不触发欢迎语。

## RPC 1.1 反馈事件

1.1 的 audio.output.level 仅接收当前会话 speaking 的有限 0..1；中断或退出播放补零，idle 清快照。1.0 仅保留原输入电平。

[反馈事件决策](contracts/反馈事件决策.md) · [插件开发与订阅示例](插件开发与订阅示例.md)
