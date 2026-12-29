# 灵悠 Netor.LeanYou（桌宠）发布版说明

灵悠（Netor.LeanYou）是一个放在 Windows 桌面上的透明置顶小桌宠：内置「小薇 LiteWean」与「小霞 LiteXia」两个角色模型，
可拖动、滚动缩放、托盘右键切换动作与模型；空闲时会自己表演（看时间打招呼、长时间没人理就自己找事做、深夜犯困）。
程序是单文件 NativeAOT 可执行文件（`leanyou.exe`，约 10.6MB），资源全部是离线透明 WebP 帧序列，**不联网、不需要安装运行时**。

相关文档：

| 文档 | 内容 |
|---|---|
| 本文 | 安装、运行、操作、命令行、文件目录、常见问题 |
| [MODELS.md](MODELS.md) | 两个角色模型（小薇 / 小霞）的说明：身份、画布、素材来源、动作清单与分组 |
| [CONFIG.md](CONFIG.md) | 全部配置文件的详细说明：`model.config.json`、`pet.model.json`、`animations.json`、`behavior.json`、状态文件、环境变量 |

---

## 1. 安装与运行

发布包是绿色目录，解压/拷到任意位置即可，目录结构：

```
leanyou.exe        主程序（桌宠 + 命令行客户端，同一 exe 双模式）
model.config.json  模型切换配置（默认选中哪个模型）
behavior.json      自动表演配置（时间表 / 空闲推进 / 动作组合）
model/             模型资源
  LiteWean/        小薇（帧序列模型，46 个动作）
  LiteXia/         小霞（视频转帧模型，51 个动作）
  README.md
README.md / MODELS.md / CONFIG.md   本文档
```

**启动**：双击 `leanyou.exe`。首次启动会出现在屏幕右下角，并播放一次问候（`greet`）。
**退出**：托盘图标右键 →「退出」，或命令行 `leanyou.exe exit`（都会先播一次告别动作再退出）。

> 环境要求：Windows 10/11 x64。默认使用软件渲染（内存占用低），`leanyou.exe --gpu` 可切换到 GPU 渲染。
> 同一时间只允许一个实例（重复启动会直接退出）。

**关于 Saynextor 宿主**：如果作为 Saynextor 的「灵悠」动画插件运行，Saynextor 会通过命令行参数/环境变量接管启动、移动与退出，
此时模型目录的部署名可能是 `LeanYou.exe`（由 `plugins/leanyou/win-x64/config.json` 的 `executablePath` 指定），
本包的文件结构与用法完全相同。

## 2. 桌面操作

| 操作 | 效果 |
|---|---|
| 左键按住拖动 | 移动窗口（松手生效，不会弹回原位） |
| 鼠标滚轮（悬停在人物上） | 缩放大小，每档 ±10%，范围 120~1000 像素高；以底边中心为锚点，自动存 `pet.size` |
| 双击人物 | 轮换播放 `triggerCycle` 里的动作（说话 → 招手 → 走路 → 待机） |
| 右键人物 | 弹出与托盘右键相同的菜单 |
| 托盘图标：单击 | 显示 / 置前 |
| 托盘图标：双击 | 播放「说话手势」（没有该动作的模型则回待机） |
| 托盘图标：右键 | 动作分组子菜单（点一下播放该动作）、更改模型、置顶开关、回到待机、暂停/恢复自动表演、退出 |
| 悬停人物 | 显示手绘圆角边框提示可交互 |

启动参数：

| 参数 | 说明 |
|---|---|
| `leanyou.exe` | 启动桌宠（模型由 `model.config.json` 决定） |
| `leanyou.exe <模型目录>` | 用指定目录的模型启动（覆盖配置） |
| `--no-greet` | 跳过启动问候 |
| `--gpu` | 使用 GPU 渲染（默认软件渲染） |

## 3. 命令行（CLI）

同一个 exe 既是桌宠也是客户端：**带命令词启动就是 CLI**，通过命名管道（默认 `NetorLeanYouCmd`）把命令发给运行中的实例，
输出一行结果后退出。桌宠没运行时提示「灵悠未运行」。

```
leanyou.exe help               显示全部命令
leanyou.exe list               按分组列出全部动作代码
leanyou.exe anims              动作总览（帧数 / 倍率 / 播放方式 / 内循环 / 预载）
leanyou.exe anims <代码>       单个动作的完整生效参数
leanyou.exe anims groups       按分组列出动作
leanyou.exe anims check        校验 animations.json 与帧目录
leanyou.exe models             列出所有可用模型（当前模型带 *）
leanyou.exe model <名>         切换模型（写回 model.config.json 并热加载，无需重启）
leanyou.exe play <代码>        循环播放该动作（loopRange 动作停在内循环），直到切换或 idle/stop
leanyou.exe play <代码> pin    常驻：一直循环，丢弃一切非人工入队（需 loopRange + 收尾段）
leanyou.exe pin | pin off      查看常驻 / 解除（unpin 同义；idle、stop 也解除）
leanyou.exe play <代码> once   播放一遍后回待机
leanyou.exe queue <a> <b> ...  依次入队播完：普通动作播一遍回待机；队尾是循环动画（有 loopRange）则一直循环，等下一次入队或 idle/stop
leanyou.exe idle | stop        停止当前动作回待机（可驻留动作会先播完收尾段，不硬切）
leanyou.exe speed [x|reset]    查看 / 设置会话倍率（0.2~4.0，不写盘）
leanyou.exe reload             热重载 animations.json 与帧目录
leanyou.exe size <120-1000>    设置显示高度（像素），等价于滚轮缩放
leanyou.exe move <x> <y>       移动到屏幕物理坐标（左上角）
leanyou.exe topmost [on|off]   窗口置顶开关（持久化到 pet.topmost）
leanyou.exe behavior [on|off]  查看行为引擎摘要 / 暂停、恢复自动表演
leanyou.exe status             当前状态：ver / state / size / pos / clips / phase / auto / idleSec / topmost / speed / model
leanyou.exe exit               （先播告别动作再）退出
```

## 4. 自动表演（行为引擎）

没人操作时桌宠按 `behavior.json` 自己表演，分六层优先级，高优先级一到立刻打断低优先级（0.25 秒交叉淡化）：

```
用户命令（play/queue/idle）> 用户交互（拖动/悬停/双击/托盘）> 启动与退出仪式
> 时间表（看时间打招呼）> 空闲推进（待久了找事做）> 待机轮换（兜底换动作）
```

- 手动 `play` 进入 **manual lock**（`status` 里 `phase=manual`），锁住一切自动行为，直到 `idle`/`stop` 或另一条 `play`
- **可驻留动作**（`work`/`computer`/`sit`/`read`/`tea`/`sleep`/`listen`，见 animations.json 的 `loopRange`）：
  进入 → 内循环 → 结束时补播收尾段回站姿；停留时长由 `behavior.json` 的 `dwell` 决定（到点自动推进队列）
- **任何打断都走收尾段**：`idle`/`stop`、队列里有下一个动作、AI 事件切换、叫醒，都先播完收尾帧再切（不硬切）
- **普通动作不被硬切**：没有 `loopRange` 的动作被 `play`/`queue`/托盘/`idle` 打断时，等它这一遍自然播完再切（不是立刻顶掉）；
  左键点击、拖动、悬停划过、双击这些人工打断仍**即时**（有收尾段的动作先补收尾帧，普通动作直接切）
- `listen`/`think`/`talk_gesture` 是 AI 事件常驻状态：`play` 不带 `once`、或 `queue` 放在队尾都一直循环，等下一个入队自然替换（先播收尾段再切）
- **常驻（pin）**：`play <动作> pin` 锁定当前动作（`status` 的 `pin=<动作>`、`phase=pin`）。常驻期间 `play`/`queue`/自动表演/AI 事件全部被丢弃（回 `忽略: 当前常驻 ...`），
  只有人工操作或命令解除：`pin off`/`unpin`/`idle`/`stop`、左键点击、拖动、悬停（划过即解除）、双击、托盘点动作；`exit`/换模型/`reload` 也会自动解除。
  常驻动作必须有 `loopRange` 且带收尾段（`work`/`computer`/`sit`/`read`/`tea`/`sleep`/`listen`/`think`/`talk_gesture`），否则拒绝。
  `play <其它动作> pin` 可换锁（当前动作先播收尾再切）；常驻不持久化（重启回待机）。
  写法容错：**不支持的 pin 一律丢弃、动画照常播放**（`play hum pin` → 播 hum 循环；`play listen once pin` → 播一遍；`queue sit pin` → 忽略 pin 播 sit；报错信息里会注明已忽略 pin）。
- `queue` 语义：队首到队尾依次播；中间步骤播一遍（引入+内循环+收尾）；**队尾若是循环动画则一直循环**；队尾是普通动作则播一遍后回待机
- 用户任何操作（拖动、点击、命令行）都会把「空闲计时」归零；鼠标悬停/划过只刷新空闲计时（不清推进层级）；睡眠中被叫醒先播一个 `yawn` 再回待机
- 夜间 22:00–06:00 自动屏蔽高调动动作（joy/play/跑跳类/greet/startle/beckon/struggle）
- 时间表命中记录写 `<exe 目录>/pet.behavior.json`，跨天自动清零
- 托盘菜单「暂停自动表演 / 恢复自动表演」可随时开关

默认的 `behavior.json`（发布包自带）：

- 时间表 6 条：`morning` 07:00–09:00、`lunch` 12:00–12:30（每天一次）、`afternoon` 14:00–17:00、`evening` 18:00–20:00、`night` 22:00–06:00、`hourly` 每整点
- 空闲推进 3 层：30 秒「自娱」→ 2 分钟「工作态（先伸懒腰）」→ 10 分钟「犯困（长驻睡觉）」
- 动作组合 10 个：`morning` / `lunch` / `work` / `read` / `sleepy` / `hello` / `bye` / `tease` / `alert` / `stroll`
- 仪式：启动 `hello`、退出 `bye`（行礼与招手二选一）、醒来 `yawn`

## 5. 运行时文件

程序在**自身所在目录**（通常是 exe 目录）里保存运行状态，可随时删除，删除后按默认值重建：

| 文件 | 作用 |
|---|---|
| `pet.size` | 当前显示高度（像素，如 `480`）；缺省 360 |
| `pet.topmost` | 置顶开关（`1` 开 / `0` 关）；默认开 |
| `pet.behavior.json` | 自动表演的「今日已触发」记录；跨天清空 |
| `run.log` | 运行日志（启动参数、模型加载、`anim warn`、每 5 秒一行状态统计） |
| `crash.log` | 启动致命错误的异常堆栈（正常情况下不存在） |

## 6. 常见问题

**画面发糊？** 帧素材必须是「窗口尺寸」的预缩放图（小薇 `small/` 为 239×360，小霞 `clips_webp/` 为 270×360）。
用 `leanyou.exe anims check` 或 `anims` 看是否有「帧尺寸 != 窗口尺寸」的警告；有警告说明素材要重新出图/转帧。

**没有声音？** 桌宠本身不发声，只有动作与表情。

**想换角色？** 托盘右键 →「更改模型」，或 `leanyou.exe model LiteXia` / `leanyou.exe model LiteWean`，或直接改 `model.config.json` 后重启。

**动画不播放 / 启动后没动作？** 看 `run.log` 里的 `anim warn:` 与 `anim config:` 行；多半是帧目录缺失或 `animations.json` 写错，
用 `leanyou.exe anims check` 校验。

**模型目录被我改乱了？** 用发布包原样覆盖 `model/` 即可恢复（`model.config.json` 与 `pet.*` 可以保留）。

**桌宠跑到屏幕外了？** `leanyou.exe move <x> <y>` 或删掉 `pet.size`/`pet.topmost` 后重启，默认回到主屏右下角。

## 7. 再发布（维护者）

- 构建发布：`publish.cmd`（或 `powershell -File publish.ps1`）→ 自动 +1 版本号，产物在 `dist/`。
- 部署到 Saynextor：`deploy.cmd`（或 `powershell -File deploy.ps1`）→ 把 `dist/` 同步到 `D:\Saynextor\LeanYou`（改名为 `LeanYou.exe`、替换 `model/`、保留 `model.config.json` 与 `pet.*`，替换前自动备份）。
- 动画素材的生成与管线工具见仓库 `docs/skills/pet-animation/`（视频标准 / 归一化切帧 / 建模型 / 验收）。
