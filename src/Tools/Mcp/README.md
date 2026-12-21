# MCP Tools

`Netor.Saynextor.Tools.Mcp` 是独立的 `tools` 插件项目。当前仅有项目骨架，启动后直接退出，不执行握手、工具发现或调用。

`plugin.json` 声明插件 `mcp`，版本 `0.0.1`，协议主版本 `1`。入口路径相对于清单目录：Windows 为 `<rid>/mcp.tools.exe`，Linux 和 macOS 为 `<rid>/mcp.tools`。

## 发布

从仓库根目录运行 `scripts/Publish-WinX64.ps1`，以 Release NativeAOT 发布至本次输出的 `Mcp/` 目录。脚本会调用 `scripts/Pack-WinX64.ps1`，整包的 `inventory.csv` 中本插件只应有两项：

- `plugins/mcp/plugin.json`
- `plugins/mcp/win-x64/mcp.tools.exe`

`plugin.json` 使用 UTF-8 无 BOM、LF 换行。修改清单后须复核版本、入口及 Pack 中锁定的 SHA-256。不得打包 `settings/` 或 `data/mcp/`。

后续 MCP 连接、工具发现与名称映射均由插件进程负责，凭据不经过宿主。运行时配置位于配置根下的 `data/mcp/`（优先 `SAYNEXTOR_DATA_ROOT`，其次标准布局检测到的宿主目录，最后才是 `AppContext.BaseDirectory`），不随插件分发。宿主启动时设置 `SAYNEXTOR_DATA_ROOT`，因此配置保存在宿主目录的 `data/mcp/`，插件包更新不会清除配置。

参见[工具插件契约](../../../docs/0.0.1/contracts/工具插件契约.md)和[MCP Provider 设计与执行方案](../../../docs/0.0.1/MCP%20Provider设计与执行方案.md)。
