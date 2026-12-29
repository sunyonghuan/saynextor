---
name: pet-animation
description: Desktop pet (Netor.LeanYou / LiteWean / LiteXia) animation production pipeline entry. Use when creating a new pet model from scratch, adding actions, generating action videos with AI, cutting keyframes, normalizing/closing loops, converting to transparent WebP, or writing animations.json. Routes to four sub-skills - pet-animation-video, pet-animation-frames, pet-animation-config, pet-animation-pipeline.
license: MIT
user-invocable: true
---

# 桌宠动画开发总流程 (pet-animation)

一条完整链路：**角色定稿 → 动作视频 → 归一化闭环 → 切帧 WebP → 模型骨架 → animations.json → 验收 → 热加载**。
只改 JSON 不改代码；加模型 / 加动作 / 调倍率 / 改循环区间都走配置。

## Routing Table

| 你要做的事 | 技能 | 关键产物 |
|---|---|---|
| 生成动作视频（提示词、尺寸、人物占比、绿幕、首尾闭环） | `pet-animation-video` | `clips/<动作>.mp4` 原始视频 |
| **首尾闭环闸门检查（生成后必跑，FAIL 就重生成）** | `pet-animation-video` | `check_loop_closure.py` 退出码 0（首帧/末帧都是待机站姿 + ratio ≤ 2） |
| 抠像、居中脚底对齐、首尾闭环、切帧转透明 WebP | `pet-animation-frames` | `clips_webp/<动作>/fNNN.webp` |
| 建新模型目录（pet.model.json / 目录结构 / 托盘图标） | `pet-animation-config` → `new_model.py` | `model/<模型>/` |
| 写/改 animations.json（动作表、分组、倍率、内循环、淡入淡出） | `pet-animation-config` | `animations.json` |
| 端到端检查、CLI 验证、发布 | `pet-animation-pipeline` | `check_animation_assets.py` 0 错误 |

## 流水线（按顺序，每步可单独重跑）

```
① 角色定稿图 (834x1112, 绿幕 #00FF00，全身，高 2/3)
        │  pet-animation-video
        ▼
② clips/<动作>.mp4            720x960 / 24fps / 6s / 纯绿幕 / 首尾同为待机站姿
        │  ★ check_loop_closure.py --ref <待机定稿图>（first_ref/last_ref ≤ 22 且 ratio ≤ 2 才放行；不过 → 回 ② 重生成）
        │  pet-animation-frames: normalize_clip.py
        ▼
③ 归一化 mp4                  绿幕去掉边缘残余 / 人物居中 / 脚底基线 / 首尾同帧闭环 / 无音轨
        │  pet-animation-frames: video_to_webp.py
        ▼
④ clips_webp/<动作>/fNNN.webp 270x360 透明 WebP（= displayHeight 下的窗口尺寸）
        │  pet-animation-config: add_clip.py
        ▼
⑤ animations.json             动作条目 + groups + idle + showcase
        │  pet-animation-pipeline: check_animation_assets.py
        ▼
⑥ leanyou.exe reload / anims check / anims <code> / play <code> once
```

## 一句话标准（照抄就能对齐）

| 项 | 标准值 | 理由 |
|---|---|---|
| 视频源尺寸 | **720×960**（3:4，720p 档） | 运行时帧只有 270×360，720p 已 2.6 倍余量；不追 1080p |
| 视频/归一化画布 | 834×1112（3:4） | 归一化输出画布，与 `pet.model.json` 的 `canvas` 一致 |
| 人物高度占比 | 2/3（≈741px） | `placement.heightRatio = 0.6667` |
| 人物宽度占比 | ≈1/2 | `widthRatio = 0.5`，居中 |
| 脚底基线 | y = 556 + 370.5 ≈ 926 | 人物垂直居中 |
| 视频帧率 / 时长 | 24fps / 5s（≈120 帧） | 270×360 窗口下 24fps 够了（15 会卡、30 无增益）；源 30fps 由 `--fps 24` 降帧 |
| 绿幕 | 纯 `#00FF00`，无渐变/阴影/地面 | 抠像阈值写死在管线里 |
| 首尾 | 首帧 = 末帧 = **同一个待机站姿**（角色定稿图站姿） | 硬门槛：`check_loop_closure.py --ref` 的 `first_ref ≤ 22`、`last_ref ≤ 22`、`ratio ≤ 2`；不过就重生成（第 1 层反复 FAIL 才用 normalize 兜底，`ret_diff ≤ 14`） |
| 运行时帧尺寸 | 270×360（displayHeight 360 × 3:4） | 与窗口同尺寸，**不允许再缩放**（会发糊） |
| 帧目录 | `clips_webp/<动作>/fNNN.webp` | 路径含 `clips_webp/` 或 `small/` 才算「已预缩放」 |
| WebP | `libwebp` quality 80、`yuva420p`、lanczos | 透明 + 体积平衡 |

## 最小可用命令序列（新增一个动作）

```powershell
# 0) 首尾闭环闸门（--ref 传待机定稿图；first_ref/last_ref≤22 且 ratio≤2，不通过就重生成）
python docs\skills\pet-animation-video\scripts\check_loop_closure.py raw\bow.mp4 --ref <定稿图>
# 1) 归一化 + 闭环（源 mp4 -> 归一化 mp4）
python docs\skills\pet-animation-frames\scripts\normalize_clip.py raw\bow.mp4 model\LiteXia\clips\bow.mp4 --stats bow.json
# 2) 转透明 WebP 帧
python docs\skills\pet-animation-frames\scripts\video_to_webp.py model\LiteXia\clips\bow.mp4 model\LiteXia\clips_webp\bow --width 270 --height 360
# 3) 登记进 animations.json（自动计数 expectCount、加入分组）
python docs\skills\pet-animation-config\scripts\add_clip.py model\LiteXia bow --label 行礼 --dir clips_webp/bow --expectCount 112 --group 说话·招呼
# 4) 校验 + 热加载
python docs\skills\pet-animation-pipeline\scripts\check_animation_assets.py model\LiteXia
leanyou.exe reload ; leanyou.exe anims check ; leanyou.exe anims bow ; leanyou.exe play bow once
```

## 新建一个模型（6 步）

```powershell
python docs\skills\pet-animation-config\scripts\new_model.py model\MyPet --name MyPet --display-name 小名 --closed
# 逐动作：给视频 -> normalize -> webp -> add_clip（可循环）
python docs\skills\pet-animation-pipeline\scripts\check_animation_assets.py model\MyPet
leanyou.exe model MyPet        # 或托盘右键「更改模型」；写 model.config.json 并热加载
```

## 目录约定（仓库内）

```
model/<模型>/
├── pet.model.json        外观/身份：name、displayName、canvas、displayHeight、placement、base/blink/breath/sway/layers
├── animations.json       ★ 动作清单与播放参数（本技能的核心产物）
├── behavior.json         行为调度（自动表演；复制仓库根 behavior.json 即可）
├── tray.ico              托盘图标
├── clips/<动作>.mp4      原始/归一化动作视频（仅素材，发布包会排除）
└── clips_webp/<动作>/fNNN.webp   ★ 运行时帧
docs/skills/pet-animation-*/scripts/  本技能带的通用脚本
docs/skills/pet-animation/references/ANIMATION_CONFIG.md               animations.json 字段权威文档
docs/skills/pet-animation/references/MODEL_CONFIG.md                   模型切换与目录说明
```

## 不可违反的硬约束

0. **首尾必须都是同一个待机站姿**：每个动作生成后先过 `check_loop_closure.py --ref <待机定稿图>`（`first_ref ≤ 22` 且 `last_ref ≤ 22` 且 `ratio ≤ 2`），不过就重生成；首尾不是待机站姿的动作在桌宠里切不到下一个动作（会跳帧）。
1. **帧目录名决定是否二次缩放**：路径里含 `/clips_webp/` 或 `/small/` 才被识别为预缩放；放到别的目录会被按 `displayHeight/canvasH` 再缩小一次 → 画面发糊。
2. **帧尺寸必须等于窗口尺寸**（`round(canvasW × displayHeight / canvasH)` × `displayHeight`，如 270×360）。不一致就是 bug。
3. **循环动作首末帧必须同图**（`loop_diff < 1.5`）；不闭环就改 `playback: "pingpong"` 或在归一化时闭环。
4. **闭环素材不要配尾部淡出**：`defaults.transition.crossFadeSec = 0`（否则切动作会出半透明叠影帧）。非闭环素材保留默认 0.25s。
5. **`fade.outSec` 不要给循环动作**（每圈闪一次）；只有 once / oneWay 动作才配。
6. **不造倒放帧副本**：往返用 `playback: "pingpong"`，磁盘只存一份帧。
7. 视频只是素材；运行时只有 WebP/PNG 解码器。发布包排除 `*.mp4`。

## 验收门槛（脚本自动查）

`check_animation_assets.py <模型目录>` 全部满足才交付：

- 动作数 = `animations.json` 的 `clips` 条数，0 错误
- 每个动作：帧数 == `expectCount`、帧尺寸 == 窗口尺寸
- 人物像素占比 10%~60%（实测 0.17 左右 = 正常）；残留绿像素 < 0.5%
- 循环动作 `loop_diff ≤ 1.5`
- `groups` / `idle` / `triggerCycle` / `showcase` 引用的动作全部存在

## 脚本清单（都在 docs/skills/*/scripts/）

| 脚本 | 位置 | 作用 |
|---|---|---|
| `check_loop_closure.py` | pet-animation-video/scripts | 首尾闭环闸门（first_ref/last_ref ≤ 22、ratio ≤ 2；FAIL 就重生成） |
| `normalize_clip.py` | pet-animation-frames/scripts | 归一化 + 闭环（绿幕抠像 → 居中脚底对齐 → 首尾同帧） |
| `video_to_webp.py` | pet-animation-frames/scripts | mp4 → 透明 WebP 帧序列（270×360，libwebp yuva420p） |
| `new_model.py` | pet-animation-config/scripts | 新建模型骨架（pet.model.json / animations.json / behavior.json / 目录） |
| `add_clip.py` | pet-animation-config/scripts | 往 animations.json 登记/覆盖动作（保留注释） |
| `build_clip.py` | pet-animation-pipeline/scripts | 一条命令：归一化 → 切帧 → 登记 → 校验 |
| `check_animation_assets.py` | pet-animation-pipeline/scripts | 素材/配置一致性验收（帧数、尺寸、绿边、闭环、引用完整性） |

依赖：Python 3.10+、`pillow`、`numpy`、`ffmpeg`（在 PATH 或 `FFMPEG` 环境变量指向可执行文件）。

## 参考

- `docs/skills/pet-animation/references/ANIMATION_CONFIG.md` — animations.json 字段表、播放语义公式、校验规则
- `docs/skills/pet-animation/references/MODEL_CONFIG.md` — 模型切换、目录、发布
- `docs/记录/CHARACTER_BIBLE.md` — 角色锁定描述与一致性规则（本项目角色）
- 子技能：`pet-animation-video`、`pet-animation-frames`、`pet-animation-config`、`pet-animation-pipeline`
