# 插件事件广播验收

独立的 .NET 10 控制台测试项目。获准运行后使用生成的 PluginEventTests 应用宿主直接执行，不能用 dotnet 加 DLL 代替。父进程先调用 tests/Unit 下的单元用例，再以自身可执行文件启动多个独立夹具，通过标准流验证确认握手响应后自主订阅、非法替换保留旧订阅、快照水位、主题序列、真实目录变化、字幕终稿、音量、连接和停止。仅使用内存配置，无需真实插件、账户或音频设备。断言失败或超时即失败。

宿主按 voice → ToolScope → bridge → peer 顺序加锁。订阅在读循环中同步登记，控制队列中的快照响应先于普通队列中的新事件写出。重新订阅清除旧增量，空数组退订；关闭连接时注销。1.0 动画可订阅五个公开主题，1.1 另可选瞬时唤醒与播放电平，工具仅在启用的会话范围内订阅 session.state。目录按已接入工具声明与 host.hangup 统计，退出会话后为零。没有工具目录时不按偏好数猜测。动画切换不控制语音会话。

## 会话中重连与慢读隔离

会话中再次打开动画订阅实例，检查快照包含 listening、连接、当前音量、终稿字幕与工具数。模拟慢读进程在确认就绪后停止读管道 15 秒，只向该连接注入十个 128 KiB 合成字幕帧，要求 10 秒内回收，原动画仍能查询状态，新动画能接收结束。此用例验证写阻塞隔离，不等同于验证队列满 2 秒的精确计时。使用独立进程模拟，不访问声卡或云服务。

## 回答中断开与恢复

`Program.cs` 接续调用 `AnswerRecovery.cs`。父进程用真实 VoiceSession、PluginPeer 和 PluginEventBridge；独立 Provider 夹具按 `src/Providers/Moss/Playback.cs` 的段命名发标准流事件，动画子进程复用生产 AtomState。命名管道只传两个放行字节，不传状态或字幕。获准后按上文运行应用宿主，以下检查必须全部通过：

1. thinking 先出「开头」，speaking 可见后关闭首个动画。放行 Provider，在缺席期间发「断开期间」、用户终稿、旧回答、同段异会话终稿，最后以输入电平 .75 确认宿主已处理前序帧。
2. 新进程仅凭订阅响应恢复 speaking/r、「断开期间」、connected、.75 和内置工具数 1。收到子进程确认前禁止发续写。随后只接收高于快照水位的增量，全文替换为「续写」「终稿」，拒绝终稿改写。
3. 真正调用 InterruptAsync，核对 sessionId、responseId，回 listening 后清屏；再发旧轮终稿，新订阅快照不得含字幕。停止后原恢复实例应看到 idle、空文本和零电平。超时或断言失败即失败。此项不验证真实 MOSS、窗口首帧或自动拉起。

## 多插件自主订阅与反馈联合验收

`FeedbackProbe.cs` 的每个插件有独立清单 ID、进程、协议版本、主题方案和收帧记录。共用上述回答恢复会话。父进程仅发阶段指令与状态查询，订阅命令由子进程经 stdout 发起。`test.status` 是同一连接普通队列的顺序检查点；它不能证明尚未入队的延迟帧不会出现。用后续阶段再次查询存活与计数，不用固定睡眠推断无事件。

|插件|预期行为|
|---|---|
|probe-silent|1.1 协商 events.initialSnapshot 但不发订阅。收到任一事件即失败，结束时仍能应答且首次快照任务未完成。直接连接 PluginPeer，不走 App 等待策略。|
|probe-input|1.0 只订输入；分别混入两个新主题的替换均须 invalid_argument，仍收到 .75。|
|probe-output|1.1 只订输出；重复、未知及 session.ended 混合请求整单拒绝，仍收到 .25 和打断零，不得收到输入。|
|probe-switch|仅订 wake.detected，命中时恰收一次无 sessionId 的 {}。改订输出后快照仅有 .25，水位不低于输入检查点；打断前 [] 清空，不能再收零或下次唤醒。|
|probe-late|首次命中后加入，快照为空、水位包含该命中，停止前无历史唤醒，第二次命中才收到一次。|

探针核对 replyTo、topics、快照范围、按主题递增的 seq/revision 和严格高于快照水位的增量。1.1 合成 Provider 在 speaking 上报 .25，另注入异会话、越界和 listening 后迟到的播放值。恢复实例使用 AtomState 七主题快照，同时恢复输入 .75、输出 .25 与当前回答；打断后须先收到输出零，再看到 listening 清屏；输入保持 .75，停止后归零。`PlaybackMeter` 单元断言还覆盖无新样本的排空检查不等待下一个常规窗口。回答关联沿用 MOSS 的 assistant:<responseId>，不推断其他供应商段命名。

## 2026-12-20 离线实测

Windows x64 10.0.26100，.NET SDK 11.0.100，目标 Debug/net10.0。按下方命令使用已有还原产物构建，0 警告、0 错误。两次直接调用 EXE 的退出码均为 0。另一次进程采样在父进程 PID 34220 下观察到 12 个不同子进程 PID（全套用例累计，不能从命令行区分角色）。

程序成功时无逐项日志。`Main` 等待 `AnswerRecovery` 完成，五个 `OpenProbe` 和后续状态检查均为必经步骤。通过的检查包括：probe-silent 未收到事件且仍可应答；probe-input 保留输入 .75；probe-output 从 .25 到打断归零；probe-switch 换订再清空，未收到第二次唤醒；probe-late 仅收到第二次唤醒。回答恢复依次通过 restored、final、cleared、empty、idle 检查。未修改断言。

## 复验命令（仅明确授权构建和执行后使用）

从仓库根目录运行 PowerShell，需支持 net10.0 的 SDK、.NET 10 运行时 及已离线还原的依赖；缺失时停止，不自动联网。必须运行 apphost，不能用 `dotnet <dll>` 或 `dotnet test` 替代。

```powershell
$dir = 'tests/Integration/PluginEvents'
dotnet build "$dir/PluginEventTests.csproj" -c Debug --no-restore
if ($LASTEXITCODE -ne 0) { throw '构建失败' }
& "$dir/bin/Debug/net10.0/PluginEventTests.exe"
if ($LASTEXITCODE -ne 0) { throw '离线联合验收失败' }
```

退出码 0 为通过，断言、断连或超时按失败排查。该入口不运行桌面脚本，不验证真实麦克风、唤醒引擎、声卡播放、云端服务、视觉效果或精确跨进程 20 Hz 时序。

[反馈事件决策](../../../docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](../../../docs/0.0.1/插件开发与订阅示例.md)

## Windows x64 NativeAOT 离线验收（2026-12-20）

仓库根目录执行 `./tests/Integration/PluginEvents/Native11.ps1`，依赖本机 .NET SDK、C++ 工具链、Python 3 和 Atom 的 obj/project.assets.json 所指缓存。脚本清空包源，在 outputs/rpc11-portable-时间戳 下独立发布三个 Release 产物，再以 Native11.py 启动两插件。只复测可执行 `python tests/Integration/PluginEvents/Native11.py outputs/rpc11-20261220-051901`。检查各项目日志和 probe.log。

- 历史通过目录（旧宿主，不可用于新设置验收） `outputs/rpc11-20261220-051901`：Netor.Seenextor.App/Seenextor.exe、Moss/moss.provider.exe、Atom/atom.animation.exe。
- MOSS 1.1 hello、provider.describe（核对身份、版本、能力和配置声明）、ping、shutdown 均通过，退出 0。不发配置或会话命令。
- 微元首次发布在 hello 后 EOF。AtomState.FeedbackTopics 的 Add<string> 引发 IL2026/IL3050；改用 JsonNode 重载后重新发布，1.1 协商 events.initialSnapshot，插件主动订阅七主题。返回 revision 7 空闲快照，发送 8–13 合成增量（无会话 wake.detected、四次状态、speaking 下 audio.output.level）。快照和增量之后分别 ping 成功，shutdown 退出 0。验证协议处理与存活，不断言内部电平或视觉表现。
- 旧版 MainWindow 当时从 LocalApplicationData 加载 LocalSettings，无法确认隔离及关闭唤醒和自动连接，故不启动正式 Host。独立宿主不访问用户设置、密钥、麦克风或计费上游；未覆盖正式宿主路由和真实语音链路。
