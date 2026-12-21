# Saynextor · 与未来对话的人

当前版本 **0.0.2**，开发阶段。文档索引：[docs/README.md](docs/README.md)。

- 架构策划与插件协议见 `docs/0.0.1/`。
- 主程序静态 UI 原型见 `docs/0.0.1/ui/界面原型.html`；界面交互规范见同目录 `页面交互与验收规范.md`。建议使用 TKCode.Arc，但原型尚未接入组件库。
- Jaunt 调研是公共技术记录，不代表产品采用：`docs/common/Jaunt技术调研.md`。

产品程序及所有插件目标为 Windows、Linux、macOS 原生 AOT；主程序与[微元 Atom](src/Animations/Atom/README.md) 已有桌面源码，三平台运行与 AOT 验收待执行。

## RPC 1.1 反馈事件

新增 wake.detected 和 audio.output.level；旧连接保持 1.0 主题范围。

[反馈事件决策](docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](docs/0.0.1/插件开发与订阅示例.md)
