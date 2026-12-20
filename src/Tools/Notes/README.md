# notes · 文本工具插件

`tools` 角色参考实现。提供文本的写入、追加、读取、删除与列出，全部落在插件自己的 `data/` 目录，不联网、不读用户其他文件。

## 工具

宿主按插件 ID 限定名称，对模型暴露为 `notes.write`、`notes.append`、`notes.read`、`notes.delete`、`notes.list`。

| 工具 | 参数 | 返回 |
|---|---|---|
| `write` | `name`、`text` | `{name, bytes, appended:false}`，覆盖写 |
| `append` | `name`、`text` | `{name, bytes, appended:true}`，不存在则新建 |
| `read` | `name`、`limit?`(1..100000，默认 20000) | `{name, text, truncated}` |
| `delete` | `name` | `{name, deleted}`，文件不存在时 `deleted:false` |
| `list` | `prefix?` | `{files:[{name,bytes,modifiedAt}], count}` |

`name` 是相对路径（如 `diary/2026-12-20.md`），允许子目录。拒绝绝对路径、`..`、反斜杠、冒志和控制字符；任何逃出 `data/` 的路径都返回 `invalid_argument`。

## 行为

- 握手后主动上报 `tools.catalog`，revision 固定为 1（本版目录是静态的）。
- 只接受宿主发起的 `tool.invoke`；对宿主发来的 `tools.catalog` 回 `unsupported_method`。
- 读写都是原子操作：先写临时文件再 `Move`，崩溃不会留下半篇文本。
- 删除后自动清理空目录。
- `plugin.shutdown` 立即回复 `{}` 然后退出；stdin EOF 同样静默退出（退出码 0）。
- stdout 只走协议帧，诊断一律不写 stdout。

## 本地验证

```powershell
# 协议级回归（Python 模拟宿主）
python -X utf8 temp/notes-check.py

# 真实 PluginPeer 链路（宿主自己的 IPC 代码驱动插件）
dotnet run --project Tests/Integration/ToolsLink/ToolsLinkTests.csproj -c Release -- <notes.tools.exe 路径>
```

## 待办

- 目录静态；若将来支持运行时增删工具，revision 需按实例递增并重新同步。
- 文本大小没有上限保护，超大 `text` 会受宿主 1 MiB 帧限制约束。
- 没有 `rename`/`move`；需要时再加。
