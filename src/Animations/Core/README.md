# Core

可选的动画公共代码。各动画实现放在同级独立目录，不依赖 Host。

## 位置记忆

Atom 和 Blink 链接 `WindowPosition.cs`。位置按动画中心点的屏幕像素保存，允许副屏负坐标。拖动结束、方向键停下 300 ms 或关闭时写回。独立部署用动画程序目录的 `config.json`；与 Saynextor 同目录时用 `data/atom/config.json` 或 `data/blink/config.json`，不依赖当前工作目录。

配置示例：`{"position":{"x":960,"y":800}}`。原显示器不可用或配置无法读取时回到主屏默认位置。删除对应配置的 `position` 后重新启动可重置。