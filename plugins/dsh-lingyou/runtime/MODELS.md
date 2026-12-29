# 角色模型说明（小薇 LiteWean / 小霞 LiteXia）

发布包 `model/` 里有两个模型目录，由 `model.config.json` 决定启动时加载哪个（默认值见该文件），
也可以用 `leanyou.exe model <名>` 或托盘右键「更改模型」随时切换（热加载，不用重启）。

两份模型共用同一套程序与动画配置格式，差别只在「身份外观」与「动作素材怎么来的」。

| | 小薇 LiteWean | 小霞 LiteXia |
|---|---|---|
| 身份 | 旧模型（原名 LiteWean） | 新模型（视频动作） |
| `pet.model.json` | v2，含物理层（眨眼/呼吸/步摇/披帛等 9 层） | v3，只有外观与身份字段 |
| 画布 | 1360×2048（2:3） | 834×1112（3:4） |
| 显示高度 | 360（窗口 240×360；帧 239×360，宽度由 Ceiling 取整） | 360（窗口 270×360） |
| 运行时帧 | `small/clips/<动作>/fNNN.webp`，239×360 预缩放，WebP q80 | `clips_webp/<动作>/fNNN.webp`，270×360 预缩放，WebP q80 |
| 动作数 | **46** | **51** |
| 待机动作 | `idle_video`（待机呼吸） | `idle_video`（待机呼吸） |
| 动作闭环 | 部分动作是 `oneWay`（`greet`/`bow`），退出时自动补一次乒乓往返 | 51 个动作全部闭环（首末帧同一站姿），`loopMode="closed"` |
| 切动作过渡 | 默认交叉淡化 0.25s（`crossFadeSec`） | 硬切（`crossFadeSec` 设 0，避免半透明叠影） |
| 特殊动作 | `idle_front`（带物理层）、`talk`（口型层 2 帧@7fps）、`wave`（2 帧@4fps）、`listen`（内循环） | 无物理层、无口型层；全部是视频转帧 |
| 帧缓存预算 | 默认 40MB | 48MB（`cacheMB`；整段约 118 帧约 47MB） |
| 磁盘占用（发布包） | 68.3MB（3605 帧，`small/clips` 67.6MB + 部件/底图） | 43.4MB（4811 帧，`clips_webp`） |
| 源素材 | 原始视频不入库/不发布（本仓库只有小尺寸帧） | `clips/<动作>.mp4` 51 段、约 68MB，**只在仓库**，发布包排除 mp4 |
| 共同点 | 动作配置都在各自的 `animations.json`；名字/分组/待机/双击轮换/展示顺序都在里面 | 同左 |

## 一、小薇 LiteWean

- **定位**：2D 手绘赛璐璐风格的唐制少女立绘（画布 1360×2048），带一层「物理层」让 2D 静态底图活起来：
  - 眨眼：`small/parts/eyes_closed.webp`，随机间隔 2.5~6.0 秒，闭合 0.07s / 保持 0.06s / 张开 0.10s
  - 呼吸：`base.webp` 上下 2.5px、周期 3.6 秒
  - 步摇 / 披帛：9 个部件（左右步摇、金步摇串、左右披帛各 3 节）按 `layers` 的 `motion`（`pendulum` 单摆 / `wave` 波动）随鼠标移动与时间摆动
- **帧来源**：`small/clips/<动作>/fNNN.webp`，每帧 239×360（路径含 `small/` 即判定为「预缩放」，运行时不再二次缩放）。
  有 46 个动作（含 1 个静态帧动作 `idle_front`、1 个双帧动作 `wave`、口型动作 `talk`）。
- **`pet.model.json` 字段**：`canvas`、`displayHeight`、`base`、`blink`、`breath`、`sway`、`layers`、`actions`、`prescaled: true`。
  `idle_front` / `talk` 两个动作标了 `physics: true`，会走物理层绘制；`idle_side` 是单帧站姿（`fps=0`，不启用物理层）。
- **`behavior.json`**：模型目录里也有一份（与仓库根 `behavior.json` 内容相同，可分别覆盖）；行为引擎查找顺序是
  `<exe 目录>/behavior.json` → `<模型目录>/behavior.json` → 内置默认。
- **注意**：`wave` 动作的帧是 120×180（小于窗口 239×360），`anims check` 会有 1 条尺寸警告——这是历史遗留素材，运行时会二次缩放（略糊），不影响功能。

## 二、小霞 LiteXia

- **定位**：唐制汉服少女，2D 动漫风，834×1112 绿幕视频转出来的透明帧动作，全部 51 个动作都是「同一站姿起、同一站姿止」的闭环素材。
- **素材管线**：`clips/<动作>.mp4`（834×1112、24fps、纯绿幕 `#00FF00`、无音轨）→
  `resources/Xiaoxia_workflow/normalize.py` 归一化闭环（丢掉开头 1~3 帧 AI 垫图偏亮帧、以该动作自己的站姿帧为基准、尾部 smoothstep 回归）→
  `resources/Xiaoxia_workflow/mp4_to_frames.py` 抠像（`chromakey` + `despill`）+ Lanczos 缩到 270×360 → `clips_webp/<动作>/fNNN.webp`。
- **运行时只用 `clips_webp/`**：AwAUI 图像解码只支持 WebP/PNG，没有视频解码器；mp4 是「源码」，改了 mp4 要重跑转换脚本。
  `publish.ps1` 打包时会把 `model/**/*.mp4`（51 个约 68MB）排除，所以发布包只有 WebP 帧。
- **`pet.model.json` 字段**：`name`、`displayName`、`character`、`canvas`、`displayHeight`、`background`、`placement`（`heightRatio`/`widthRatio`/`anchor`，只用于素材管线定位，运行时不用）。
- **`loopMode: "closed"`**：退出仪式不再给动作追加乒乓往返（`oneWay` 语义对小霞不适用）。
- **`cacheMB: 48`**：`animations.json` 顶层设置，整段 118 帧约 47MB，预算小了会反复解码掉帧。
- **帧的 `expectCount`**：每个动作在 `animations.json` 里都写了 `expectCount`，`anims check` 会核对实际帧数是否一致。

## 三、动作清单

### 小薇 LiteWean（46 个动作，6 个分组）

| 动作代码 | 名称 | 分组 | 帧数 | 帧目录 | 播放设置 |
|---|---|---|---:|---|---|
| `idle_front` | 正面站立 | 待机·姿势 | 1 | `small/base.webp` | 静态 fps=0；物理层 `physics` |
| `idle_side` | 正面站立 | 待机·姿势 | 1 | `small/clips/idle_side/f00.webp` | 静态 fps=0 |
| `walk_right` | 右走 | 行走·奔跑 | 38 | `small/clips/walk_vid/f*.webp` | — |
| `walk_left` | 左走 | 行走·奔跑 | 38 | `small/clips/walk_left_vid/f*.webp` | — |
| `wave` | 挥手 | 说话·招呼 | 2 | `small/clips/wave/f*.webp` | 名义时长 2.6s |
| `talk` | 说话口型 | 说话·招呼 | 1 | `small/base.webp` | 静态 fps=0；物理层 `physics`；名义时长 2.4s；口型层 `mouth` |
| `idle_video` | 待机呼吸 | 待机·姿势 | 46 | `small/clips/idle_vid/f*.webp` | 预载 `preload` |
| `talk_video` | 说话 | 说话·招呼 | 49 | `small/clips/talk_vid/f*.webp` | 名义时长 3.0s |
| `wave_video` | 招手 | 说话·招呼 | 46 | `small/clips/wave_vid/f*.webp` | 名义时长 3.0s |
| `walk_front` | 迎面走 | 行走·奔跑 | 49 | `small/clips/walk_front/f*.webp` | — |
| `walk_back` | 背面走 | 行走·奔跑 | 117 | `small/clips/walk_back/f*.webp` | — |
| `greet` | 问候 | 说话·招呼 | 117 | `small/clips/greet/f*.webp` | 单程 `oneWay` |
| `spin` | 旋转 | 跳跃·旋转 | 117 | `small/clips/spin/f*.webp` | — |
| `jump` | 跳跃 | 跳跃·旋转 | 117 | `small/clips/jump/f*.webp` | — |
| `jump2` | 欢跳 | 跳跃·旋转 | 117 | `small/clips/jump2/f*.webp` | — |
| `run` | 跑步 | 行走·奔跑 | 59 | `small/clips/run/f*.webp` | — |
| `trot` | 小跑 | 行走·奔跑 | 19 | `small/clips/trot/f*.webp` | — |
| `fast` | 快跑 | 行走·奔跑 | 23 | `small/clips/fast/f*.webp` | — |
| `sprint` | 疾跑 | 行走·奔跑 | 28 | `small/clips/sprint/f*.webp` | — |
| `sit` | 坐下 | 生活·情境 | 117 | `small/clips/sit/f*.webp` | — |
| `startle` | 受惊 | 情绪·表情 | 117 | `small/clips/startle/f*.webp` | — |
| `struggle` | 挣扎 | 情绪·表情 | 117 | `small/clips/struggle/f*.webp` | — |
| `joy` | 欢喜 | 情绪·表情 | 117 | `small/clips/joy/f*.webp` | — |
| `distress` | 苦恼 | 情绪·表情 | 117 | `small/clips/distress/f*.webp` | — |
| `sad` | 悲伤 | 情绪·表情 | 117 | `small/clips/sad/f*.webp` | — |
| `think` | 托腮思考 | 待机·姿势 | 98 | `small/clips/think/f*.webp` | `pingpong` |
| `smile` | 温暖微笑 | 待机·姿势 | 57 | `small/clips/smile/f*.webp` | — |
| `playful` | 顽皮 | 情绪·表情 | 12 | `small/clips/playful/f*.webp` | — |
| `play` | 抛球游戏 | 生活·情境 | 117 | `small/clips/play/f*.webp` | — |
| `stretch` | 伸懒腰 | 生活·情境 | 117 | `small/clips/stretch/f*.webp` | — |
| `tea` | 喝茶 | 生活·情境 | 12 | `small/clips/tea/f*.webp` | — |
| `shy` | 害羞 | 情绪·表情 | 44 | `small/clips/shy/f*.webp` | — |
| `pout` | 撅嘴 | 情绪·表情 | 12 | `small/clips/pout/f*.webp` | — |
| `poses` | 切换站姿 | 待机·姿势 | 117 | `small/clips/poses/f*.webp` | — |
| `read` | 看书 | 生活·情境 | 117 | `small/clips/read/f*.webp` | — |
| `computer` | 玩电脑 | 生活·情境 | 117 | `small/clips/computer/f*.webp` | — |
| `work` | 工作 | 生活·情境 | 117 | `small/clips/work/f*.webp` | — |
| `yawn` | 打哈欠 | 生活·情境 | 117 | `small/clips/yawn/f*.webp` | — |
| `curious` | 好奇张望 | 情绪·表情 | 117 | `small/clips/curious/f*.webp` | — |
| `bow` | 行礼 | 说话·招呼 | 117 | `small/clips/bow/f*.webp` | 单程 `oneWay` |
| `hum` | 哼歌 | 生活·情境 | 49 | `small/clips/hum/f*.webp` | — |
| `sleep` | 打瞌睡 | 生活·情境 | 117 | `small/clips/sleep/f*.webp` | — |
| `beckon` | 招财 | 说话·招呼 | 117 | `small/clips/beckon/f*.webp` | — |
| `nod` | 点头 | 说话·招呼 | 117 | `small/clips/nod/f*.webp` | — |
| `talk_gesture` | 说话手势 | 说话·招呼 | 117 | `small/clips/talk_gesture/f*.webp` | — |
| `listen` | 倾听 | 说话·招呼 | 115 | `small/clips/listen/f*.webp` | 内循环 `{"from": 78, "to": 115, "mode": "pingpong"}` |

### 小霞 LiteXia（51 个动作，7 个分组）

| 动作代码 | 名称 | 分组 | 帧数 | 帧目录 | 播放设置 |
|---|---|---|---:|---|---|
| `beckon` | 招财 | 说话·招呼 | 118 | `clips_webp/beckon/f*.webp` | — |
| `bow` | 行礼 | 说话·招呼 | 112 | `clips_webp/bow/f*.webp` | — |
| `computer` | 玩电脑 | 生活·情境 | 117 | `clips_webp/computer/f*.webp` | — |
| `curious` | 好奇张望 | 情绪·表情 | 116 | `clips_webp/curious/f*.webp` | — |
| `distress` | 苦恼 | 情绪·表情 | 117 | `clips_webp/distress/f*.webp` | — |
| `fast` | 快跑 | 行走·奔跑 | 118 | `clips_webp/fast/f*.webp` | — |
| `greet` | 问候 | 说话·招呼 | 113 | `clips_webp/greet/f*.webp` | — |
| `hum` | 哼歌 | 生活·情境 | 117 | `clips_webp/hum/f*.webp` | — |
| `idle_video` | 待机呼吸 | 待机·姿势 | 84 | `clips_webp/idle_video/f*.webp` | 预载 `preload` |
| `joy` | 欢喜 | 情绪·表情 | 116 | `clips_webp/joy/f*.webp` | — |
| `jump` | 跳跃 | 跳跃·旋转 | 101 | `clips_webp/jump/f*.webp` | — |
| `jump2` | 欢跳 | 跳跃·旋转 | 116 | `clips_webp/jump2/f*.webp` | — |
| `listen` | 倾听 | 说话·招呼 | 118 | `clips_webp/listen/f*.webp` | — |
| `nod` | 点头 | 说话·招呼 | 116 | `clips_webp/nod/f*.webp` | — |
| `play` | 抛球游戏 | 生活·情境 | 111 | `clips_webp/play/f*.webp` | — |
| `playful` | 顽皮 | 情绪·表情 | 117 | `clips_webp/playful/f*.webp` | — |
| `poses` | 切换站姿 | 待机·姿势 | 119 | `clips_webp/poses/f*.webp` | — |
| `pout` | 撅嘴 | 情绪·表情 | 117 | `clips_webp/pout/f*.webp` | — |
| `read` | 看书 | 生活·情境 | 118 | `clips_webp/read/f*.webp` | — |
| `run` | 跑步 | 行走·奔跑 | 118 | `clips_webp/run/f*.webp` | — |
| `sad` | 悲伤 | 情绪·表情 | 117 | `clips_webp/sad/f*.webp` | — |
| `shy` | 害羞 | 情绪·表情 | 117 | `clips_webp/shy/f*.webp` | — |
| `sit` | 坐下 | 生活·情境 | 118 | `clips_webp/sit/f*.webp` | — |
| `sleep` | 打瞌睡 | 生活·情境 | 115 | `clips_webp/sleep/f*.webp` | — |
| `smile` | 温暖微笑 | 待机·姿势 | 99 | `clips_webp/smile/f*.webp` | — |
| `spin` | 旋转 | 跳跃·旋转 | 118 | `clips_webp/spin/f*.webp` | — |
| `sprint` | 疾跑 | 行走·奔跑 | 118 | `clips_webp/sprint/f*.webp` | — |
| `startle` | 受惊 | 情绪·表情 | 116 | `clips_webp/startle/f*.webp` | — |
| `stretch` | 伸懒腰 | 生活·情境 | 117 | `clips_webp/stretch/f*.webp` | — |
| `struggle` | 挣扎 | 情绪·表情 | 118 | `clips_webp/struggle/f*.webp` | — |
| `talk_gesture` | 说话手势 | 说话·招呼 | 116 | `clips_webp/talk_gesture/f*.webp` | — |
| `talk_video` | 说话 | 说话·招呼 | 104 | `clips_webp/talk_video/f*.webp` | — |
| `tea` | 喝茶 | 生活·情境 | 115 | `clips_webp/tea/f*.webp` | — |
| `think` | 托腮思考 | 待机·姿势 | 116 | `clips_webp/think/f*.webp` | — |
| `trot` | 小跑 | 行走·奔跑 | 118 | `clips_webp/trot/f*.webp` | — |
| `walk_back` | 背面走 | 行走·奔跑 | 117 | `clips_webp/walk_back/f*.webp` | — |
| `walk_front` | 迎面走 | 行走·奔跑 | 107 | `clips_webp/walk_front/f*.webp` | — |
| `walk_left` | 左走 | 行走·奔跑 | 118 | `clips_webp/walk_left/f*.webp` | — |
| `walk_right` | 右走 | 行走·奔跑 | 118 | `clips_webp/walk_right/f*.webp` | — |
| `wave_video` | 招手 | 说话·招呼 | 118 | `clips_webp/wave_video/f*.webp` | — |
| `work` | 工作 | 生活·情境 | 117 | `clips_webp/work/f*.webp` | — |
| `yawn` | 打哈欠 | 生活·情境 | 115 | `clips_webp/yawn/f*.webp` | — |
| `eat_chicken` | 吃鸡 | 生活·情境 | 117 | `clips_webp/eat_chicken/f*.webp` | 内循环 `{"from": 66, "to": 84, "mode": "pingpong"}`（可常驻） |
| `dance` | 跳舞 | 舞蹈·才艺 | 142 | `clips_webp/dance/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `fan` | 摇扇 | 舞蹈·才艺 | 140 | `clips_webp/fan/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `flower_hands` | 摇花手 | 舞蹈·才艺 | 142 | `clips_webp/flower_hands/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `hip_sway` | 扭胯 | 舞蹈·才艺 | 142 | `clips_webp/hip_sway/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `lantern` | 提灯笼 | 舞蹈·才艺 | 141 | `clips_webp/lantern/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `sword_dance` | 舞剑 | 舞蹈·才艺 | 139 | `clips_webp/sword_dance/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `umbrella` | 撑伞 | 舞蹈·才艺 | 141 | `clips_webp/umbrella/f*.webp` | `once: true`（只播一遍，不循环、不常驻） |
| `meditate` | 打坐修炼 | 生活·情境 | 142 | `clips_webp/meditate/f*.webp` | 内循环 `{"from": 60, "to": 92, "mode": "pingpong"}`（可常驻） |

## 四、分组与快捷动作

两个模型用同一套 6 个分组名：`待机·姿势` / `说话·招呼` / `行走·奔跑` / `跳跃·旋转` / `情绪·表情` / `生活·情境`，小霞另有第 7 组 `舞蹈·才艺`（7 个动作），
但每组包含的动作略有差别（见上表）。托盘菜单按 `animations.json` 的 `groups` 生成（去掉 `hidden` 动作），
所以改分组只改 `animations.json`。

| 配置项 | 小薇 | 小霞 | 说明 |
|---|---|---|---|
| `idle.clip` | `idle_video` | `idle_video` | 默认待机动作 |
| `idle.variants` | `idle_video`/`idle_side`/`poses`/`idle_video`/`smile` | 无（只用 `idle_video`） | 老版待机变体（行为引擎优先接管轮换） |
| `triggerCycle` | `talk`、`wave`、`walk_right`、`idle` | `talk_video`、`wave_video`、`walk_right`、`idle` | 双击人物时的轮换序列（`idle` 表示回待机） |
| `showcase.order` | 39 个动作 | 51 个动作 | `PET_SHOWCASE=1` 自动连播顺序；`holdSec` 4.0、`idleSec` 2.5 |

## 五、怎么新增 / 修改模型

- 只改配置（改动作名称、分组、倍率、帧目录、内循环、淡入淡出）：改 `model/<模型>/animations.json`，
  然后 `leanyou.exe reload` 热重载，`leanyou.exe anims check` 校验。
- 加一个新模型/新动作的完整流程与脚本：见仓库 `docs/skills/pet-animation/`（视频标准 → 归一化切帧 → 建模型 → 写配置 → 验收）。
- 配置字段逐项说明见 [CONFIG.md](CONFIG.md)；素材标准数值见仓库 `docs/skills/pet-animation/references/animation-standard.md`。
