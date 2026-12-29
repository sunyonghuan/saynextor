# 配置详解（配置、状态文件与环境变量）

灵悠（Netor.LeanYou）的所有可调项都在配置文件里，改完即可生效（部分需要 `reload` 或重启）。
本文件按「文件 → 字段」逐项说明；模型动作清单见 [MODELS.md](MODELS.md)，安装与用法见 [README.md](README.md)。

## 0. 文件总览与查找顺序

```
leanyou.exe 目录（= 运行目录）
├── model.config.json      ★ 选哪个模型（可改；托盘/CLI 切换会写回）
├── behavior.json          ★ 自动表演（时间表/空闲推进/动作组合/仪式）
├── pet.size               · 上次的显示高度（自动写）
├── pet.topmost            · 上次的置顶开关（自动写）
├── pet.behavior.json      · 自动表演当日已触发记录（自动写）
├── run.log                · 运行日志（自动写）
├── crash.log              · 致命错误堆栈（异常时才有）
└── model/
    ├── LiteWean/
    │   ├── pet.model.json       外观/身份 + 物理层
    │   ├── animations.json      ★ 动作清单与播放参数
    │   ├── behavior.json        模型级自动表演配置（可选，覆盖 exe 目录那份）
    │   ├── small/               运行时帧（239×360 WebP）+ 部件
    │   └── tray.ico             托盘图标
    └── LiteXia/
        ├── pet.model.json       外观/身份
        ├── animations.json      ★ 动作清单与播放参数
        ├── clips/               源视频（仅仓库；发布包不含）
        ├── clips_webp/          运行时帧（270×360 WebP）
        └── tray.ico             托盘图标
```

查找顺序：

| 配置 | 查找位置（先找到先用） |
|---|---|
| `model.config.json` | `<exe 目录>` → 开发态仓库根目录（向上 5 级） |
| `behavior.json` | `<exe 目录>` → `<模型目录>` → 代码内置默认 |
| `animations.json` | `<模型目录>/animations.json`（或用 `pet.model.json` 的 `"animations"` 指定别的路径）；找不到则回退读 `pet.model.json` 里的旧 `clips` 字段 |
| 模型目录 | 命令行参数 `<模型目录>` → `model.config.json` 的 `modelDir` → `model` → 内置 `model/`、`model/LiteWean/` |

> `model.config.json`、`animations.json`、`behavior.json` 允许 `//` 行注释与尾逗号；`pet.model.json` 是严格 JSON（不能写注释）。

---

## 1. model.config.json —— 选哪个模型

```jsonc
{
  // 要加载的模型：下面 models 里的键名，或直接写 model/ 下的子目录名
  "model": "LiteXia",

  // 可选：直接指定模型目录（绝对路径，或相对本文件）；填了优先级高于 model
  "modelDir": "",

  // 已登记的模型：dir 相对本文件所在目录（或写绝对路径），displayName 用于窗口标题/托盘
  "models": {
    "LiteWean": { "dir": "model/LiteWean", "displayName": "小薇" },
    "LiteXia":  { "dir": "model/LiteXia",  "displayName": "小霞" }
  }
}
```

| 字段 | 说明 |
|---|---|
| `model` | 模型名。先查 `models` 登记，再查 `<配置目录>/model/<名字>`；都不存在则回退内置默认 |
| `modelDir` | 直接指定模型目录（绝对或相对本文件）。非空且含 `pet.model.json` 时优先使用 |
| `models.<键>.dir` | 模型目录（相对本文件或绝对路径） |
| `models.<键>.displayName` | 展示名：窗口标题写「灵悠 Netor.LeanYou · 小霞 LiteXia」，托盘提示、CLI 帮助也用这个 |

- 三种切换方式：改文件后重启、`leanyou.exe model <名>`（写本文件并热加载）、托盘右键「更改模型」。
- 程序写回本文件时会保留 UTF-8 BOM 与原有注释。
- 文件缺失或 JSON 解析失败**不会阻塞启动**，直接走内置默认（`run.log` 会记一行 `model dir=... config=...`）。

---

## 2. pet.model.json —— 模型外观/身份

### 2.1 小霞 LiteXia（v3，仅身份与外观）

```json
{
  "version": 3,
  "name": "LiteXia",
  "displayName": "小霞",
  "character": "唐制汉服少女（2D 动漫风）",
  "canvas": [834, 1112],
  "displayHeight": 360,
  "background": "#00FF00",
  "placement": { "heightRatio": 0.6667, "widthRatio": 0.5, "anchor": "center" }
}
```

| 字段 | 说明 |
|---|---|
| `name` / `displayName` | 模型标识 / 中文展示名（`model.config.json` 的 `displayName` 优先） |
| `canvas` | 画布宽高，决定窗口宽高比：`窗口宽 = round(canvasW × displayHeight / canvasH)`，`窗口高 = displayHeight` |
| `displayHeight` | 基准显示高度（默认 360；若存在 `pet.size` 则被其覆盖） |
| `background` | 素材管线的绿幕色（运行时不用） |
| `placement` | 素材管线的人物占比/锚点（运行时不用） |

### 2.2 小薇 LiteWean（v2，带物理层）

```jsonc
{
  "version": 2,
  "canvas": [1360, 2048],
  "displayHeight": 360,
  "prescaled": true,
  "base":  { "file": "small/base.webp", "z": 0 },
  "blink": { "file": "small/parts/eyes_closed.webp", "x": 585, "y": 315, "z": 20,
             "intervalSec": [2.5, 6.0], "closeSec": 0.07, "holdSec": 0.06, "openSec": 0.1 },
  "breath": { "ampPx": 2.5, "periodSec": 3.6 },
  "sway":   { "ampDeg": 0.5, "periodSec": 7.0 },
  "layers": [
    { "name": "tassel_left", "file": "small/parts/tassel_left.webp", "x": 461, "y": 260, "z": 10,
      "pivot": [14, 15], "motion": "pendulum",
      "params": { "length": 330, "damping": 0.025, "gain": 1.0, "phase": 0.0 } }
  ],
  "actions": { "talk": {...}, "wave": {...}, "walk": {...} }
}
```

| 字段 | 说明 |
|---|---|
| `base.file` | 静态底图（`idle_front` / `talk` 这类 `physics: true` 的动作用它） |
| `blink` | 眨眼：`x/y` 为部件在画布上的坐标（乘 Scale），`intervalSec` 为随机间隔范围，`closeSec/holdSec/openSec` 为闭合/保持/张开时长 |
| `breath` | 呼吸：上下幅度（像素，画布坐标）与周期（秒） |
| `sway` | 整体轻微摇摆：角度幅度与周期（秒） |
| `layers[]` | 物理层部件：`pivot` 是旋转支点（画布坐标），`motion` 取 `pendulum`（单摆：用 `length/damping/gain/phase`）或 `wave`（波动：用 `amp/freq/phase/axis`） |
| `actions` | 旧版交互动作定义（`talk`/`wave`/`walk`），现版由 `animations.json` 的动作接管，仅保留兼容 |
| `prescaled` | 帧已按 `displayHeight` 预缩放；路径含 `small/` 或 `clips_webp/` 时程序也会自动判定为预缩放 |

> 运行时帧尺寸必须等于窗口尺寸（预缩放），否则会被程序二次缩放而发糊。路径里只要含 `/small/` 或 `/clips_webp/` 就按预缩放处理。

---

## 3. animations.json —— 动作清单与播放参数（最重要）

每个模型一个。**有哪些动作、每个动作怎么放**全写在这里，加动作/调倍率只改 JSON，不改程序。

### 3.1 顶层字段

| 字段 | 默认 | 说明 |
|---|---|---|
| `version` | 1 | 配置版本 |
| `model` | — | 对应 `pet.model.json` 的 `name`（仅记录） |
| `framesRoot` | `""` | 所有 `frames.dir` 的前缀根（相对模型目录） |
| `cacheMB` | 0（=40） | 帧缓存预算 MB；`PET_CACHE_MB` 环境变量优先。动作帧多（100+ 帧）要调大 |
| `loopMode` | `""` | `"closed"` = 动作首尾同帧、本身闭环：退出仪式不再给单程动作追加乒乓往返（小霞用） |
| `defaults` | 见 3.2 | 所有动作的默认参数，动作条目只写差异 |
| `groups` | — | 托盘菜单分组：`[{"id":1,"name":"待机·姿势","clips":["idle_video",...]}]` |
| `idle` | — | 待机：`{"clip":"idle_video","variants":[{"clip":"..."}]}`（`variants` 可写成字符串或 `{"clip":"..."}`） |
| `triggerCycle` | — | 双击人物时的轮换顺序：小薇 `["talk","wave","walk_right","idle"]`，小霞 `["talk_video","wave_video","walk_right","idle"]`；`idle` 表示回待机 |
| `showcase` | — | 自动连播顺序：`{"order":[...],"holdSec":4.0,"idleSec":2.5}`（也兼容纯数组） |
| `states` | — | 旧 v2 状态机：`{"idle":{"clip":"idle_video","next":"idle","durationSec":0}}`（新模型不用） |
| `clips` | 必填 | 动作表：键名就是 CLI 的 `play <代码>` |

### 3.2 defaults

| 字段 | 默认 | 说明 |
|---|---|---|
| `fps` | 24 | 基准帧率；`0` = 静态帧/物理帧 |
| `speed` | 1.2 | 倍率；有效帧率 = `fps × speed × 会话倍率` |
| `playback` | `"loop"` | `loop` 整体循环 / `pingpong` 往返 / `once` 只播一遍 |
| `pattern` | `"f*.webp"` | 目录式 `frames` 的默认文件名通配 |
| `fade` | `{"inSec":0,"outSec":0}` | 首/尾透明过渡（秒） |
| `transition` | `{"crossFadeSec":0.25}` | 与上一个动作切换时的交叉淡化（秒）。小霞设 **0**（闭环素材硬切） |
| `reverse` | false | 默认是否倒放 |

### 3.3 动作条目 `clips.<代码>`

| 字段 | 缺省 | 说明 |
|---|---|---|
| `label` | 代码 | 托盘菜单 / CLI 里显示的中文名 |
| `group` | — | 所属分组名（展示用；托盘分组以顶层 `groups` 为准） |
| `frames` | 必填 | 帧来源，三种写法见 3.4 |
| `fps` | `defaults.fps` | 源帧率；0 = 静态/物理帧 |
| `speed` | `defaults.speed` | 该动作的倍率（0.2~4.0） |
| `playback` | `defaults.playback` | `loop` / `pingpong` / `once` |
| `loopRange` | — | **驻留段**（三段式播放）：`{"from":38,"to":62,"mode":"pingpong"}`（`from` 含、`to` 不含）。`[0,from)` 进入 → 在 `[from,to)` 内循环 → 该步骤结束时补播 `[to,帧数)` 收尾段再切下一个动作。`from=0` 视为未配置；`to=帧数` 表示无收尾段 |
| `durationSec` | 0 | 名义一遍时长（秒，在 speed 之前）；只影响轮换/口型/once 截止，不改帧时间轴 |
| `fade` | `defaults.fade` | `{"inSec":0.2,"outSec":0.4}` 本动作的首/尾透明过渡（真实秒）。循环动作配 `outSec` 会每圈淡一次，校验会警告 |
| `transition` | `defaults.transition` | `{"crossFadeSec":0.25}` 切到本动作时的交叉淡化 |
| `move` | — | `{"dir":1,"speedPxPerSec":70,"edgeTurn":true}` 走路位移与到边换向（字段已解析；当前版本播放逻辑未使用，仅记录，留待后续版本） |
| `mouth` | — | `{"files":[...],"fps":7,"x":640,"y":440,"z":21}` 口型图层（小薇 `talk`） |
| `physics` | false | 启用物理层（小薇 `idle_front` / `talk`） |
| `oneWay` | false | 单程动作（末帧没回到起始姿态）：退出仪式自动补一次乒乓往返。小薇 `greet` / `bow` |
| `once` | false | 默认按「一遍」处理（`play <代码>` 不带 `once` 也只播一遍） |
| `preload` | false | 启动即预载常驻（`idle_video`） |
| `hidden` | false | 不出现在托盘/`list`（内部动作用） |
| `roles` | — | 逻辑角色别名（仅记录；预留给 `behavior.json` 按角色引用，当前版本未使用） |
| `expectCount` | 0 | 断言帧数；实际不符时 `anims check` 报警告（小霞每个动作都写了） |
| `source` | — | 仅说明：`{"video":"clips/bow.mp4"}` 源素材（不参与播放） |
| `note` | — | 备注 |

### 3.4 frames 三种写法

```jsonc
// ① 目录字符串（推荐）：按 pattern 取文件，自然排序（f2 < f10）
"frames": "clips_webp/listen"

// ② 对象：目录 / 显式文件 / 切片 / 倒放
"frames": { "dir": "clips_webp/listen", "pattern": "f*.webp",
            "from": 0, "count": 0, "expectCount": 118, "reverse": false }
// 或显式文件列表
"frames": { "files": ["small/base.webp"] }

// ③ 显式文件数组（旧写法）
"frames": ["small/base.webp"]
```

### 3.5 播放语义

- 有效帧率 = `fps × speed × 会话倍率`（会话倍率由 CLI `speed <x>` 设置，不写盘，`speed reset` 还原）
- 一遍时长：
  - 普通：`帧数 ÷ (fps × speed)`
  - `pingpong`：`(2×帧数 − 2) ÷ (fps × speed)`
  - `loopRange`（播一遍）：`(from + 循环段长度 + 收尾帧数) ÷ (fps × speed)`，`pingpong` 循环段长度 = `2×(to−from)−2`、`loop` = `to−from`，收尾帧数 = `帧数 − to`
  - `durationSec > 0`：名义时长 `durationSec ÷ speed`
- `fade.inSec`：进入动作的前 N 秒 alpha 0→1；`fade.outSec`：结束前 N 秒 alpha 1→0
- `transition.crossFadeSec`：切到本动作时，上一个动作的最后帧淡出 N 秒
- `loopRange` 三段式：进入 `[0,from)` → 内循环 `[from,to)` → 收尾 `[to,帧数)`
- 无 `loopRange` 的动作被 `play`/`queue`/托盘/`idle` 打断：等这一遍自然播完再切（`to=帧数` 的 `loopRange` 动作同此）；左键点击/拖动/悬停/双击仍即时
  - 步骤到点 / 被打断（点击、`idle`/`stop`、队列里有下一个动作、AI 事件切换、双击、叫醒）时，**先播完收尾段再切换**，不会在循环中段硬切
  - 收尾点是按内循环节拍对齐的（`floor` 到不晚于目标、`ceil` 到不早于当前），所以循环→收尾接续不跳帧，也不会凭空少一圈
  - 手动 `play <动作>`（不带 `once`）与 `hold` 长驻：一直在 `[from,to)` 里循环，等下一次打断
  - `dwell`（见 4.1）决定「停留多久」：`dur` 为整步总时长（含收尾段），到点自动收尾推进
  - 无 `loopRange` 的闭环动作（`hum`/`sleep`）也可驻留：时长四舍五入到「整遍数 × 一遍时长」，结束时正好停在闭环首尾帧

### 3.6 校验（`leanyou.exe anims check`）

启动时警告也会写进 `run.log`（`anim warn: ...`），不阻塞启动。检查项：

- `frames` 缺失 / 帧目录不存在 / 无可用帧 → 该动作被跳过
- 帧数与 `expectCount` 不符；帧尺寸与窗口尺寸不符（提示会二次缩放）
- `fps < 0`；`speed` 不在 0.2~4.0；`loopRange.to <= from`；`loopRange.to` 超帧数；`loopRange.from` 超帧数；`mode`/`playback` 枚举值不对
- `groups` / `triggerCycle` / `idle` / `showcase` / `states` 引用了不存在的动作
- 循环动作配了 `fade.outSec`

---

## 4. behavior.json —— 自动表演

```jsonc
{
  "quietAfterSec": 5,          // 距上次用户操作多少秒后才允许自动表演
  "cooldownSec": 45,           // 同一动作的轮换冷却（秒）
  "dwell": {                   // 可驻留动作的停留时长区间（秒，含收尾段）
    "work": [20, 40], "computer": [15, 30], "read": [15, 30],
    "sit": [8, 16], "tea": [10, 20], "hum": [12, 24], "sleep": [30, 60]
  },
  "idle": {                    // 待机轮换（兜底层）
    "holdMinSec": 6, "holdMaxSec": 14,
    "weights": { "idle_video": 3, "idle_side": 2, "poses": 2, "smile": 2, "curious": 1 }
  },
  "schedule": [                // 时间表：看时间办事
    { "id": "morning", "from": "07:00", "to": "09:00", "everySec": 3600,
      "chance": 0.8, "pick": "morning" },
    { "id": "lunch", "from": "12:00", "to": "12:30", "oncePerDay": true,
      "chance": 1.0, "pick": "lunch" }
  ],
  "progression": [             // 空闲推进：待久了找事做
    { "afterSec": 30, "pollSec": 3, "chance": 0.5, "pick": ["curious", "playful", "hum"] },
    { "afterSec": 120, "pollSec": 5, "chance": 0.7, "pick": ["work", "read", "tea"], "pre": ["stretch"] },
    { "afterSec": 600, "pollSec": 5, "chance": 1.0, "hold": true, "pick": ["sleepy"] }
  ],
  "combos": {                  // 动作组合：「小剧场」
    "morning": { "steps": ["stretch", "greet", "smile"] },
    "bye": { "steps": ["bow", "wave_video"], "pickOne": true }
  },
  "ceremony": {                // 仪式
    "onStart": "hello", "onExit": "bye", "onWake": "yawn", "exitMaxSec": 10
  }
}
```

### 4.1 顶层与公共字段

| 字段 | 默认 | 说明 |
|---|---|---|
| `quietAfterSec` | 5 | 距上次用户操作多久才允许自动表演（秒） |
| `cooldownSec` | 45 | 同一个动作刚播过后的轮换冷却（秒） |
| `dwell` | 7 个动作 | 可驻留动作的停留时长区间（秒，含收尾段）。命中时给该步骤赋随机 `dur`，到点自动收尾并推进队列；不写的动作 = 播一遍。有 `loopRange` 的动作按内循环节拍对齐；无 `loopRange` 的闭环动作（`hum`/`sleep`）向下取整到「整遍」边界 |
| `idle.holdMinSec` / `holdMaxSec` | 6 / 14 | 待机轮换每次停留时长范围（随机） |
| `idle.weights` | 见上 | 加权轮盘：数字越大越容易抽到 |
| `schedule[]` | 6 条 | 时间表规则，见 4.2 |
| `progression[]` | 3 层 | 空闲推进层级，见 4.3 |
| `combos` | 10 个 | 动作组合，见 4.4 |
| `ceremony` | 见上 | `onStart` 启动问候、`onExit` 退出告别、`onWake` 醒来过渡、`exitMaxSec` 退出仪式硬超时（秒） |

### 4.2 schedule（时间表）

| 字段 | 说明 |
|---|---|
| `id` | 规则名（也是 `pet.behavior.json` 里记录「今日是否已触发」的键） |
| `from` / `to` | 时间窗口 `HH:MM`，支持跨午夜（如 `22:00`–`06:00`） |
| `everySec` | 窗口内两次触发的最小间隔（秒） |
| `chance` | 0~1 概率（每次到点掷骰） |
| `oncePerDay` | true = 每天最多一次 |
| `pick` | 要播的动作名、combo 名，或它们的数组（数组里随机选一个） |

默认 6 条：`morning`（07:00–09:00，每小时，0.8，combo `morning`）、`lunch`（12:00–12:30，`oncePerDay`，combo `lunch`）、
`afternoon`（14:00–17:00，每 90 分钟，0.6，`tea`/`yawn`/`hum`）、`evening`（18:00–20:00，每小时，0.7，`wave_video`）、
`night`（22:00–06:00，每小时，0.9，combo `sleepy`）、`hourly`（全天，每小时，0.4，`poses`/`curious`）。

### 4.3 progression（空闲推进）

| 字段 | 说明 |
|---|---|
| `afterSec` | 空闲达到多少秒后进入该层 |
| `pollSec` | 进入该层后每隔多少秒掷一次骰 |
| `chance` | 0~1 概率 |
| `pick` | 动作名 / combo 名 / 数组 |
| `pre` | 数组：触发前先播的过渡动作（如先 `stretch`） |
| `hold` | true = 触发后长驻：combo 最后一步一直留在内循环（`phase=sleep`），等用户操作叫醒；叫醒/打断时先播收尾段 |

逐层推进（不跳层）；用户任何操作（拖动/点击/悬停/命令）把空闲计时归零，回到第 0 层。
默认三层：30 秒自娱 → 2 分钟工作态（`pre: stretch`）→ 10 分钟犯困（`hold`，长驻睡觉）。

### 4.4 combos（动作组合）

| 字段 | 说明 |
|---|---|
| `steps` | 顺序播放的步骤：字符串 `"clip"` 或对象 `{"clip":"x","dur":秒,"gap":秒}`（`gap` 是播前停顿） |
| `pickOne` | true = 从 `steps` 里随机只播一个（`bye` 行礼/招手二选一） |
| `hold` | true = 播完停在最后动作（不回落待机） |

默认 10 个 combo：`morning`、`lunch`、`work`、`read`、`sleepy`、`hello`、`bye`、`tease`、`alert`、`stroll`。
CLI `queue a b c` 与 combo 共用同一套播放队列；但 **combo 是自动表演（不带 `loop` 语义）**，步骤都按时长/一遍播放，

**常驻（pin）**：`play <动作> pin` 锁住当前动作（`status` 的 `pin=<动作>`）；常驻期间任何非人工入队（`play`/`queue`/自动表演/AI 事件）丢弃，`behavior.json` 的 dwell/schedule/progression 全部无效；
解除靠命令（`pin off`/`unpin`/`idle`/`stop`）或人工操作（点击/拖动/悬停/双击/托盘），解除时先播收尾段。
能否常驻只取决于 animations.json：必须有 `loopRange` 且 `to < 帧数`（有收尾段）；不满足时 pin 标记被丢弃、动画照常播放。
队尾有 `loopRange` 的动作只在显式入队（CLI `queue`、托盘点动作）且队尾时保持循环，等下一次入队或 `idle`/`stop`。

### 4.5 其它规则

- **优先级**：用户命令 > 用户交互 > 仪式 > 时间表 > 空闲推进 > 待机轮换；高优先级一到立刻打断低优先级
- **manual lock**：手动 `play` 后 `phase=manual`，锁住全部自动行为，直到 `idle`/`stop` 或另一条 `play`
- **夜间静默**：22:00–06:00 自动屏蔽高调动动作（`joy`/`play`/`sprint`/`fast`/`run`/`trot`/`jump`/`jump2`/`spin`/`greet`/`startle`/`beckon`/`struggle`）
- **模型缺动作时跳过**：`behavior.json` 里的动作名在当前模型不存在时自动忽略，不会空播（所以同一份配置可给两个模型用）
- **状态持久化**：时间表命中记录写 `<exe 目录>/pet.behavior.json`，格式 `{"date":"YYYY-MM-DD","lastFired":{...}}`，跨天自动清零
- 解析失败或缺字段 → 用内置默认补齐并写 `run.log`，不会崩

---

## 5. 状态文件

| 文件 | 格式 | 说明 |
|---|---|---|
| `pet.size` | 纯数字文本 | 上次的显示高度（像素）；合法范围 120~1000；不存在时用 `displayHeight`（360） |
| `pet.topmost` | `1` / `0` | 上次的置顶开关；不存在时默认开 |
| `pet.behavior.json` | JSON | 自动表演当日已触发记录（`{"date":"YYYY-MM-DD","lastFired":{"lunch":1798...,"morning":...}}`）；跨天自动清零 |
| `run.log` | 文本 | 运行日志：启动参数、模型目录、`anim config`/`anim warn`、`model ...`、`reload`、退出流程、每 5 秒一行状态统计（帧数/内存/当前状态/缓存命中） |
| `crash.log` | 文本 | 启动阶段致命异常的堆栈（正常运行时不会出现） |

这些文件都可以随意删除，程序会按默认值重建。

---

## 6. 环境变量（调试与集成）

| 变量 | 作用 |
|---|---|
| `PET_NO_GREET=1` | 跳过启动问候（等价于命令行 `--no-greet`） |
| `PET_DIAG=1` | 诊断日志：自动行为切换、窗口守护决策、拖拽起止、内存安全阀耗时 |
| `PET_CACHE_MB` | 帧缓存预算 MB（优先于 `animations.json` 的 `cacheMB` 与默认 40） |
| `PET_SHOWCASE=1` | 自动连播模式：按 `showcase.order` 循环播全部动作（`showcase.cmd` 用） |
| `PET_DEMO=1` | 交互演示模式：每 2 秒自动播下一个动作（`demo.cmd` 用） |
| `PET_X` / `PET_Y` | 启动时的窗口位置（物理像素）；不设则贴主屏右下角 |
| `PET_PIPE` | CLI 命名管道名覆盖（默认 `NetorLeanYouCmd`）；多实例并行调试时避免抢管道 |
| `PET_INSTANCE` | 单实例名覆盖（默认 `NetorLeanYou`）；多实例并行调试时避免互斥 |

> `PET_SHOWCASE=1` 与 `PET_DEMO=1` 会跳过行为引擎（不做自动表演），用于验收/演示。

---

## 7. 启动参数

| 参数 | 说明 |
|---|---|
| `leanyou.exe` | 启动桌宠（模型由 `model.config.json` 决定） |
| `leanyou.exe <模型目录>` | 用指定目录的模型启动（优先级最高） |
| `--no-greet` | 跳过启动问候 |
| `--gpu` | GPU 渲染（默认软件渲染，内存更低；`--software` 显式指定软件渲染） |
| 命令词（`help`/`play`/`status`…） | 作为 CLI 客户端，把命令发给运行中的实例 |

---

## 8. 发布包与仓库的差别

| 项 | 仓库 | 发布包（`dist/`） |
|---|---|---|
| `model/LiteXia/clips/*.mp4` | 保留 51 段（约 68MB，源素材） | **排除**（运行时只用 `clips_webp/`） |
| `docs/` | 全部文档与技能包 | 只带本目录三份文档（`README.md`、`MODELS.md`、`CONFIG.md`）与 `model/README.md` |
| 文件体积 | — | `model/` 约 138MB（小薇 68.3MB + 小霞 约 70MB） |
