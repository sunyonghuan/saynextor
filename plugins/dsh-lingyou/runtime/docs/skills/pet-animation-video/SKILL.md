---
name: pet-animation-video
description: Generate desktop pet action videos with AI (text-to-video / image-to-video) to a strict standard - fixed camera, pure green screen #00FF00, full body at 2/3 height ratio, 834x1112, 24fps, 5s, loop-closed first/last pose. Use when a pet needs a new action video, when video prompts / sizes / character proportion must be standardized, or when an existing clip has background non-uniformity / camera drift / open loop.
license: MIT
user-invocable: true
---

# 动作视频生成标准 (pet-animation-video)

目标：一次生成就能直接进管线的**绿幕闭环动作视频**。不合格的视频后面无法补救，所以标准写在提示词里。

## 1. 视频硬标准

| 项 | 值 | 说明 |
|---|---|---|
| 分辨率 | **720×960**（3:4 竖屏，720p 档） | 运行时帧只有 270×360，720p 源已足够（2.6 倍余量）；不要用 480p（会糊）也不要追 1080p/2K（白花钱）。注意：部分模型（seedance 2.0 mini）会用参考图尺寸输出，实测 `--size 720x960` 仍返回 834x1112，此时把参考图先缩到 720x960 再当 `--image` |
| 帧率 | **24fps**（源 30fps 也行，自动降帧） | 270×360 窗口下 24fps 已顺滑；15fps 会有可见卡顿（摇尾巴/转身最明显），30fps 在 270px 上无增益只涨体积。管线 `normalize_clip.py --fps 24` 会把源重采样到 24fps |
| 时长 | 5s（≈120 帧） | 太短动作做不完，太长要裁 |
| 机位 | **固定机位**，不推拉不摇镜不缩放 | 相机一动，人物尺寸/位置每帧都变，无法用首帧 bbox 对齐 |
| 构图 | 人物**从头到脚完整入画**，居中，高度约 **2/3**，宽度约 **1/2** | 对应 `placement.heightRatio=0.6667` / `widthRatio=0.5` |
| 背景 | **纯绿幕 #00FF00**，均匀无渐变、无阴影、无地面、无任何景物 | 抠像阈值假定纯绿 |
| 首尾 | **第一帧 = 最后一帧 = 待机站姿（角色定稿图的站姿）** | 桌宠里一个动作播完要能无缝接下一个动作/待机：首尾都必须是同一个待机姿势。**这是硬门槛，不是建议**——生成后必须跑 `check_loop_closure.py`，FAIL 就重生成 |
| 动作位置 | 动作在视频中段完成，结束后完全回到站姿 | 给归一化留出回位帧 |
| 禁止 | 文字、水印、光效、额外道具、镜头抖动、配乐（无音轨） | |

## 2. 提示词模板（照抄，只换「动作」一句）

```
固定机位，镜头完全静止不推拉不摇镜。2D动漫风格<角色描述>正面站立在画面正中央，全身从头到脚完整入画，
人物高度约占画面2/3、宽度约占1/2，位置固定不移动。背景为均匀纯绿色绿幕，无渐变无阴影无地面无任何景物。
动作：<动作描述>。
循环要求（必须严格遵守）：第一帧是双手交叠腹前的自然站立姿势；动作在视频中间完成；
动作结束后人物必须完全回到与第一帧一模一样的自然站立姿势，最后一帧与第一帧完全相同，首尾无缝衔接、可循环播放。
除动作外，发型、头饰、服装、神态保持不变；画面中不出现任何文字、水印、光效或额外物品。
```

**参考图**：必须给角色定稿图（`--image/--reference_images`），不要纯文生视频，否则跨动作的服装/头饰会漂移。

### 动作描述写法（每条都要「回位」）
- 结构：`<起手>` → `<主体动作>` → `随后完全起身/放下手/回到站姿`
- 例：`双手在身前交叠，深深鞠躬行礼，然后完全起身站好`
- 例：`原地缓缓旋转一周，裙摆随旋转扬起展开`（结尾由「回位」要求兜住）
- 镜像动作只生成一个方向（如 `walk_right`），另一个方向交给 `normalize_clip.py --flip` 翻转，不要单独生成 `walk_left`。

## 2.5 首尾闭环闸门（硬门槛，生成后立刻跑）

AI 视频**只保证第一帧是参考图**，不保证最后一帧回到第一帧。桌宠里一个动画播完要能无缝接下一个动画/回待机，
所以「第一帧 = 最后一帧 = 待机站姿」是**每一个动作**的硬门槛（不是只有循环动才要）。
实测：seedance 生成 6 秒 / 先静止 1 秒 → 动作 → 结尾静止的写法，**首尾仍不闭环**（ratio 3.6~6.2）；纯靠提示词不行，必须机器判定。

```powershell
python docs\skills\pet-animation-video\scripts\check_loop_closure.py raw\idle.mp4 --ref <角色定稿站姿图_720> --save-frames raw\_check_idle
```

判定（**只比人物像素**：绿幕背景常被模型重新打光，整幅比差会被背景吃掉）：

| 指标 | 阈值 | 含义 |
|---|---|---|
| `first_ref`（必须传 `--ref` 待机定稿图） | **≤ 22** | **首帧就是待机站姿**（角色定稿图的那一个姿势） |
| `last_ref` | **≤ 22** | **末帧也是同一个待机站姿**——这条最容易漏！只验「首尾自己相等」（`ratio`）会把整段侧身/背身的视频判成 OK，但它一样接不上待机 |
| `ratio = seam / step` | **≤ 2.0** | `seam`=首帧与末帧的**人物像素**平均绝对差；`step`=相邻帧人物像素平均绝对差。≤2 表示首尾差不超过正常一帧的变化 |
| `area_drift` | 参考值 | 人物面积波动％；>35% 说明人物忽大忽小（推拉镜头/走远），要查 |
| 目检 | —— | `--save-frames` 存 first.png / last.png 并排看 |

**三条缺一不可**：`first_ref` 过 + `last_ref` 过 + `ratio` 过。桌宠里所有动作共用同一个待机站姿，
所以在 A 动作末帧和 B 动作首帧之间要能直接硬切（`loopMode=closed` + `crossFadeSec=0`），
**首尾只要不是那一个待机姿势，切过去就会跳**。

典型坑（本次实测）：

| 现象 | 原因 | 处理 |
|---|---|---|
| `ratio=0.11` 但 `first_ref=95.5` | 视频整段是侧身/背身（参考图本身不是待机站姿） | 以**待机正面定稿图**为参考生成；动作中途转身可以，首尾必须回到正面待机 |
| `first_ref=16.8` 过、`last_ref=26.1` FAIL | 末帧还在转身/尾巴没回位 | 重生成或走第 2 层 normalize 闭环（`ret_diff ≤ 14`） |

两层处理：

1. **源视频必须自己闭环**（首选）：`ratio ≤ 2.0` 才进下游。FAIL 就重生成——把动作收在 1s~4s、前后各留 1s 静止，
   并写「第0-1秒完全静止保持参考图姿势；第4秒到结尾完全回到参考图姿势并静止，最后一帧与第一帧完全一致」。
   实测这样写之后：walk 1.46、tail_wag 0.93 直接过；正面 idle 仍 3.6~6.2（正面动作幅度小，模型更难回位）→ 走第 2 层。
2. **normalize 的闭环兜底**（仅当源视频 PASS 但末端没完全回到首帧，或第 1 层反复 FAIL 时）：
   `normalize_clip.py` 的闭环 = 裁到最近的回位帧 + 末尾 5~7 帧 smoothstep 渐变回起点（`ret_diff` 越小越自然，`<=14` 为可接受）。
   实测：正面 idle 源 ratio 6.15 → normalize 后 0.47（seam 1.72）、tail_wag 0.93→0.13、walk 1.46→0.11。
   **不允许拿它掩盖首尾差过大的源**（ratio > 6 的源它会扣掉一大段动作，或接出可见跳帧）。

## 3. 生成调用

**首选：Ark 首尾帧（首帧 = 末帧 = 待机定稿图）**

```powershell
python docs\skills\pet-animation-video\scripts\gen_clip.py `
  --image <角色定稿_720.png> --prompt-file <动作提示词.txt> --out raw\<动作>.mp4 --seed 20261229
```

`gen_clip.py` 直接调火山方舟 Ark `/contents/generations/tasks`，`content` 里放两个 `image_url`
对象，`role` 分别是 `first_frame` 和 `last_frame`，**两张传同一张待机定稿图**（官方支持首尾帧相同）。
这样「首尾必须是待机站姿」由生成端保证，不再靠闸门反复试。

> **为什么不再用 magpie tool generate_video**：它的 schema 只有 `image`（单张首帧），
> 没有 `last_frame`，所以末帧永远回不到待机 → `check_loop_closure.py` 的 `ratio` 常在 2.9~6.2 FAIL。
> 模型本身支持（Seedance 2.0 / 2.5 / 2.6 系列，`seedance-1-5-pro` 也支持），缺的只是适配层参数。
> 凭证：`ARK_API_KEY` + `ARK_BASE_URL`，或自动读 `~/.madorin/config.json` 里 baseUrl 含 `ark.cn-beijing` 的 provider。

结论（实测，`doubao-seedance-2-0-fast-260128`，6s，首尾同图）：

| 动作 | 源帧数 | ratio | first_ref | last_ref | 送进 normalize 后 |
|---|---|---|---|---|---|
| fox_idle | 145 | 1.08 | 13.14 | 13.00 | 142 帧 / ratio 0.73 |
| fox_tail_wag | 145 | 0.39 | 13.18 | 13.20 | 140 帧 / ratio 0.28 |
| fox_walk_side（侧面板） | 145 | 0.19 | 13.51 | 13.24 | 140 帧 / ratio 0.13 |

补充：侧身动作必须用侧面板做 `--image`，否则 `first_ref=97`（正面待机 vs 侧身 = 判 FAIL）。

**旧路径（备用，单图首帧）**：

```powershell
magpie tool generate_video --prompt "<上面的提示词>" --image <角色定稿.png> `
  --model volcengine/doubao-seedance-2-0-mini-260615 --seconds 5 --size 834x1112 -o raw\<动作>.mp4
```

| 参数 | 建议 | 备注 |
|---|---|---|
| `--model` | 便宜档即可（seedance 2.0 mini） | 够用；动作简单时不追高档 |
| `--seconds` | 5 | 少于 4s 往往动作没做完就结束 |
| `--size` | 720x960（3:4，720p 档） | 运行时帧 270×360，720p 源足够；不要 480p（糊）也不追 1080p |
| `--image` | 角色定稿图 | 锁定服装/头饰/画风；用 `gen_clip.py` 时它同时是首帧和末帧 |

批量化：把「动作清单 + 逐条描述」写成 PowerShell 数组循环生成，失败重试 2 次；本仓库参考 `resources/Xiaoxia_workflow/gen.ps1`。

## 4. 生成后 30 秒目检（不合格直接重生成，不要手修）

| 检查 | 不合格表现 |
|---|---|
| 绿幕均匀 | 有渐变、地面阴影、光斑、边缘发白 |
| 人物占比 | 头顶被裁、脚被裁、人物太小人太多空白 |
| 机位固定 | 人物大小在一段视频里变化、画面在平移 |
| 首尾同姿 | 第一帧和最后一帧姿势不同（无法闭环）→ 跑 `check_loop_closure.py`，`ratio>2` 即 FAIL，重生成 |
| 角色一致 | 发饰/配色/服装件数与其他动作不同 |
| 画面干净 | 有文字/水印/多余道具/发光特效 |
| 动作可辨 | 320px 显示高度下看不出在做什么 |

## 5. 已知坑

- **首帧偏亮**：AI 视频第 0 帧常是垫图起步的偏亮帧（亮度 ~165，后续落到 135~150）。归一化脚本里的 `head_trim` 会自动丢掉开头 1~4 帧，不用重生成。
- **首尾不自闭环**：先跑 `check_loop_closure.py`，`ratio ≤ 2` 才算过；超过就重生成。第 1 层反复 FAIL 才走 normalize 兜底（见 §2.5），且 `ret_diff ≤ 14`。
- **动作幅度太小**：AI 常把动作做得含蓄（如招手摆幅小）。要么接受，要么改提示词加「明显」「大幅」；不要靠后期拉大。
- **素材已封板就不要为小瑕疵重做整批**；先看「320px 下是否可辨」这一条。
- **Magpie 没有末帧参数**：`magpie tool generate_video` 只暴露 `image`（单张首帧），没有 `last_frame`，所以首尾永远不闭环（实测 ratio 2.9~6.2 FAIL）。改用 `scripts/gen_clip.py` 直接调 Ark 首尾帧（首帧=末帧=待机定稿图）。
- **侧身/背身动作要用对应侧的面板做 `--image`**：拿正面待机图生成侧身动作，闸门的 `first_ref` 会直接报到 97（>22）判 FAIL；这不是动作问题，是参考图选错了（`--ref` 也要传同一侧的面板）。
- **动作幅度别写太大**：`fox_walk_side` 原地迈步两步就够；写「走三步」时 AI 会真的往前走，人物会移出居中区（area_drift 29.6%）。
- **首尾帧同图后 normalize 仍然要跑**：Ark 出来是 145 帧 / ratio 0.19~1.08，直接进库里帧数偏多且末帧重复；normalize 之后 140~142 帧、ratio 0.13~0.73。

## 参考
- `docs/记录/CHARACTER_BIBLE.md` — 本项目角色锁定描述（换角色时改它，不改模板）
- `docs/skills/pet-animation-frames/SKILL.md` — 下一步：抠像 / 闭环 / 切帧
- `resources/Xiaoxia_workflow/gen.ps1` — 批量生成脚本样例
- `docs/skills/pet-animation-video/scripts/gen_clip.py` — Ark 首尾帧图生视频（首帧=末帧=待机图）
