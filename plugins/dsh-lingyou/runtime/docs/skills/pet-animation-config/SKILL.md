---
name: pet-animation-config
description: Create a pet model skeleton and write animations.json - which actions exist, where frames live, per-action playback rate, loop range, playback mode, fade in/out, crossfade, move, mouth. Use when adding a new action or new model without touching code, when tweaking speed/loop/duration, or when a model must be registered and hot-loaded.
license: MIT
user-invocable: true
---

# 模型骨架 + 动画配置 (pet-animation-config)

一切播放参数都在 `model/<模型>/animations.json`。**加模型/加动作/调倍率只改 JSON，不改程序。**

## 1. 新建模型骨架

```powershell
python docs\skills\pet-animation-config\scripts\new_model.py model\MyPet --name MyPet --display-name 小名 `
  --canvas 834x1112 --display-height 360 --char-ratio 0.6667 --closed --cache-mb 48
```

产出：

```
model/MyPet/
├── pet.model.json   外观/身份（canvas / displayHeight / placement / background）
├── animations.json  骨架（6 个空分组 + 占位 idle_video）
├── behavior.json    复制仓库根 behavior.json
├── tray.ico         复用已有模型的托盘图标（可后换）
├── clips/           原始视频（可选）
└── clips_webp/      运行时帧
```

`--closed` 用于「动作首尾同图闭环」的素材（会写 `loopMode: "closed"` 且 `transition.crossFadeSec: 0`）。

## 2. 登记一个动作

```powershell
python docs\skills\pet-animation-config\scripts\add_clip.py model\MyPet bow `
  --label 行礼 --dir clips_webp/bow --expectCount 112 --group 说话·招呼
```

- 脚本按文本插入，**保留 animations.json 里的 `//` 注释与原排版**，写完自动重新解析校验，失败不落盘。
- 已存在的 code 必须加 `--replace` 才会覆盖。
- `--group` 会把动作加进对应分组（不存在时只提示，可手工建组）。
- 非序列动作（base + 部件图层）用 `--files small/base.webp`。

## 3. animations.json 字段速查

顶层：

| 字段 | 说明 |
|---|---|
| `version` | 1 |
| `model` | 模型 name（仅记录） |
| `cacheMB` | 帧缓存预算 MB（默认 40；整段 120 帧约 47MB，别太小否则反复解码掉帧） |
| `loopMode` | `"closed"` = 动作首尾同帧闭环（退出仪式不再额外 pingpong 往返） |
| `framesRoot` | 所有 `frames.dir` 的前缀根目录（相对模型目录） |
| `defaults` | 所有动作的默认值，动作条目只写差异 |
| `groups` | 托盘/菜单分组 `[{"id":1,"name":"待机·姿势","clips":[...]}]` |
| `idle` | `{"clip":"idle_video","variants":[{"clip":"poses"},...]}` |
| `triggerCycle` | 双击轮换顺序（`"idle"` 回待机） |
| `showcase` | `{"order":[...],"holdSec":4.0,"idleSec":2.5}` |
| `states` | （旧状态机，可省）`{"idle":{"clip":"...","next":"idle"}}` |
| `clips` | ★ 动作表 `{"<code>": {...}}`，键名 = CLI `play <code>` |

`defaults`：

| 字段 | 默认 | 说明 |
|---|---|---|
| `fps` | 24 | 基准帧率（`0` = 静态/物理帧） |
| `speed` | 1.2 | 倍率；**有效帧率 = fps × speed × 会话倍率** |
| `playback` | `"loop"` | `loop` / `pingpong` / `once` |
| `pattern` | `"f*.webp"` | 目录式帧的默认通配 |
| `fade` | `{"inSec":0,"outSec":0}` | 首/尾透明度过渡（秒） |
| `transition` | `{"crossFadeSec":0.25}` | 切到本动作时上一动作的最后帧淡出秒数 |
| `reverse` | false | 默认倒放 |

动作条目：

| 字段 | 缺省 | 说明 |
|---|---|---|
| `label` | code | 托盘/CLI 展示名 |
| `group` | — | 展示用分组名 |
| `frames` | 必填 | 见下「frames 三种写法」 |
| `fps` | defaults | 源帧率；`0` = 静态/物理 |
| `speed` | defaults | 该动作倍率（0.2~4.0） |
| `playback` | defaults | `loop` / `pingpong` / `once` |
| `loopRange` | — | 驻留段 `{"from":78,"to":115,"mode":"pingpong\|"loop"}`，from 含、to 不含；`[0,from)` 进入 → `[from,to)` 内循环 → 结束时补播 `[to,帧数)` 收尾段（`listen`/`work`/`computer`/`sit`/`read`/`tea`/`sleep` 用它；`from=0` 视为未配，`to=帧数` 无收尾段） |
| `durationSec` | 0 | 名义一遍时长（秒，除以 speed 前）；影响轮换/口型/once 截止，不改帧时间轴 |
| `fade` | defaults | `{"inSec":0.2,"outSec":0.4}` 该动作首/尾透明过渡 |
| `transition` | defaults | `{"crossFadeSec":0.25}` |
| `move` | — | `{"dir":1,"speedPxPerSec":70,"edgeTurn":true}` 走路位移 |
| `mouth` | — | `{"files":[...],"fps":7,"x":640,"y":440,"z":21}` 口型图层 |
| `physics` | false | 启用物理层 |
| `oneWay` | false | 单程动作（末帧没回到起始姿态）：退出仪式自动 pingpong 补偿 |
| `once` | false | 默认按一遍播 |
| `preload` | false | 启动即预载常驻 |
| `hidden` | false | 不出现在托盘/`list` |
| `roles` | — | 逻辑角色别名（behavior 按角色引用） |
| `expectCount` | 0 | 断言帧数，不符 `anims check` 报警告 |
| `source` | — | 仅说明源视频 `{"video":"clips/bow.mp4"}` |

### frames 三种写法

```jsonc
"frames": "clips_webp/bow"                                   // ① 目录字符串（推荐）
"frames": { "dir": "clips_webp/bow", "pattern": "f*.webp",   // ② 对象：可切片/倒放
            "from": 0, "count": 0, "expectCount": 112, "reverse": false }
"frames": { "files": ["small/base.webp"] }                   // ② 显式文件列表
"frames": ["small/base.webp"]                                // ③ 显式数组（单帧 mp4 自动映射到 clips_webp/<code>）
```

## 4. 播放语义公式（写配置时核对时长）

- 有效帧率 = `fps × speed × 会话倍率`
- 一遍时长：普通 `帧数 ÷ (fps×speed)`；`pingpong` `(2N−2) ÷ (fps×speed)`；`loopRange` `(from + 循环段长度 + 收尾帧数) ÷ (fps×speed)`，其中 `pingpong` 段 `= 2(to−from)−2`、`loop` 段 `= to−from`、收尾帧数 `= 帧数 − to`
- `fade.inSec` 进入前 N 秒 alpha 0→1；`fade.outSec` 结束前 N 秒 alpha 1→0（真实秒）
- `transition.crossFadeSec`：切到本动作时上一动作最后帧淡出 N 秒

## 5. 三条最容易搞错的搭配

| 素材类型 | playback | transition.crossFadeSec | fade.outSec |
|---|---|---|---|
| 首尾同图闭环（小霞全系） | `loop` | **0**（硬切，不要叠影） | 0 |
| 首尾不同图（小薇部分） | `pingpong` 或 `loop` + 0.25 | 0.25 | 循环动作**不要** |
| 单程一次性（`bow`/`greet`） | `once` 或 `oneWay: true` | 0.25 | 可配 0.2~0.4 |

校验会警告：`loopRange.to <= from`、`to`/`from` 超帧数、`speed` 越界、循环动作配了 `fade.outSec`、`groups`/`idle`/`showcase` 引用了不存在的动作；`mode=loop` 的内循环段首尾不闭环也会警告。

## 6. 生效与查询（不用重启）

```
leanyou.exe reload            # 热重载 animations.json 与帧目录
leanyou.exe anims             # 全部动作总览
leanyou.exe anims <code>      # 单动作完整生效参数
leanyou.exe anims groups      # 按分组列出
leanyou.exe anims check       # 配置 + 帧目录校验（0 警告才算通过）
leanyou.exe speed [x|reset]   # 会话倍率（不写盘）
leanyou.exe play <code> once  # 试播
```

托盘右键「更改模型」或 `leanyou.exe model <名>` 可切到新模型（写 `model.config.json` 并热加载）。

## 参考

- `docs/skills/pet-animation/references/ANIMATION_CONFIG.md` — 字段权威文档
- `docs/skills/pet-animation/references/MODEL_CONFIG.md` — 模型目录与切换
- `scripts/new_model.py`、`scripts/add_clip.py`
