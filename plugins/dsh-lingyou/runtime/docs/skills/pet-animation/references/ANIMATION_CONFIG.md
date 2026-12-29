# 动画配置（animations.json）

每个模型一个 `animations.json`：**有哪些动作、每个动作怎么放**，全部写在配置里。
加模型 / 加动作 / 调倍率 / 改循环区间 = 改 JSON，不用改代码、不用重编译。

- 位置：`model/<模型>/animations.json`（缺省；模型目录没有这个文件时，程序回退读 `pet.model.json` 里的旧 `clips` 字段，兼容旧模型）
- 路径覆盖：`pet.model.json` 里加 `"animations": "animations.json"` 可指定别的文件（相对模型目录或绝对路径）
- 解析：`src/Netor.LeanYou/AnimConfig.cs`；加载：`src/Netor.LeanYou/Clips.cs` 的 `ClipSystem.Load`
- 现有样例：`model/LiteXia/animations.json`（42 个动作）、`model/LiteWean/animations.json`（46 个动作）

> 从零做一个模型 / 加一个动作的**标准流程与脚本**见技能 \docs/skills/pet-animation/SKILL.md\（视频标准 → 归一化切帧 → 建模型 → 写配置 → 验收）。

## 顶层字段

| 字段 | 类型 | 默认 | 说明 |
|---|---|---|---|
| `version` | int | 1 | 配置版本（当前只有 1） |
| `model` | string | — | 对应 `pet.model.json` 的 `name`（仅记录） |
| `framesRoot` | string | `""` | 所有 `frames.dir` 的前缀根目录（相对模型目录） |
| `cacheMB` | number | 40 | 帧缓存预算 MB（`PET_CACHE_MB` 环境变量仍优先） |
| `loopMode` | string | `""` | `"closed"` = 动作首尾同帧、本身闭环（退出仪式不再额外 pingpong） |
| `defaults` | object | 见下 | 所有动作的默认参数，动作条目只写差异 |
| `groups` | array | — | 托盘/菜单分组：`[{"id":1,"name":"待机·姿势","clips":["idle_video",...]}]` |
| `idle` | object | — | `{"clip":"idle_video","variants":["poses","smile"]}` 待机与待机变体 |
| `triggerCycle` | array | — | 双击轮换顺序（`"idle"` 回待机；`"walk_right"`/`"walk_left"` 按屏幕位置选） |
| `showcase` | object | — | `{"order":[...],"holdSec":4.0,"idleSec":2.5}` 自动演示顺序（也兼容纯数组） |
| `states` | object | — | 旧 v2 状态机：`{"idle":{"clip":"...","next":"idle","durationSec":0}}` |
| `clips` | object | 必填 | 动作表：`{"<动作代码>": {...}}`，键名即 CLI 的 `play <代码>` |

### defaults

| 字段 | 默认 | 说明 |
|---|---|---|
| `fps` | 24 | 基准帧率（`0`=静态/物理帧） |
| `speed` | 1.2 | 倍率（有效帧率 = `fps × speed`） |
| `playback` | `"loop"` | `loop` 整体循环 / `pingpong` 往返 / `once` 只播一遍 |
| `pattern` | `"f*.webp"` | 目录式 `frames` 的默认文件名通配 |
| `fade` | `{"inSec":0,"outSec":0}` | 首/尾透明过渡（秒） |
| `transition` | `{"crossFadeSec":0.25}` | 与上一个动作切换时的交叉淡入（秒） |
| `reverse` | false | 默认是否倒放 |

## 动作条目 `clips.<code>`

| 字段 | 缺省 | 说明 |
|---|---|---|
| `label` | code | 托盘/CLI 展示名 |
| `group` | — | 所属分组（展示用；托盘分组以顶层 `groups` 为准） |
| `frames` | 必填 | 帧来源，见下 |
| `fps` | `defaults.fps` | 源帧率；0 = 静态/物理帧 |
| `speed` | `defaults.speed` | **该动作的倍率**（1.2 / 1.3 …），范围 0.2~4.0 |
| `playback` | `defaults.playback` | `loop` / `pingpong` / `once` |
| `loopRange` | — | **驻留段**（三段式）：`{"from":78,"to":115,"mode":"pingpong"\|"loop"}`，`from` 含、`to` 不含。`[0,from)` 进入 → `[from,to)` 内循环 → 步骤结束时补播 `[to,帧数)` 收尾段再切。`from=0` 视为未配；`to=帧数` = 无收尾段。`listen`/`work`/`computer`/`sit`/`read`/`tea`/`sleep` 用它 |
| `durationSec` | 0 | 名义一遍时长（秒，除以 speed 前）；只影响轮换/口型/once 截止，不改帧时间轴 |
| `fade` | `defaults.fade` | `{"inSec":0.2,"outSec":0.4}` 该动作自己的首/尾透明度过渡（“结尾要不要淡出”写这里）。循环动作配 `outSec` 会每圈闪一次，校验会警告 |
| `transition` | `defaults.transition` | `{"crossFadeSec":0.25}` 切到本动作时的交叉淡入；闭环素材模型（小霞）在 defaults 设 0 = 不要尾部透明过渡 |
| `move` | — | `{"dir":1,"speedPxPerSec":70,"edgeTurn":true}` 走路位移与到边换向 |
| `mouth` | — | `{"files":[...],"fps":7,"x":640,"y":440,"z":21}` 口型图层（小薇 `talk`） |
| `physics` | false | 启用物理层（`idle_front`/`talk`） |
| `oneWay` | false | 单程动作（末帧没回到起始姿态）：退出仪式自动 pingpong 补偿。旧代码里硬编码的 bow/greet 已迁为 `oneWay: true` |
| `once` | false | 默认按“一遍”处理（`play <代码>` 不带 once 也只播一遍） |
| `preload` | false | 启动即预载（常驻）；`idle_video` 等 |
| `hidden` | false | 不出现在托盘/`list`（内部动作用） |
| `roles` | — | 逻辑角色别名（预留给 `behavior.json` 按角色引用） |
| `expectCount` | 0 | 断言帧数；实际帧数不符时在 `anims check` 报警告 |
| `source` | — | 仅说明：`{"video":"clips/bow.mp4"}` 源素材（不参与播放） |
| `note` | — | 备注 |

### frames 三种写法

```jsonc
// ① 目录字符串（推荐）：按 defaults.pattern / pattern 取文件，自然排序（f2 < f10）
"frames": "clips_webp/listen"

// ② 对象：目录/文件/切片/倒放
"frames": { "dir": "clips_webp/listen", "pattern": "f*.webp",
             "from": 0, "count": 0, "expectCount": 118, "reverse": false }
// 或显式文件列表
"frames": { "files": ["small/base.webp", "small/parts/mouth_1.webp"] }

// ③ 显式文件数组（旧写法；单帧 .mp4 会自动映射到 clips_webp/<code>）
"frames": ["small/base.webp"]
```

## 播放语义

- 有效帧率 = `fps × speed × 会话倍率`；会话倍率由 CLI `speed <x>` 设置（不写盘，`speed reset` 还原）。
- 一遍时长：
  - 普通：`帧数 ÷ (fps × speed)`
  - `pingpong`：`(2×帧数 − 2) ÷ (fps × speed)`
  - `loopRange`（播一遍）：`(from + 循环段长度 + 收尾帧数) ÷ (fps × speed)`，循环段长度 `pingpong=(2×(to−from)−2)`、`loop=(to−from)`，收尾帧数 `= 帧数 − to`
  - `durationSec > 0`：名义时长 `durationSec ÷ speed`
- `fade.inSec`：进入动作的前 N 秒 alpha 0→1；`fade.outSec`：结束前 N 秒 alpha 1→0（真实秒）。
- `transition.crossFadeSec`：切到本动作时，上一个动作的最后帧淡出 N 秒（默认 0.25s）。
- 动作本身已经是闭环素材（首尾同一站姿）的模型（如小霞 LiteXia）把 `defaults.transition.crossFadeSec` 设为 `0`：切动作直接硬切，不做尾部淡出/半透明叠影。
- `loopRange` 三段式：`[0,from)` 进入 → `[from,to)` 内循环 → `[to,帧数)` 收尾；步骤到点或被打断时**先播完收尾段再切换**（不硬切），收尾点按内循环节拍对齐（不跳帧、不少圈）
- 手动 `play <动作>`（不带 `once`）与 `hold` 长驻：一直留在内循环，等下一次打断；`dwell`（behavior.json）决定驻留时长（总时长含收尾段）

## 校验（`leanyou.exe anims check`）

启动时也会把警告写进 `run.log`（`anim warn: ...`），不阻塞启动。检查项：

- `frames` 缺失 / 帧目录不存在 / 无可用帧 → 该动作被跳过
- 帧数与 `expectCount` 不符
- `fps < 0`；`speed` 不在 0.2~4.0；`loopRange.to <= from`；`loopRange.to`/`loopRange.from` 超帧数；`mode`/`playback` 枚举值不对
- `groups` / `triggerCycle` / `idle` / `showcase` / `states` 引用了不存在的动作
- 循环动作配了 `fade.outSec`

## CLI

```
leanyou.exe anims            # 全部动作总览（来源文件 / 默认参数 / 每个动作一行：帧数、倍率、播放方式、内循环、preload 等）
leanyou.exe anims <code>     # 单个动作的完整生效参数
leanyou.exe anims groups     # 按分组列出（带帧数/倍率）
leanyou.exe anims check      # 校验配置与帧目录
leanyou.exe speed [x]        # 查看/设置会话倍率（reset 还原）
leanyou.exe reload           # 热重载 animations.json 与帧目录（不重启）
```

## 新增一个动作（不用改代码）

1. 把帧放进 `model/<模型>/clips_webp/<动作名>/f000.webp…`（或任意目录）
2. 在 `model/<模型>/animations.json` 的 `clips` 里加一项：

```jsonc
"my_action": { "label": "我的动作",
               "frames": { "dir": "clips_webp/my_action", "pattern": "f*.webp", "expectCount": 100 },
               "fps": 24, "speed": 1.2, "playback": "loop" }
```

3. 把它加进 `groups` 的某个分组（不加也能 `play`，会归到「其他动作」）
4. `leanyou.exe reload`（或重启），`anims check` 确认 0 警告

## 新增一个模型（不用改代码）

1. 建 `model/<新模型>/`，放 `pet.model.json`（外观：canvas/displayHeight/base/blink/…）、`animations.json`、`tray.ico`、帧目录
2. `model.config.json` 的 `models` 里登记（可选；不登记也会被 `model/` 目录扫描发现）
3. 托盘右键「更改模型」或 `leanyou.exe model <模型名>` 切换（写 `model.config.json` 并热加载）

## 旧格式兼容（legacy）

模型目录没有 `animations.json` 时，程序读 `pet.model.json` 的 `clips` / `groups` / `states` /
`triggerCycle` / `idleClip` / `idleVariants` / `showcase` / `cacheMB`，倍率用旧全局值 1.2，
`bow`/`greet` 仍按旧内置名当作单程动作。`anims` 会标注“来源: pet.model.json(legacy)”。
两个现有模型都已迁到 `animations.json`（`tools/migrate_anim_config.py` 由旧字段等价生成）。
