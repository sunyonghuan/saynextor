# Saynextor · 预言未来的人

当前版本 **0.0.2**，开发阶段。文档索引：[docs/README.md](docs/README.md)。

- 架构策划与插件协议见 `docs/0.0.1/`。
- 主程序静态 UI 原型见 `docs/0.0.1/ui/界面原型.html`；界面交互规范见同目录 `页面交互与验收规范.md`。建议使用 TKCode.Arc，但原型尚未接入组件库。
- Jaunt 调研是公共技术记录，不代表产品采用：`docs/common/Jaunt技术调研.md`。

产品程序及所有插件目标为 Windows、Linux、macOS 原生 AOT；主程序与[微元 Atom](src/Animations/Atom/README.md) 已有桌面源码，三平台运行与 AOT 验收待执行。

## RPC 1.1 反馈事件

新增 wake.detected 和 audio.output.level；旧连接保持 1.0 主题范围。

[反馈事件决策](docs/0.0.1/contracts/反馈事件决策.md) · [插件开发与订阅示例](docs/0.0.1/插件开发与订阅示例.md)

## 发布当前项目

在仓库根目录执行（Windows PowerShell）：

```powershell
.\scripts\publish.cmd -PlanOnly                    # 预览本机平台的发布计划
.\scripts\publish.cmd                              # 当前平台：宿主和全部插件
.\scripts\publish.cmd -p all                       # 显式发布全部平台，需先备齐对应 Worker
.\scripts\publish.cmd -p win-x64 -j local,mcp       # 只发布 Local 和 MCP
```

省略 `-p` 时只检查当前平台的依赖，不受其他平台 Worker 版本影响。`-j all`（默认）自动发现 `src/Providers`、`src/Animations`、`src/Tools` 中带 `plugin.json` 的项目，宿主依赖库随宿主编译。也可使用 `provider`、`animation`、`tools` 分组。正式发布输出到 `releases/<版本>/<RID>/` 并记录版本；`-PlanOnly` 仅展示选择，不校验外部文件。`scripts/Publish-WinX64.ps1 -Current` 等价于 win-x64 全量发布，不带 `-Current` 仍走原固定清单的便携评审链。

[Local 发布依赖](src/Providers/Local/README.md)：支持的 RID 需准备与脚本锁定版本一致的模型 Worker，不打包完整 Runtime。发布 Local 时会校验并复制仓库中的 STT、VAD 模型和清单。
