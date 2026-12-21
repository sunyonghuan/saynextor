# 微元 Atom

独立 net10.0 Avalonia 12.2 桌面插件。入口 `Program.cs`，状态 `AtomState.cs`，窗口 `AtomWindow.cs`，绘制 `ParticleLayer.cs`。继承 `src/Directory.Build.props` 的 PublishAot，复用 PluginRuntime 的 JSON 行读取源码。无需 WebView。

部署布局为宿主程序目录或用户 Saynextor 目录下 `plugins/atom/plugin.json` 和 `plugins/atom/<RID>/atom.animation[.exe]` 及其运行依赖。清单放在 RID 目录外，Unix 入口需要执行位。只安装一份，重开宿主后在动画页选择「微元 Atom」。依赖宿主重定向 stdio，双击不提供演示模式。

[视觉基准与策划](../../../docs/0.0.1/animation/README.md) · [接入与验收](../../../docs/0.0.1/animation/桌面实现与验收.md)

## RPC 1.1 反馈事件

AtomState 在 1.1 增订两主题，WakePending 和 OutputLevel 不进入绘制。

[反馈事件决策](../../../docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](../../../docs/0.0.1/插件开发与订阅示例.md)
