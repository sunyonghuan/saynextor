# command · 命令执行工具插件

`tools` 角色插件。只做一件事：接收 `tool.invoke`，在宿主进程里执行一条 Shell 命令并返回结果。**不实现任何权限约束**：没有审批、没有工作目录白名单、没有可执行文件白名单、没有环境变量过滤，继承插件进程的完整环境变量。

宿主对模型暴露为 `command.run`。

## 工具

| 参数 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `script` | string（必填） | — | 命令文本，1 到 8192 字符。多行按顺序在同一 Shell 进程内执行 |
| `workingDirectory` | string | 插件进程当前目录 | 初始工作目录；不存在时 `invalid_argument` |
| `timeoutMs` | integer | 20000 | 1000 到 30000。宿主给 `tool.invoke` 的预算上限也是 30000，更大的值没有意义 |
| `stdin` | string | 空 | 写入子进程标准输入的文本，最多 1,000,000 字符 |

返回 `value`：

```json
{"exitCode":0,"stdout":"...","stderr":"...","stdoutEncoding":"utf-8","stderrEncoding":"gbk","stdoutTruncated":false,"stderrTruncated":false,"timedOut":false,"shell":"pwsh"}
```

- **输出编码自动识别、统一 UTF-8 返回**：每条流先按严格 UTF-8 校验，通过即 UTF-8；否则在 Windows 上按系统 ANSI 代码页（`CP_ACP`，中文 Windows 为 GBK）经 `MultiByteToWideChar` 解码，其他平台回退 Latin1。`stdoutEncoding`/`stderrEncoding` 标明实际使用的编码。pwsh 7 启动原生命令时通常已把它们转成 UTF-8，GBK 路径主要覆盖显式设置 936 代码页的程序和 `cmd` 内嵌场景。
- 开头的 U+FEFF（BOM）会被剥离，调用方拿到的文本可直接使用。
- 非零 `exitCode` 不是调用失败，仍是 `result`；只有参数错误、Shell 缺失、进程无法启动才是 `error`。
- `stdout`/`stderr` 各最多保留 200 KiB（UTF-8 字节），超出部分丢弃并标记 `*Truncated:true`，保证回复帧远低于 1 MiB 协议上限。
- 命令超时：结束整棵进程树，`exitCode` 为 -1、`timedOut` 为 true，仍是 `result`。
- 宿主 deadline 先到期或收到 `rpc.cancel`：进程树同样被结束，回复 `timeout` / `cancelled` 错误。

## Shell 选择

Windows 依次找 `pwsh` → `powershell` → `cmd`；其他平台 `bash` → `zsh` → `sh`。启动前统一把控制台与管道编码切到 UTF-8。都找不到时回 `internal_error`（`details.field = "shell"`）。

## 协议

- 握手后主动上报 `tools.catalog`，revision 固定 1（目录静态）。
- `inputSchema` 只用宿主白名单关键字（`type/properties/required/additionalProperties/description`）；数值范围在执行时自行校验。
- stdout 只走协议帧；子进程 stdout/stderr 全部重定向到管道，不会泄漏到插件 stdout。
- 在途 `tool.invoke` ≥ 32 回 `busy`。`plugin.shutdown` 先回 `{}` 再退出；stdin EOF 静默退出（退出码 0）。

## 本地验证

```powershell
# 协议级回归（模拟宿主）
python docs/skills/saynextor-plugin-dev/scripts/probe_plugin.py bin/Debug/net10.0/command.tools.exe --manifest plugin.json

# 功能回归（模拟宿主：成功/非零退出/多行/工作目录/stdin/超时/取消/进程树清理/截断/参数校验）
python tests/Integration/ToolsLink/command-protocol-check.py src/Tools/Command/bin/Debug/net10.0/command.tools.exe

# 真实 PluginPeer 链路
dotnet run --project tests/Integration/ToolsLink -c Release -- <command.tools.exe 路径>
```

## 边界

- 进程环境变量原样继承，不提供 `environment` 参数（避免把密钥写进命令行/日志的讨论范围；需要时由调用方在脚本内设置）。
- 编码检测是启发式的：一段同时混有 UTF-8 与 GBK 的输出会整体按 GBK 解码（UTF-8 中文在 GBK 下会变成乱码）。实际很少见；遇到时建议在脚本里统一代码页。
- 非 Windows 平台非 UTF-8 输出回退 Latin1，不做 iconv 探测。