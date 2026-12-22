---
name: saynextor-plugin-dev
description: Saynextor 三条插件管线（animation 界面 / provider 语音 / tools 工具）的快速开发技能。覆盖 RPC v1.1 标准流协议、插件清单与生命周期、事件订阅、脚手架生成与模拟宿主验收。开发或修改 src/Animations、src/Providers、src/Tools 下任何插件，或编写新插件时使用。
version: 1.3.4
license: MIT
user-invocable: true
---

# Saynextor 插件开发（三管线）

宿主 `Saynextor.exe` 通过 stdin/stdout JSON Lines 驱动三类独立子进程插件。插件间不直连，宿主是唯一路由与状态权威。本技能协议内容逐条对齐仓库源码（`src/Host/Netor.Saynextor.PluginRuntime`、`src/Host/Netor.Saynextor.Core`）与 `src/Protocol/v1` Schema；冲突时以源码为准并回报修订本技能。

## 管线速览

| 管线 | role | 进程名 | 职责 | 参考实现 |
|---|---|---|---|---|
| 界面 | `animation` | `<id>.animation[.exe]` | 浮动动画/字幕/交互展示；只订阅事件，不碰音频设备与凭据 | `src/Animations/Atom`、`Blink` |
| 语音 | `provider` | `<id>.provider[.exe]` | 会话音频采集播放、上游协议、配置声明、工具请求发起 | `src/Providers/Moss` |
| 工具 | `tools` | `<id>.tools[.exe]` | 上报工具目录、执行 `tool.invoke` 返回结果 | `src/Tools/Notes`（最小）、`Mcp` |

## 引用（按需加载，勿凭记忆写协议）

| 文件 | 内容 | 何时读 |
|---|---|---|
| `references/rpc.md` | 信封/分帧/id/握手/心跳/流控/错误码/清单与发现/构建约定 | 写任何插件前必读 |
| `references/animation.md` | 可订阅主题、快照与去重、状态机、窗口约定、interaction 现状 | 开发界面管线 |
| `references/provider.md` | describe/configure/voices/session 命令表、上行事件、doctor/preview CLI | 开发语音管线 |
| `references/tools.md` | catalog/invoke、Schema 子集、限定名、去重与取消 | 开发工具管线 |
| `references/mcp.md` | mcp 插件 CLI、配置字段、热重载、工具命名、AI 快速添加流程 | 添加/运维 MCP server |

## 开发流程

1. **脚手架**：`python scripts/new_plugin.py <id> <role> --out <目录>` 生成 `plugin.json` + csproj + 可握手的最小 `Program.cs`。id 规则 `^[a-z][a-z0-9-]*$`，`host` 保留。放入 `src/Animations|Providers|Tools/<Name>/` 后发布脚本自动发现（按目录内 `plugin.json` 识别）。
2. **实现**：先读 `references/rpc.md`，再读对应管线引用。骨架已实现 hello/ping/shutdown/分帧/单写循环；只在标注 TODO 处填业务。
3. **验收**：`python scripts/probe_plugin.py <exe路径> --manifest <plugin.json路径>` 模拟宿主完成握手→角色专属检查→shutdown，逐帧校验协议。退出码 0 为通过。不联网、不开设备、不计费。
4. **构建**（需用户明确要求才执行）：`dotnet build -c Debug`；发布走仓库根 `scripts/publish.cmd -p win-x64 -j <id>`。
5. **技能自检**：改动本技能后运行 `python scripts/validate_skill.py`。

## 硬规则（违反即断连或拒启）

- stdout 只走协议帧；日志一律 stderr。每行一个 UTF-8 无 BOM JSON，LF 结尾，≤1 MiB，写后立即 flush。
- 首帧必须是 `plugin.hello`，5 秒内完成；`id/role/version` 必须与 `plugin.json` 逐字一致（version 取程序集三段版本）。
- 入站 `h:n` 序号必须严格递增；出站 `p:n` 按写出顺序分配。kind 与 timeoutMs/seq/replyTo 的搭配是强校验。
- `plugin.ping` 3 秒内回 `{}`；`plugin.shutdown` 先回 `{}` 再退出（≤3 秒）；stdin EOF 立即释放资源退出。
- 未知方法回 `unsupported_method`，不沉默、不断连。错误 payload 固定 `{code,message,retryable,details?}`。
- 密钥只经宿主定向注入；不写日志、不进命令行参数、不广播。

## 版本与发布

- 本技能版本在 front matter `version`（semver，独立于产品版本）。修改协议表述必须同步递增。
- 仓库 `scripts/publish.ps1` 发布时把 `docs/skills/` 下技能整树复制到 `releases/<产品版本>/<RID>/skills/<技能名>/`，并生成 `skills/manifest.json`（productVersion、skillVersion、逐文件 SHA256）。整包与单插件发布均携带。
- `Pack-WinX64.ps1` 便携评审链的文件清单与哈希已冻结（29 文件），不含技能；勿向该链添加文件。

## 现状边界（如实告知，勿写成已实现）

- `interaction.start/text/interrupt/hangup` 契约已定义（`src/Protocol/v1/方法/`），**宿主当前未实现**，发送将收到 `unsupported_method`。会话由宿主 UI/托盘/唤醒驱动，动画当前只做展示。
- `provider.voices.preview` RPC 已废弃（回 `unsupported_method`），试听走 `preview-once` 独立 CLI。
- mcp 插件 CLI 有 `help`/`show`/`test`/`list`/`add`/`remove`（多 id）/`reload`；`reload` 在 worker 未运行时退出码 3，热重载靠文件监听自动完成。配置根优先取 `SAYNEXTOR_DATA_ROOT`，宿主会设置该变量。详见 `references/mcp.md`。
- 跨平台（win/linux/osx × x64/arm64）是契约目标，三平台实测未全部完成。