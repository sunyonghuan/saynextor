# 界面管线（role=animation）

对齐源码：`src/Animations/Atom/{Program,AtomState,AtomWindow,ParticleLayer}.cs`、`Blink/EyeLayer.cs`、`src/Animations/Core/WindowPosition.cs`、宿主 `PluginEventBridge.cs`/`AnimationLifetime.cs`。先读 `rpc.md`。

## 1. 职责边界

- 只做展示与交互意图上报：订阅事件渲染状态/字幕/电平；不访问麦克风、不接收凭据、不管理设置。
- 动画退出不触发 session.stop；切换动画保留宿主会话，新实例握手后靠快照恢复。
- 宿主同时只运行 1 个 animation。启动失败回退原动画；反复退出按 1/2/4 秒预算重启，耗尽提示手动恢复。

## 2. 握手与订阅

hello 声明 `capabilities:["events.initialSnapshot"]`（推荐）。协商 minor=1 后可订阅全部 7 主题；minor=0 只有前 5 个。

| 主题 | payload | 语义与渲染规则 |
|---|---|---|
| session.state | `{state,responseId?}` | 状态机见 §3；thinking/speaking 必带 responseId；可靠 |
| provider.connection | `{state}` | disconnected/connecting/connected/reconnecting/failed；无 sessionId |
| audio.level | `{level}` | 麦克风输入 0..1，≤20 Hz 合并；仅会话中有效 |
| caption.changed | `{segmentId,text,final}` | text 为该段**全文**；按 segmentId 替换；final 后同段不再改 |
| tools.count | `{count}` | 含内置 host.hangup 的总数；无 sessionId |
| wake.detected (1.1) | `{}` | 瞬时唤醒标记；不入快照不重放；收到会话状态或 2 秒超时清除 |
| audio.output.level (1.1) | `{level}` | 播放电平 0..1；仅 speaking 有效；离开 speaking 清零；快照缺省 0 |

订阅示例（Atom 实际集合）：

```jsonl
{"kind":"command","id":"p:2","name":"events.subscribe","timeoutMs":5000,"payload":{"topics":["session.state","provider.connection","audio.level","caption.changed","tools.count","wake.detected","audio.output.level"]}}
```

响应 `{topics,revision,sessionId,snapshot}`；缺省视图：idle、音量 0、字幕空、工具数未知。去重水位规则见 rpc.md §6（AtomState.Restore/Accept 是参考实现：floor=快照 revision，按主题记 (seq,revision) 双水位）。

## 3. 会话状态机（宿主权威）

```
idle → starting → listening ↔ thinking → speaking → listening
                     listening → speaking（允许直跳）
任意活动态 → stopping → idle（确认释放）
           → stopping → recovering → idle（回收后确认释放）
```

- idle 事件**不带** sessionId（快照 sessionId 为 null）；其余会话态必带。
- thinking/speaking 的 responseId 变化即新回答：清空旧字幕段。回答字幕段 id 为 `assistant:<responseId>`。
- stopping/recovering/idle 时宿主清除字幕与音量；重连只恢复当前段，不承诺历史。
- 渲染层只消费不可变视图（参考 `View` record），管道读线程拥有状态，UI 线程只读快照。

## 4. interaction.*（契约已定义，宿主未实现）

`src/Protocol/v1/方法/interaction.*.schema.json` 定义了 `interaction.start {mode?}`（仅 idle，30 秒，回 `{sessionId}`）、`interaction.text {text}`（listening，5 秒）、`interaction.interrupt {responseId}`（thinking/speaking）、`interaction.hangup {}`，后三者带 sessionId、成功回 `{accepted:true}`。

**当前宿主源码没有任何 interaction 处理**（AnimationLifetime 打开 peer 时 handler=null），发送会收到 `unsupported_method`。会话由宿主 UI/托盘/唤醒驱动。实现交互 UI 时：按钮可先做本地态，但不得把 interaction 调用写成已可用；宿主接入后再启用。

## 5. 窗口与工程约定（Avalonia 12.2.0）

- 无边框透明置顶小窗：`WindowDecorations.None`、`TransparencyLevelHint=[Transparent]`、`Background=Transparent`、`Topmost=true`、`CanResize=ShowInTaskbar=ShowActivated=false`。
- 位置持久化复用 `Core/WindowPosition.cs`（源码链接）：宿主旁运行时写 `data/<id>/config.json` 的 `position:{x,y}`（屏幕像素锚点），独立运行写 exe 旁 `config.json`；临时文件+Move 原子写，只读安装不中断会话。
- 拖动/键盘移动后防抖保存；启动时校验保存点仍在某屏幕内，否则落主屏工作区下方 80% 处。
- 管道读线程与 UI 解耦：`Program.cs` 起 `Task.Run(pipe.Run)`，退出经 `Dispatcher.UIThread.Post(desktop.Shutdown)`。
- 新动画可整体链接 Atom 的 Program/AtomState/AtomWindow 源码只换绘制层与 Profile（Blink 模式，见其 csproj），或独立实现。
- 宿主设置页预览会 `Compile Include` 动画的绘制层源码（ParticleLayer/EyeLayer）：绘制层保持无管道依赖、可独立实例化。

## 6. 验收

- `python scripts/probe_plugin.py <exe> --manifest plugin.json`：握手→订阅应答+快照→推送状态/字幕/电平事件序列→shutdown。
- 真实链路：`tests/Integration/PluginEvents`（含重连快照、慢消费者隔离）；桌面目测参考 `docs/0.0.1/animation/桌面实现与验收.md`。