# 灵悠

把灵悠（LeanYou）桌面宠物完整打包进插件，并将 CLI 接入 DeepSeek Harness，作为一个模型可调用的 `leanyou` 工具。仅支持 Windows。

## 亮点

- **任意 Agent 都能接**：`runtime/LeanYou.exe` 是独立 CLI，任何能执行命令的 Agent、脚本或自动化都可以直接调用；DSH 插件只是把它的命令桥接成 `leanyou` 工具。
- **命令即能力**：模型通过一个 `leanyou` 工具即可完成 `play`、`queue`、`status`、`model`、`move` 等操作，不需要为每个 Agent 重写桌宠接口。
- **原生桌宠，不是网页套壳**：单文件 NativeAOT 可执行程序，不依赖浏览器、Electron 或 WebView；动作帧为离线透明 WebP，运行时不联网。
- **内存占用低**：默认软件渲染，本机实测启动后私有内存约 60–70 MB。
- **动画靠配置扩展**：两套内置模型共 97 个动作条目；动作、帧目录、循环区间、播放方式都在 `animations.json` 中，放帧并修改配置后 `reload` 热重载，不需要改插件代码。
- **一张图做新宠物**：随包附带 5 个 `pet-animation` 技能和脚本，覆盖动作视频生成、抠像切帧、模型骨架、`animations.json`、验收与热加载。准备一张符合规范的绿幕待机参考图，即可让 Agent 按技能流程制作新宠物模型。

## 安装

在 DSH 插件市场搜索「灵悠」，或直接安装预构建包：

```sh
dsh plugin add -w "https://github.com/sunyonghuan/saynextor/releases/download/dsh-lingyou-v1.0.2/dsh-lingyou-1.0.2.tgz"
```

## 随插件打包的内容

`runtime/` 目录内含完整程序与资源，不依赖原来的 `D:\Saynextor\LeanYou` 目录：

```text
runtime/
├── LeanYou.exe
├── model/              # LiteWean 与 LiteXia 的全部动作帧和配置
├── model.config.json
├── behavior.json
├── pet.size
├── pet.topmost
├── docs/skills/       # 5 个 pet-animation 制作技能、参考文档与脚本
└── README.md / CONFIG.md / MODELS.md
```

运行日志、`pet.behavior.json` 等运行期文件不会打包，首次运行后由桌宠在 `runtime/` 内按相对位置自动生成。

## 制作自己的模型宠物

`runtime/docs/skills/` 随包附带 5 个技能：

| 技能 | 用途 |
|---|---|
| `pet-animation` | 总入口：完整流水线与路由 |
| `pet-animation-video` | 参考图 → 绿幕动作视频，包含提示词与首尾闭环检查 |
| `pet-animation-frames` | 归一化、抠像、闭环和透明 WebP 帧 |
| `pet-animation-config` | 新建模型骨架、写 `animations.json` |
| `pet-animation-pipeline` | 端到端验收、CLI 校验与发布 |

在 DSH 中让 Agent 加载 `pet-animation`，它会按“绿幕待机参考图 → 动作视频 → 透明帧 → 模型配置 → 验收”的流程执行。技能文档中的 `docs/skills/...`、`model/...` 等相对路径以 `runtime/` 为工作目录。

前提：

- Python 3.10+，已安装 Pillow、NumPy。
- `ffmpeg` 在 `PATH` 中，或通过 `FFMPEG` 环境变量指定。
- 动作视频生成默认调用 Ark 首尾帧接口，需要 `ARK_API_KEY` + `ARK_BASE_URL`，或 `~/.madorin/config.json` 中已有的 Ark provider。
- 参考图需符合技能要求的绿幕待机标准（全身、固定机位、画面比例正确）。
- RVM 实验档的 ONNX 模型未随包附带；正式素材按技能说明使用默认 chromakey/chroma_matte。

## 行为

插件加载时：

1. 检查 `LeanYou.exe` 进程是否已运行。
2. 未运行时启动桌宠；桌宠按自身配置播放启动问候。
3. 已运行时通过 CLI 执行 `play greet once` 播放欢迎动画。
4. 将完整命令表作为系统提示词段落注入上下文，并注册 `leanyou` 工具。

工具接收 `command` 与 `args`，直接以 argv 方式调用 CLI，不经过 shell。可执行：

- 查询：`status`、`list`、`anims`、`models`、`help`
- 表演：`play`、`queue`、`idle`、`stop`、`pin`
- 配置：`model`、`speed`、`reload`、`size`、`move`、`topmost`、`behavior`
- 退出：`exit`

## 配置

`cordis.patch.yml` 中的插件配置：

```yaml
config:
  cliPath: './runtime/LeanYou.exe'
  welcomeArgs: [play, greet, once]
  readyTimeoutMs: 20000
  commandTimeoutMs: 30000
  maxOutputChars: 16000
```

- `cliPath`：LeanYou 可执行文件路径。相对路径以插件目录为基准解析，默认指向内置的 `runtime/LeanYou.exe`；只有显式填写绝对路径时才使用外部程序。
- `welcomeArgs`：桌宠已在运行时执行的欢迎命令参数；设为空数组可禁用。
- `readyTimeoutMs`：启动后等待 CLI 命名管道就绪的最长时间。
- `commandTimeoutMs`：单条 CLI 命令超时。
- `maxOutputChars`：返回给模型的输出上限。

## 注意

- 插件启动时只会自动启动一次桌宠；工具调用不会因为桌宠被关闭而自动重启。
- 进程检测优先使用 `tasklist`；不可用时回退为调用 `status` 判断。
- `exit` 会关闭桌宠，`model`、`size`、`move`、`topmost`、`behavior`、`pin` 会改变用户可见状态，模型仅在用户明确要求时使用。
