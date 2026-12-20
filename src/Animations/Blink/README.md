# 小眸 Blink · 0.0.1

[原型 V5](../../../docs/0.0.1/animation/小眸Blink-动画原型-V5.html) · [动画契约](../../../docs/0.0.1/contracts/动画表现契约.md)

独立 Avalonia 桌面动画。项目以源码链接复用 Atom 的入口、窗口和事件模型，不需要安装 Atom。每个项目通过自己的 AnimationProfile 绑定身份和绘制层，不同时加载两种绘制层。EyeLayer 使用 DIP 坐标，不读取桌面像素、麦克风或全局指针。

发布：从仓库根执行 `powershell -File scripts/Publish-WinX64.ps1`。宿主目录下 `plugins/blink/plugin.json` 与 `plugins/blink/win-x64/blink.animation.exe` 及原生库一起部署。由宿主通过 stdio 启动，不能双击独立演示。

## 桌面验收清单（待执行）

- 在动画页切换「微元 Atom」与「小眸 Blink」，检查会话保持、旧窗口退出，重启恢复选择。
- 在明暗背景检查双眼、眨眼和悬停微笑。拖动到两侧、用方向键移动，确认不越界。
- `wake.detected` 在 idle 最长 2 秒；starting 从 idle 进入时最多展示 950 ms 唤醒，后续状态立即接管。检查抬眉、睁眼、偏头与连接时交替伸缩。
- 聆听两侧弧线使用输入电平，思考显示三点。说话只显示眼睛，按播放电平点头，字幕向宽侧展开，至多两行。RPC 1.0 无输出电平时不伪造点头。打断或挂断清字幕。