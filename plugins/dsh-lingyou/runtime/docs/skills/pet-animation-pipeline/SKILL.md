---
name: pet-animation-pipeline
description: End-to-end verification and release for desktop pet animation assets - run check_animation_assets.py, validate animations.json with leanyou.exe anims check, smoke-test play/once/reload, and publish. Use before delivering a new model or action set, when frames or config were changed, or when the pet must be smoke-tested after switching models.
license: MIT
user-invocable: true
---

# 验收与发布 (pet-animation-pipeline)

流水线的最后一关：**能用、能播、能发布**。任何「改了素材/改了配置」都要跑完这一节。

## 0. 一条命令跑完一个动作（推荐）

`powershell
python docs\skills\pet-animation-pipeline\scripts\build_clip.py model\LiteXia bow raw\bow.mp4 \
  --label 行礼 --group 说话·招呼
`

它依次调用：\
ormalize_clip.py\（归一化+闭环）→ 读 \pet.model.json\ 算运行帧尺寸 → \ideo_to_webp.py\（切 270x360 透明 WebP）→ \dd_clip.py\（登记 animations.json，\expectCount\ 自动取实际帧数）→ \check_animation_assets.py\（校验）。
常用开关：\--flip\（镜像动作如 walk_left）、\--no-loop\（oneWay 单程）、\--no-key\（源已有 alpha）、\--speed 1.3\、\--playback pingpong\、\--replace\（覆盖已有条目）。

## 0.5 首尾闭环闸门（必跑，早于一切静态检查）

```powershell
python docs\skills\pet-animation-video\scripts\check_loop_closure.py model\LiteXia\clips --ref <待机定稿图>
```

**三条缺一不可**（只比人物像素，绿幕被打光也不影响）：

| 指标 | 阈值 | 含义 |
|---|---|---|
| `first_ref` | ≤ 22 | 首帧 = 待机站姿 |
| `last_ref` | ≤ 22 | 末帧 = 同一个待机站姿（只验首尾相等会放过整段侧身/背身的视频） |
| `ratio = seam/step` | ≤ 2.0 | 首尾差不超过正常一帧的变化 |

小霞已封板的 51 段源视频回归：51/51 通过，ratio 0.08~1.23；`--ref` 用 `resources/images/hanfu_anime_board834x1112.png`（或各动作首帧）时 first_ref 会偏大，用待机定稿图才准。
**源视频 FAIL 直接回生成阶段重做**；第 1 层反复 FAIL 才用 normalize 的闭环兜底（`ret_diff ≤ 14`）。

## 1. 静态检查（必跑）

```powershell
python docs\skills\pet-animation-pipeline\scripts\check_animation_assets.py model\<模型>
python docs\skills\pet-animation-pipeline\scripts\check_animation_assets.py model\<模型> --strict --loop-check
```

输出：逐动作 `frames / size / coverage / green / loop_diff`，最后是错误/警告汇总。
退出码 0 = 无错误；有错误必改，警告逐条判断。

| 检查项 | 通过标准 | 不通过怎么办 |
|---|---|---|
| 帧数 vs `expectCount` | 完全相等 | 重出帧或改 expectCount |
| 帧尺寸 vs 窗口尺寸 | `270×360`（= `round(canvasW×displayHeight/canvasH)` × displayHeight） | 用 `video_to_webp.py` 按正确尺寸重出 |
| 残留绿像素 | < 0.5%（本项目实测 0.0%） | 重出帧（despill） |
| 人物占比 | 10%~60%（本项目 0.17 左右） | 过高=没抠掉背景；过低=人物太大被裁 |
| `loop_diff` | ≤ 1.5（闭环素材） | 重新归一化闭环，或改 `playback: pingpong` |
| 引用完整性 | groups / idle / triggerCycle / showcase 的 code 都存在 | 改配置 |

## 2. 运行时检查（热加载，不重启）

```powershell
cd dist
.\leanyou.exe anims check          # OK: N 个动作, 0 警告, 无缺失帧
.\leanyou.exe anims <code>         # 核对 fps/speed/有效帧率/时长/fade/flags
.\leanyou.exe anims groups         # 分组齐全，没有「其他动作」
.\leanyou.exe reload               # 改了 configurations 后热重载
.\leanyou.exe play <code> once     # 实播一次
.\leanyou.exe models               # 列出模型（当前带 *）
```

要点：

- `anims check` 警告数与 `check_animation_assets.py` 的错误数都必须为 0。
- `anims <code>` 里 `fade : in 0s out 0s crossFade 0s` 是闭环素材的正确值（小霞）；
  非闭环素材应为 `crossFade 0.25s`。
- 改了 `animations.json` 后一定 `reload` 再 `anims check`，否则看的是旧内存态。
- 换模型：`leanyou.exe model <名>` 或托盘右键「更改模型」，日志 `run.log` 会打印
  `anim config: <路径> clips=N`；切换只需 1~2 秒。

## 3. 发布

```powershell
powershell -File publish.ps1      # 输出到 dist/，会自动递增版本号
```

发布产物：`dist/leanyou.exe` + `dist/model/`（含 `animations.json`、`pet.model.json`、`clips_webp/`）+ `behavior.json` + `model.config.json`。
`publish.ps1` 会递归排除 `model/**/*.mp4|webm|mov|avi|mkv`（视频只是素材）。发布前清空 dist，发布后校验 exe 存在。

发布后冒烟：

```powershell
cd dist; .\leanyou.exe anims check; .\leanyou.exe status; .\leanyou.exe exit
# 检查没有 crash.log，run.log 里 anim warn 为 0
```

## 4. 交付清单（复制到回复里）

- [ ] 首尾闭环闸门：`check_loop_closure.py` 全部 OK（ratio ≤ 2.0）
- [ ] 新增/改动动作：`<code>` × N，帧目录 `clips_webp/<code>/`，帧数 `M`
- [ ] `check_animation_assets.py`：0 错误 0 警告（或列出剩余警告及原因）
- [ ] `leanyou.exe anims check`：0 警告、无缺失帧
- [ ] `leanyou.exe anims <code>`：倍率/时长符合预期
- [ ] 两模型切换（若动了模型层）：`models` 显示两个，`model <名>` 生效，无 crash.log
- [ ] 发布版本号：`dist/leanyou.exe` 版本；`dist/model` 大小；无 mp4

## 5. 常见「验收不过」清单

| 现象 | 定位 | 处理 |
|---|---|---|
| `anims check` 说「没有可用帧」 | 帧目录名/通配符不对，或文件名不是 `f000…` 自然序 | 看 `anims <code>` 的 `frames :` 行 |
| `anims check` 说「帧数 N 与 expectCount 不符」 | WebP 阶段删了重复末帧 | 用 WebP 实际帧数改 `expectCount`（= 归一化帧数 − 1） |
| 播放时发糊 | 帧被二次缩放（目录没含 `clips_webp/` 或 `small/`） | 帧放回 `clips_webp/<code>/`；确认尺寸就是窗口尺寸 |
| 切动作有半透明叠影 | 闭环素材仍配了 `crossFadeSec > 0` | 该模型 `defaults.transition.crossFadeSec = 0` |
| 循环每圈闪一下 | 循环动作配了 `fade.outSec` | 删掉该动作的 `fade.outSec` |
| 改完 JSON 没生效 | 没 `reload` / 改的是 dist 里的旧副本 | `reload`；确认运行目录（dist）里那份也更新了 |
| 发布包里有 mp4 | 手工拷的 | 用 `publish.ps1`，不要手工复制 model |

## 参考

- `scripts/build_clip.py` — 一条命令跑完归一化→切帧→登记→校验
- `scripts/check_animation_assets.py` — 素材/配置一致性检查
- `docs/skills/pet-animation/references/ANIMATION_CONFIG.md`（字段）/ `docs/skills/pet-animation/references/MODEL_CONFIG.md`（模型与发布）
- `publish.ps1`
