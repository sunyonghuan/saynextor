# AGENTS.md · Saynextor 协作约束

本文件给 AI 编程助手与人类开发者共用：先看这里，再按链接深入。文档冲突时以源码为准。

## 项目简介

Saynextor（预言未来的人）是桌面语音助理：开口就能指挥这台电脑。主程序 `Saynextor.exe` 用 C# + TKCode.Arc/Avalonia 12 构建，目标 Windows / Linux / macOS 原生 AOT。三类插件作为独立子进程运行，宿主通过 stdin/stdout JSON Lines（RPC v1.1）路由：动画（`animation`）、语音供应商（`provider`）、工具（`tools`）。目录：`src/Host`（宿主 + Core + PluginRuntime）、`src/Protocol`（v1 schema）、`src/Providers`（aliyun/moss/local）、`src/Animations`（atom/blink）、`src/Tools`（command/mcp/notes/orca）、`tests`、`scripts`、`docs`、`releases`。

## 常用约束

- 分层依赖严格单向，核心层不反向引用宿主或 UI；插件之间不直连，宿主是唯一路由与状态权威。
- 提交（git commit / TFS 签入）不执行构建、编译、测试，除非用户明确要求；不得把未执行的验证说成已执行。
- 不伪造执行结果、文件状态、工具状态；信息不足时先查当前状态再动手。
- 删除 / 覆盖 / 批量修改 / 重载插件等高风险操作，先说明影响再执行。
- 大文件：`models/` 下大模型（`encoder.int8.onnx` 约 148 MB）不入 GitHub 仓库（超过单文件 100 MB 限制），只走 Release 附件或 TFS；切勿 force push 或重写 TFS `origin` 历史。
- 临时脚本、截图、临时产物只放 `temp/` 或 `outputs/`，用完即删；`releases/`、`logs/`、`outputs/` 不进版本库。
- 配置密钥、令牌、会话数据绝不进日志、提示、广播、测试输出或发布包。
- 发布包不打入 STT/VAD 模型（仅 `start.cmd` 的 Debug 输出包含），模型以独立模型包分发。
- 跨平台：新增路径、原生库、编码与换行需兼顾 win-x64 / win-arm64 / linux-x64 / linux-arm64 / osx-x64 / osx-arm64；脚本保持可在 Windows PowerShell 5.1 运行，已有 BOM 的 `.ps1` 不要去掉 BOM。
- 列表与动效：序号必须连续；动画走共用 `Animation/FrameClock`，不各自起计时器。
- 文档与代码同步：改协议、清单或发布流程时同时更新对应契约文档与 README。

## 规范链接

| 主题 | 位置 |
|---|---|
| 界面规范 | [docs/common/界面设计规范.md](docs/common/界面设计规范.md) · [页面交互与验收规范](docs/0.0.1/ui/页面交互与验收规范.md) · [界面原型](docs/0.0.1/ui/界面原型.html) |
| 动效规范 | [界面设计规范 §4 动效](docs/common/界面设计规范.md) · [动画表现契约](docs/0.0.1/contracts/动画表现契约.md) · [动画产品策划与交互规范](docs/0.0.1/animation/产品策划与交互规范.md) · [桌面实现与验收](docs/0.0.1/animation/桌面实现与验收.md) |
| 插件规范 | [插件开发技能](docs/skills/saynextor-plugin-dev/SKILL.md) · [RPC 基础通信契约](docs/0.0.1/contracts/RPC基础通信契约.md) · [插件生命周期契约](docs/0.0.1/contracts/插件生命周期契约.md) · [插件开发与订阅示例](docs/0.0.1/插件开发与订阅示例.md) |
| 供应商开发规范 | [语音供应商契约](docs/0.0.1/contracts/语音供应商契约.md) · [本地语音供应商设计](docs/0.0.1/本地语音供应商设计.md) · [MOSS Live 语音供应商设计](docs/0.0.1/MOSS-Live语音供应商设计.md) · [Provider 模型目录契约](docs/0.0.1/contracts/Provider模型目录契约.md) · [Provider 余额查询契约](docs/0.0.1/contracts/Provider余额查询契约.md) · [provider 参考](docs/skills/saynextor-plugin-dev/references/provider.md) |
| 工具插件契约 | [工具插件契约](docs/0.0.1/contracts/工具插件契约.md) · [tools 参考](docs/skills/saynextor-plugin-dev/references/tools.md) · [MCP 参考](docs/skills/saynextor-plugin-dev/references/mcp.md) |
| 发布规范 | [releases/README.md](releases/README.md) |
| 架构与契约总览 | [系统架构](docs/0.0.1/系统架构.md) · [契约目录](docs/0.0.1/contracts/README.md) · [契约一致性评审](docs/0.0.1/契约一致性评审.md) · [文档索引](docs/README.md) |

## 常用命令

```powershell
.\scripts\start.cmd                          # 构建并启动本机 Debug 版
.\scripts\publish.cmd -PlanOnly              # 预览当前平台发布计划
.\scripts\publish.cmd                        # 发布当前平台（宿主 + 全部插件）
.\scripts\publish.cmd -p win-x64 -j local,mcp # 只发布指定平台与插件
```

发布、GitHub Release 与模型包约定见 [releases/README.md](releases/README.md)；每次发布必须在 Release 说明中写明模型包下载地址、大小与 SHA-256。