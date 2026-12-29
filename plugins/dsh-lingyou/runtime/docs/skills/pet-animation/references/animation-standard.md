# 桌宠动画标准表（数值速查）

本文件是 `pet-animation` 系列技能的**标准数值**。任何新模型/新动作照这张表做，就能直接进程序。

## 1. 画布与显示尺寸换算

画布（`pet.model.json` 的 `canvas`）决定比例，显示高度（`displayHeight`）决定窗口大小。

| 画布 | 显示高度 | 窗口 = 运行时帧尺寸 | 备注 |
|---|---|---|---|
| 834×1112 | 360 | **270×360** | 小霞 LiteXia 现用值 |
| 1360×2048 | 360 | 239×360 | 小薇 LiteWean 现用值（2:3） |
| 834×1112 | 480 | 360×480 | 想更锐时提高 displayHeight，帧要按同尺寸重出 |
| 1024×1024 | 360 | 360×360 | 方画布 |

公式：

```
窗口宽 = round(canvasW × displayHeight / canvasH)
窗口高 = displayHeight
人物目标高 = round(canvasH × placement.heightRatio)       # 默认 0.6667 → 741px（834×1112）
人物目标宽 ≈ canvasW × placement.widthRatio               # 默认 0.5
脚底基线 y = canvasH/2 + 人物目标高/2                      # 默认 556 + 370.5 ≈ 926
```

> 运行时帧尺寸必须 == 窗口尺寸（已预缩放），否则会被二次缩放 → 画面发糊。

## 2. 视频与切帧标准

| 项 | 标准值 | 来源/理由 |
|---|---|---|
| 视频分辨率 | 834×1112 | 与 canvas 一致 |
| 视频帧率 | 24 fps | 统一源帧率 |
| 视频时长 | 5 s（≈120 帧） | 动作完整 + 回位 |
| 机位 | 固定，不推拉摇镜 | 首帧 bbox 对齐的前提 |
| 人物占比 | 高 2/3、宽 1/2、居中、全身入画 | `placement` |
| 绿幕 | 纯 #00FF00，无渐变/阴影/地面 | `background` |
| 首尾 | 首帧 = 末帧 = 站姿 | 闭环 |
| 抠像 | chromakey 0x00FF00 / 0.20 / 0.05 + despill green mix 0.5 | `video_to_webp.py` |
| 缩放滤镜 | lanczos | 同上 |
| 运行时帧 | `clips_webp/<动作>/fNNN.webp`，270×360 | 预缩放，路径必须含 `clips_webp/` 或 `small/` |
| 编码 | libwebp quality 80，compression 4，yuva420p | 透明 + 体积 |
| 帧数 | 归一化帧数 − 1（去掉重复末帧） | 写 `expectCount` 用它 |
| 单动作体积 | 约 900~1300 KB / 100 帧（270×360） | 预算参考 |
| 缓存预算 | `cacheMB` 40~48 | 120 帧 ≈ 47 MB，太小会反复解码掉帧 |

## 3. 播放参数标准

| 参数 | 推荐值 | 说明 |
|---|---|---|
| `fps` | 24 | 源帧率 |
| `speed` | 1.2 | 有效帧率 = 24×1.2 = 28.8 fps；动作偏慢可单独调 1.3~1.4 |
| `playback` | 闭环素材 `loop`；非闭环不便重做时 `pingpong`；一次性 `once` | 不造倒放帧副本 |
| `transition.crossFadeSec` | 闭环素材 **0**；非闭环 0.25 | 闭环硬切，避免半透明叠影帧 |
| `fade.inSec` / `fade.outSec` | 循环动作 0；单程动作可 0.2 / 0.4 | 循环配 outSec 会每圈闪 |
| `loopRange` | 有「进入 + 驻留 + 收尾」三段的可驻留动作（如 `work`/`computer`/`sit`/`read`/`tea`/`sleep`/`listen`） | `{"from":38,"to":62,"mode":"pingpong"}`（`pingpong` 不要求内段闭环；`mode:loop` 要求内段首尾差 ≤3） |
| `durationSec` | 仅覆盖名义时长（轮换/口型/once 截止） | 不改帧时间轴 |
| `loopMode`（顶层） | 闭环素材模型 `"closed"` | 退出仪式不追加 pingpong |
| `cacheMB`（顶层） | 48 | 见上 |

时长公式（`speed` = 动作 speed × 会话倍率）：

```
普通 loop     : 时长 = 帧数 / (fps × speed)
pingpong      : 时长 = (2×帧数 − 2) / (fps × speed)
loopRange     : 时长 = (from + 循环段长度 + 收尾帧数) / (fps × speed)
                循环段长度: pingpong = 2×(to−from)−2 ; loop = to−from
durationSec>0 : 时长 = durationSec / speed
```

例：`bow` 112 帧、24fps、×1.2 → `112 / 28.8 = 3.89 s`。

## 4. 分组模板（6 组，托盘菜单用）

| id | 分组名 | 典型动作 |
|---|---|---|
| 1 | 待机·姿势 | `idle_video`、`poses`、`smile`、`think`、（小薇还有 `idle_front`/`idle_side`） |
| 2 | 说话·招呼 | `talk_video`、`talk_gesture`、`listen`、`wave_video`、`greet`、`bow`、`beckon`、`nod` |
| 3 | 行走·奔跑 | `walk_right`、`walk_left`、`walk_front`、`walk_back`、`trot`、`run`、`fast`、`sprint` |
| 4 | 跳跃·旋转 | `jump`、`jump2`、`spin` |
| 5 | 情绪·表情 | `joy`、`distress`、`sad`、`startle`、`struggle`、`shy`、`pout`、`playful`、`curious` |
| 6 | 生活·情境 | `sit`、`read`、`computer`、`work`、`tea`、`yawn`、`stretch`、`sleep`、`hum`、`play` |

动作不在任何分组也能 `play`，但会落到「其他动作」——交付前用 `anims groups` 确认没有遗漏。

## 5. 动作代码与描述模板（42 个，可直接复用）

> 描述句直接填进 `pet-animation-video` 的提示词模板「动作：<…>」。每个描述都自带「回位」，保证首尾同姿。

| code | label | 动作描述 |
|---|---|---|
| idle_video | 待机呼吸 | 自然站立待机，身体随呼吸轻轻起伏，偶尔眨眼，双手交叠在腹前 |
| talk_video | 说话 | 张口说话，嘴型自然开合，双手配合说话做小幅手势，表情生动 |
| talk_gesture | 说话手势 | 一边说话一边做手势，嘴型开合，随后放下手站好 |
| greet | 问候 | 双手交叠在胸前，微微欠身向镜头行礼问候，面带微笑 |
| bow | 行礼 | 双手在身前交叠，深深鞠躬行礼，然后完全起身站好 |
| beckon | 招财 | 双手在胸前做招财猫式上下招手，笑眯眯，随后放下手站好 |
| nod | 点头 | 轻轻点头两下，面带微笑，随后回正站好 |
| listen | 倾听 | 侧耳倾听，一只手抬到耳侧，轻轻点头，随后放下手站好 |
| wave_video | 招手 | 抬起一只手在脸侧左右摆动招手，微笑，随后放下手站好 |
| walk_right | 右走 | 侧身面向画面右侧原地行走，双腿交替迈步，裙摆随步伐摆动，随后转回正面站好 |
| walk_left | 左走 | 由 walk_right 用 `--flip` 镜像生成，不单独生成 |
| walk_front | 迎面走 | 原地正面行走，双腿交替迈步，裙摆随步伐摆动，随后停步站好 |
| walk_back | 背面走 | 转身背对镜头原地行走，展示背影，裙摆随步伐摆动，随后转身回正面站好 |
| trot | 小跑 | 原地轻快小跑，小步交替，裙摆轻摆 |
| run | 跑步 | 原地跑步，双臂屈肘摆动，裙摆随步伐摆动 |
| fast | 快跑 | 原地快速奔跑，身体前倾，双臂快速摆动，裙摆向后飘 |
| sprint | 疾跑 | 原地全力冲刺跑，身体大幅前倾，双臂用力摆动，裙摆飞扬 |
| jump | 跳跃 | 原地轻轻向上跳一下，裙摆随跳跃轻扬，落地站稳 |
| jump2 | 欢跳 | 原地开心地连续向上跳两下，双手举起欢呼 |
| spin | 旋转 | 原地缓缓旋转一周，裙摆随旋转扬起展开 |
| joy | 欢喜 | 开心地举起双手欢呼，笑逐颜开，随后放下双手站好 |
| distress | 苦恼 | 皱眉摇头，双手扶额，一脸苦恼，随后放下双手站好 |
| sad | 悲伤 | 低头垂肩，双手无力下垂，神情悲伤，随后恢复站姿 |
| startle | 受惊 | 突然受惊，身体向后一颤，双臂微抬，眼睛睁大，随后恢复站姿 |
| struggle | 挣扎 | 扭动身体挣扎，双臂左右摆动，表情吃力，随后恢复站姿 |
| shy | 害羞 | 害羞地低下头，双手捂住脸颊，脸颊泛红，随后放下手站好 |
| pout | 撅嘴 | 双手叉腰，撅嘴生气地扭头，随后恢复站姿 |
| playful | 顽皮 | 顽皮地眨一只眼，双手叉腰，歪头吐舌，随后恢复站姿 |
| curious | 好奇张望 | 好奇地左右张望，身体微微前倾，眼睛睁大，随后回正站好 |
| sit | 坐下 | 缓缓屈膝坐下，裙摆自然铺开，端正坐姿，随后重新站起 |
| read | 看书 | 双手捧书，低头安静阅读，轻轻翻页，随后合书站好 |
| computer | 玩电脑 | 坐着双手敲键盘，抬头看屏幕，随后站起回到站姿 |
| work | 工作 | 坐着伏案写字，手部书写动作，随后站起回到站姿 |
| tea | 喝茶 | 双手捧茶杯，低头轻啜一口茶，满足微笑，随后放下茶杯站好 |
| yawn | 打哈欠 | 抬手掩口打哈欠，轻轻伸头，随后放下手站好 |
| stretch | 伸懒腰 | 双臂向上伸展伸懒腰，轻轻打哈欠，随后放下手臂站好 |
| sleep | 打瞌睡 | 闭眼打瞌睡，头一点一点向下，随后惊醒回正站好 |
| hum | 哼歌 | 闭眼轻哼歌曲，身体左右轻摆，随后睁眼站好 |
| play | 抛球游戏 | 双手做向上抛球再接住的动作，开心地弹跳，随后站好 |
| poses | 切换站姿 | 原地更换站姿，重心左右交替，最后回到最初站姿 |
| smile | 温暖微笑 | 温柔微笑，轻轻歪头，双手交叠在腹前，随后回正站好 |
| think | 托腮思考 | 手托下巴，眼珠左右转动，头轻轻左右晃动，随后放下手站好 |

## 6. 配置片段样例（闭环素材模型）

```jsonc
{
  "version": 1,
  "model": "LiteXia",
  "loopMode": "closed",
  "cacheMB": 48,
  "defaults": {
    "fps": 24, "speed": 1.2, "playback": "loop", "pattern": "f*.webp",
    // 闭环素材：不要尾部透明过渡，切动作直接硬切
    "transition": { "crossFadeSec": 0 }
  },
  "groups": [{ "id": 1, "name": "待机·姿势", "clips": ["idle_video", "poses", "smile", "think"] }],
  "idle": { "clip": "idle_video" },
  "triggerCycle": ["talk_video", "wave_video", "walk_right", "idle"],
  "showcase": { "order": ["idle_video", "poses"], "holdSec": 4.0, "idleSec": 2.5 },
  "clips": {
    "bow": {
      "label": "行礼", "group": "说话·招呼",
      "frames": { "dir": "clips_webp/bow", "pattern": "f*.webp" },
      "source": { "video": "clips/bow.mp4" },
      "expectCount": 112, "fps": 24
    }
  }
}
```
