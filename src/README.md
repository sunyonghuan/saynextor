# 源码布局

- `Host/`：App 组合 Core 和 PluginRuntime，前者管理会话，后者管理子进程与 RPC；两者都不引用插件实现或 TKCode.Arc。TKCode.Arc 用于主程序界面。
- `Protocol/v1/`：跨语言契约位置，不依赖宿主程序集。stdin/stdout 是待验证的首选传输，不传会话音频。
- `Providers/`、`Tools/`、`Animations/`：每个具体插件一个子目录，分类内的 Core 是可选共用代码。可安装多个；运行时一套动画、一个供应商、零到多个工具。MCP 对接属于 Tools。动画可试用 TKCode.Arc，不限定实现。
- C# 产品项目与命名空间使用 `Netor.Seenextor.*`；发布名独立于项目名。
