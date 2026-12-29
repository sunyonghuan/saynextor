---
name: pet-animation-frames
description: Normalize pet action videos and cut them into runtime WebP frames - chroma key green screen, center and foot-baseline alignment, loop closure (first frame = last frame), then convert to 270x360 transparent WebP sequences. Use after action videos exist, or when frames are blurry / have green edges / loop has a visible seam / character jitters between actions.
license: MIT
user-invocable: true
---

# 归一化 + 切帧 (pet-animation-frames)

输入：`clips/<动作>.mp4`（834×1112 绿幕，见 `pet-animation-video`）
输出：`clips_webp/<动作>/fNNN.webp`（270×360 透明 WebP，可直接被程序读）

两个脚本都是**通用**的，换角色/换画布只改参数：

| 脚本 | 作用 |
|---|---|
| `scripts/normalize_clip.py` | 绿幕抠像 → 缩放居中 → 脚底基线 → 首尾闭环 → 重编码 mp4 |
| `scripts/video_to_webp.py` | mp4 → 抠像（chromakey / chroma_matte / RVM）→ scale → 透明 WebP 帧序列 |
| `scripts/rvm_matte.py` | RVM（Robust Video Matting）递推抠像：alpha 给 RVM、前景色给 chroma_matte |

## 第 1 步：归一化 + 闭环

```powershell
python docs\skills\pet-animation-frames\scripts\normalize_clip.py <src.mp4> <out.mp4> `
  --canvas 834x1112 --char-height-ratio 0.6667 --fps 24 --stats bow.json
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `--canvas` | `834x1112` | 与 `pet.model.json` 的 `canvas` 保持一致 |
| `--char-height-ratio` | `0.6667` | 人物高度占画布比例（= `placement.heightRatio`） |
| `--fps` | 24 | 输出帧率（源若是 30fps 也统一降到 24：270×360 下 24 顺滑、15 会卡、30 无增益） |
| `--flip` | off | 水平镜像（生成 `walk_left` 这类反向动作） |
| `--no-loop` | off | 不做闭环（`oneWay` / 一次性动作；默认闭环） |
| `--no-key` | off | 源已带 alpha 时跳过绿幕抠像（源无 alpha 会自动回退到抠像） |
| `--head-trim-tol` / `--head-trim-limit` | 2.0 / 4 | 丢开头偏亮垫图帧的容差与上限（0 = 不丢） |
| `--crf` / `--preset` | 20 / medium | x264 编码参数 |
| `--stats` | — | 输出统计 JSON（frames / anchor / kept / ret_diff / scale） |

### 内部做了什么（照这个理解失败原因）

1. **抠绿**：从画面边缘 floodfill 找背景（`g - max(r,b) > 40`）；边缘 1px 带按绿度算软 alpha（`K=70`），并做去绿溢色（把 G 压到 `max(R,B)+10` 以内）。
2. **对齐**：用首帧 alpha bbox 算 `scale = 目标人物高 / 实测高`，水平居中到 `canvasW/2`，**脚底对齐** `canvasH/2 + 人物高/2`。所有帧共用同一 scale/偏移 → 跨动作人物大小与位置一致。
3. **回贴绿背景**：归一化 mp4 仍是绿幕（下一步再抠），所以人物缩放后贴在纯绿画布上。
3.5. **抠像已升级为「自适应色阶色键」v4**（`scripts/chroma_matte.py`，`key_green` 先走它，失败自动回退旧逻辑）：
   - **旧问题**（旧关键色键）：固定阈值 `gr>40` + 边缘 floodfill，只能扣外部纯绿；AI 视频的绿幕常被打光/压暗
     （缝隙里是 `66,96,38` 之类暗绿）、发丝毛尖薄纱与绿混色、腿间臂间被围住的绿进不去 → 成片绿补丁、发丝糊。
   - **v4 算法**（对应「PS 反相 → 黑白 → 调色阶 → 蒙版抠图」的自动化版）：
     1. 绿度图 `gr = g − max(r,b)`；用 **Otsu** 找纯绿区，再做**归一化卷积**得到局部绿幕「绿度场
        `bg_g`」和「局部绿幕色 `B(x,y)`」——AI 重打光后的暗绿缝隙也能扣干净，不用全局固定阈值。
     2. **两个 α 分工**（v2/v3 反复失败就栽在这里）：`al_raw = 1 − (gr − LO)/(bg_g − LO)` 是物理混合
        系数，**只用来解混前景色**；`al_out = 色阶(al_raw, 0.04, 0.88)` 是显示用透明度（=PS 拖色阶端点）。
        拿色阶后的 α 去解混，会把珠串/流苏/发丝这些薄处直接换回混了绿的原始像素 → 一圈绿边。
     3. 前景色双路：`al_raw` 大 → 解混 `F=(C−(1−α)B)/α` + 严格 despill（`G ≤ min(max(R,B), (R+B)/2+0.02)`，
        削掉的绿能量一半回补到 R/B，避免边缘发黑）；`al_raw` 小（珠串/发丝根）→ 解混信噪比差，
        改取**最近实心前景色外延** + 轻度高斯（`_extend`）。两路按 `al_raw` 在 0.35~0.55 平滑过渡。
   - 实测残留绿（合成后 `G − max(R,B)` 的正向余量）= **0.000/255**，半透明带占比 1.1%（v1 闭式 matting 是 0.96%，
     ffmpeg chromakey 是 0.27%——chromakey 把珠串削成断点）。
   - 依赖：numpy + scipy（**不再需要 pymatting**）。scipy 缺失时抛出异常，上层回退旧 key_green。
   - 历史：v1/v2/v3 用过 `pymatting.estimate_alpha_cf` 闭式 matting，问题是 trimap 覆盖整图会让中间色域
     被误判为前景、且慢（约 55s/百帧），已移除。
4. **闭环（关键）**：
   - `head_trim`：丢掉开头 1~4 帧 AI 垫图偏亮帧，取动作**自身站姿帧**作基准 `ref`（不要用统一参考图！那会让所有动作首帧雷同并偏亮）。
   - 逐帧算 `mean|frame - ref|`，取差异峰值后的最低点 = 回位帧 `t`，裁掉 `t` 之后。
   - 末尾 K 帧（`K = clamp(ceil(dt/0.6), 5, 14)`）smoothstep 渐变回 `ref`，**末帧 = 首帧**。
   - 输出统计里的 `ret_diff` 越小越接近自然回位；`ok = ret_diff <= 14`（超过说明素材没回到站姿，建议重生成）。

## 第 2 步：切透明 WebP 帧

```powershell
python docs\skills\pet-animation-frames\scripts\video_to_webp.py <归一化.mp4> model\<模型>\clips_webp\<动作> --matte `
  --width 270 --height 360
# 批量（一个目录全部 mp4 -> 每个 mp4 一个子目录）
python docs\skills\pet-animation-frames\scripts\video_to_webp.py --dir model\LiteXia\clips model\LiteXia\clips_webp --width 270 --height 360
# 校验
python docs\skills\pet-animation-frames\scripts\video_to_webp.py --dir model\LiteXia\clips model\LiteXia\clips_webp --width 270 --height 360 --check
```

| 参数 | 默认 | 说明 |
|---|---|---|
| `--width` `--height` | 270 × 360 | **必须等于窗口尺寸** `round(canvasW × displayHeight / canvasH)` × `displayHeight` |
| `--quality` | 80 | libwebp 质量 |
| `--compression` | 4 | libwebp compression_level |
| `--pattern` | `f%03d.webp` | 输出文件名模板（程序按自然序读取 f0、f1、…、f10） |
| `--keep-tail` | off | 默认自动删掉与首帧重复的末帧（闭环末帧=首帧，留着会多停一帧） |
| `--tail-tol` | 1.2 | 「末帧≈首帧」判定阈值（RGBA 平均绝对差） |

滤镜链（默认）：`chromakey=0x00FF00:0.20:0.05,despill=type=green:mix=0.5,scale=W:H:flags=lanczos`
编码：`libwebp -quality 80 -compression_level 4 -pix_fmt yuva420p`

**加 `--matte`**：走抠像链路而不是 ffmpeg chromakey，保住长串珍珠流苏/步摇的连续珠链
（ffmpeg chromakey 会把细珠串削成断续亮点，实测第 61 帧可对比）。`--matte` 时
`chromakey`/`despill` 不再使用，输出仍是 RGBA WebP，尺寸与帧数规则不变。

`--matte` 有两个取值，**默认 `chroma`（已通过验收）**；`rvm` 保留为实验档，**未通过目视验收，不要用于正式素材**：

| 取值 | 做法 | 结论 |
|---|---|---|
| `chroma`（默认） | 纯 `chroma_matte`（自适应色阶色键，见 3.5） | ✅ 通过。约 1.5~1.7s/帧，140 帧约 3.5 分钟，无 onnx 依赖 |
| `rvm` | alpha 用 **RVM**（Robust Video Matting，ONNX），前景色用 `chroma_matte` 的解混+despill | ❌ 未通过：尾毛被啃掉一大片、薄纱整片发白变淡（对比图 `temp/matte_cmp/rvm_vs_chroma_bow.png` 左为 rvm 右为 chroma），半透明像素 3.3% vs 2.2%。需 `onnxruntime` + 模型文件 |

**（实验档说明）RVM 为什么只借 alpha**：RVM 自己输出的 `fgr` 在绿幕素材上严重偏红偏暗，不能直接当
前景色，所以颜色仍走 `chroma_matte` 的解混结果（`rvm_matte.compose`）。但实测它的 alpha 把尾毛
细毛和薄纱当成半透明削掉（`fox_bow` 第 60 帧），因此**正式素材一律用 `--matte`（=chroma）**。

RVM 有三条**必须照做**的用法（改 `rvm_matte.py` 前先看文件头注释）：

1. **整片连续递推**：`r1i~r4i` 必须传上一帧的输出。逐帧冷启动会让躯干/衣袖/尾巴大面积半透明
   （实测半透明像素占比 11.5% → 连续递推 2.6%）。
2. **首帧递推状态传 `[1,C,1,1]` 零张量靠广播**。不要自己按 `输入H/16` 之类算状态尺寸：解码器
   特征图实际是 90×120 / 45×60 / 23×30 / 12×15，算错就报 `Expand ... invalid expand shape`
   ——**这不是 onnxruntime 版本问题**（1.27 和 1.31 都报同样的错）。
3. **整片先热身一遍再出结果**（`--warmup 1`）：冷启动第一帧仍偏透明；素材首尾闭环，所以热身末态
   ≈ 首帧稳态。

输入按 **3:4 竖版缩放（720×960）**，不要横竖颠倒拉伸。模型文件放
`resources/models/rvm/rvm_mobilenetv3_fp32.onnx`（也可用环境变量 `RVM_MODEL` 指定）。
单独出 RGBA PNG 序列：`python rvm_matte.py <src.mp4> <out_dir>`。

**帧数关系**：归一化 mp4 的末帧 = 首帧（闭环），WebP 时删掉重复末帧 → `webp 帧数 = 归一化帧数 - 1`。填 `animations.json` 的 `expectCount` 时以 WebP 帧数为准。

## 显示尺寸为何固定 270×360

- `displayHeight = 360`，画布 3:4 → 窗口 = `round(834×360/1112) × 360` = **270×360**。
- 素材已经是窗口尺寸 = **已预缩放**。程序靠路径判断（含 `/clips_webp/` 或 `/small/`）跳过二次缩放；放错目录 → 被缩小再放大 → 发糊。
- 换 `displayHeight`（比如 480）时，帧要按同比例重出（`--width 360 --height 480`，即 `round(canvasW×480/canvasH)`）。

## 常见问题速查

| 现象 | 原因 | 处理 |
|---|---|---|
| 播完切下一个动作时跳一下 | 源视频首尾没闭环（首帧≠末帧） | **回到生成阶段**：`check_loop_closure.py` 判 FAIL 就重生成；normalize 只能修小瑕疵 |

| 现象 | 原因 | 处理 |
|---|---|---|
| 画面发糊、只有色块 | 帧不是窗口尺寸，被运行时二次缩放 | 重出 270×360；确认路径含 `clips_webp/` |
| 边缘绿边 | despill 不够 / 抠像太松 | 用本脚本链路重出（`--matte` = chroma_matte） |
| 抠像后衣服/尾巴大面积发透 | RVM 逐帧冷启动 | 必须整片连续递推 + 热身（`rvm_matte.sequence` 已做），不要自己逐帧调 `alpha` |
| 报 `Expand ... invalid expand shape` | 递推状态尺寸手算错（不是 ORT 版本） | 首帧传 `[1,C,1,1]` 零张量广播，别算尺寸 |
| `--matte rvm` 报找不到 onnxruntime / 模型 | 缺依赖或模型文件 | `pip install onnxruntime`；模型放 `resources/models/rvm/` 或设 `RVM_MODEL`；也可退回 `--matte chroma` |
| 抠出洞（衣服被抠掉） | 角色身上有深绿色，floodfill 阈值把它当背景 | 降低 `hard` 阈值或提高 `K`；严重时重生成视频 |
| 腿间/臂间有几块脏绿（动作中才出现） | 内部空洞的绿比外部背景暗，边缘 floodfill 进不去 | 已由 `normalize_clip.py` 的 `HOLE_MIN` 内部空洞判定处理（面积≥120 且平均绿度≥45）；如仍出现可调小 `HOLE_MIN` |
| 循环时跳帧/闪一次 | 首末帧没闭环 | 确认归一化用了默认闭环；`check_animation_assets.py` 看 `loop_diff` |
| 跨动作人物忽大忽小 | 各动作首帧 bbox 不同 | 归一化统一 scale + 脚底基线即可（脚本已做） |
| 开头一下变亮 | AI 垫图首帧 | `head_trim` 默认会丢；看 stats 里 `anchor` |

## 资源

- `scripts/normalize_clip.py` — 归一化 + 闭环
- `scripts/video_to_webp.py` — 切帧转 WebP
- `scripts/rvm_matte.py` — RVM 递推抠像（`--matte rvm`，实验档，未通过验收）
- `resources/models/rvm/` — RVM ONNX 模型
- 本项目历史实现（小霞 42 动作）：`resources/Xiaoxia_workflow/normalize.py`、`mp4_to_frames.py`
