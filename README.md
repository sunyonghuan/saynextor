<p align="center">
  <img src="resources/Saynextor.png" width="96" alt="Saynextor" />
</p>

<h1 align="center">Saynextor · 预言未来的人</h1>

<p align="center">
  <b>开口，就能指挥这台电脑。</b><br/>
  一位住在桌面里的语音助理：听得懂你说话，看得见你的世界，动得了你的双手。
</p>

<p align="center">
  <img src="docs/assets/saynextor-halo.gif" width="860" alt="Saynextor 完整界面——概述页待机光环粒子流转，使用统计环形仪表实时扫描" />
</p>

<p align="center"><sub>▲ 真实录制 · 完整界面：概述页的待机光环粒子呼吸流转，使用统计的环形仪表昼夜扫描——每一页都是活的</sub></p>

---

## 她不只是聊天窗口

大多数 AI 助手停在"回答问题"。Saynextor 往前走了一步——**你说，她做**。

- 🎙️ **"帮我把这份会议纪要整理成周报，存到桌面。"** —— 她听写、整理、落盘，全程语音汇报。
- 🔧 **"查一下知识库里上个季度的销售数据。"** —— 她调用你挂载的 MCP 服务，把结果念给你听。
- 🖥️ **"打开浏览器，搜一下明天北京的天气。"** —— 命令执行、窗口操作，开口即达。
- 💬 **"今天有点累。"** —— 她先安慰你，再问要不要把手头的活儿接过去。

从唤醒到挂断，双手可以完全不碰键盘。

<p align="center">
  <img src="docs/assets/saynextor-overview.png" width="760" alt="概述页：左侧导航，右侧微元光环，底部今日语音统计" />
</p>

## 三种方式，随时叫她

| 模式 | 怎么开始 | 适合场景 |
|---|---|---|
| 🗣️ **唤醒词** | 喊一声「小玥」 | 双手忙碌、离屏幕两米远 |
| 🖱️ **一键通话** | 点「开启语音」 | 坐下就想聊，长任务托付 |
| 🌙 **托盘常驻** | 关窗即缩到托盘 | 随叫随到，不打扰工作 |

通话中说「再见」她就挂断；说「打断」她立刻停下来听你的。麦克风音量、思考、播报，光环全程给你看得见的反馈。

## 会动，才有生命感

<p align="center">
  <img src="docs/assets/saynextor-animation.png" width="760" alt="动画表现页：微元 Atom 与小眸 Blink 双动画引擎" />
</p>

两套独立渲染的动画角色，随语音状态实时切换神态：

- **微元 Atom** —— 数百粒子组成的科幻光环：待机缓流、聆听收束、思考旋转、播报律动。
- **小眸 Blink** —— 灵动双眸：眨眼、注视、微笑，像桌面上的小生命。

动画是独立插件进程，渲染不掉帧、崩溃不带走主程序。不喜欢动效？一键暂停，静默陪伴。

## 你的工具，就是她的手

<p align="center">
  <img src="docs/assets/saynextor-tools.png" width="760" alt="工具插件页：命令执行、MCP 工具、文本笔记、Orca 任务编排" />
</p>

工具页勾选启用，她立刻学会——不用重启，不用写代码：

| 插件 | 她获得的能力 |
|---|---|
| ⚡ 命令执行 | 在这台电脑上运行 Shell 命令 |
| 🔌 MCP 工具 | 接入任意 MCP 服务：知识库、数据库、内部系统 |
| 📝 文本笔记 | 写入、追加、读取、整理文本文件 |
| 🎼 Orca 编排 | 发起任务、管理工作树、git 提交推送、操作终端 |

<p align="center">
  <img src="docs/assets/saynextor-mcp.png" width="760" alt="MCP 设置页：本地知识库服务已启用" />
</p>

MCP 服务在界面里添加、试连、启停；工具目录热同步到当前通话。**危险操作先口头确认，工具失败如实相告**——这是写进她性格里的制度，不是可选项。

## 声音的引擎，由你选择

<p align="center">
  <img src="docs/assets/saynextor-voice.png" width="760" alt="语音设置页：本地语音供应商，模型下拉选择，密钥安全保存" />
</p>

| 供应商 | 特点 |
|---|---|
| 🏠 **本地语音 Local** | 识别在本机完成（流式中英混说、自带标点），微软晓晓在线朗读，DeepSeek / OpenAI 直连推理 |
| ☁️ 阿里云 | 全双工实时对话，随时插话 |
| 🌫️ MOSS | 影视级音色，情绪饱满 |

本地模式唤醒词、断句、识别全部离线运行；模型目录在线拉取、下拉即选；API 密钥加密保存、永不回显。欢迎词、语速、性格提示词，都是你说了算。

## 每一分钟，都有账可查

<p align="center">
  <img src="docs/assets/saynextor-usage.png" width="760" alt="使用统计页：计费分钟环形仪表，会话、工具调用分类统计" />
</p>

语音分钟、会话时段、工具调用次数，按今日 / 7 天 / 30 天 / 90 天统计；供应商余额一页看清。**用了多少、花在哪里，仪表环上一目了然。**

---

## 丢给 AI，她自己长大

发布包里自带一套 **AI 开发技能**（`skills/saynextor-plugin-dev`）。把它交给任何支持技能的 AI 编程助手，说一句：

> "给 Saynextor 写一个显示股价的桌面动画。"
> "接入我们公司的语音网关，做成语音供应商。"
> "把内部工单系统包装成工具，让她能语音查工单。"

AI 拿到的是完整的开发手册，不是一份模糊的 API 列表：

| 技能内容 | AI 得到什么 |
|---|---|
| 📜 RPC v1.1 协议全文 | 握手、分帧、心跳、错误码，逐条对齐源码 |
| 🎭 三条管线参考 | 动画 / 语音 / 工具各自的命令表与硬规则 |
| 🏗️ 脚手架脚本 | `new_plugin.py` 一键生成可握手的最小插件 |
| ✅ 模拟宿主探针 | `probe_plugin.py` 不联网、不开设备完成协议验收 |
| 🔌 MCP 运维指南 | AI 直接添加、试连、热重载 MCP 服务 |

**写完放进目录，发布脚本自动发现，重启即上线。** 动画、语音、工具三条扩展管线全部开放——她的能力边界，由你和你的 AI 一起决定。

## 给工程师的底座

营销话术之外，这是一套认真设计的插件化系统：

- **Native AOT 原生编译**：主程序与全部插件目标 Windows / Linux / macOS，无运行时依赖，冷启动快。
- **进程级插件隔离**：供应商、动画、工具各自独立进程，JSON-RPC 1.1 通信，单个插件崩溃不影响通话。
- **Worker 直连推理**：本地语音直连模型 Worker（IPC V3），不经中间运行时，实测本地调度开销约 1ms。
- **契约先行**：接口、事件、错误码全部文档化，见 [docs/0.0.1/contracts](docs/0.0.1/contracts)。
- **测试与探针**：协议回归、端到端语音链路、工具回环、打断隔离均有自动化探针。

文档索引：[docs/README.md](docs/README.md) · 界面规范：[页面交互与验收规范](docs/0.0.1/ui/页面交互与验收规范.md) · 插件开发：[saynextor-plugin-dev](docs/skills/saynextor-plugin-dev/SKILL.md)

## 快速开始（开发者）

```powershell
.\scripts\start.cmd                                # 构建并启动本机 Debug 版
.\scripts\publish.cmd -PlanOnly                    # 预览本机平台的发布计划
.\scripts\publish.cmd                              # 当前平台：宿主和全部插件
.\scripts\publish.cmd -p all                       # 显式发布全部平台，需先备齐对应 Worker
.\scripts\publish.cmd -p win-x64 -j local,mcp      # 只发布 Local 和 MCP
```

省略 `-p` 时只检查当前平台的依赖，不受其他平台 Worker 版本影响。`-j all`（默认）自动发现 `src/Providers`、`src/Animations`、`src/Tools` 中带 `plugin.json` 的项目，宿主依赖库随宿主编译。也可使用 `provider`、`animation`、`tools` 分组。正式发布输出到 `releases/<版本>/<RID>/` 并记录版本；`-PlanOnly` 仅展示选择，不校验外部文件。`scripts/Publish-WinX64.ps1 -Current` 等价于 win-x64 全量发布，不带 `-Current` 仍走原固定清单的便携评审链。 每次发布自动携带 `skills/` 技能树并生成含逐文件 SHA256 的 `skills/manifest.json`——拿到发布包的人，也就拿到了让 AI 扩展她的全套手册。

[Local 发布依赖](src/Providers/Local/README.md)：支持的 RID 需准备与脚本锁定版本一致的模型 Worker，不打包完整 Runtime。STT、VAD 模型不打入发布包，由独立模型包分发（`models-pack.json` 校验清单）。

---

<p align="center">
  <b>Saynextor —— 预言未来的人，先让未来听见你。</b><br/>
  <sub>截图与 GIF 均为真实运行录制 · 当前版本 0.0.15，开发阶段 · 跨平台运行与 AOT 验收持续进行中</sub>
</p>
