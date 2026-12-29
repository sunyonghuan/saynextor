# 模型切换配置（model.config.json）

改一个字段就能切换桌宠模型，不用改代码、不用重编译。

## 用法

编辑仓库根（发布包里是同级的 exe 目录）的 `model.config.json`：

```json
{
  "model": "LiteWean",
  "modelDir": "",
  "models": {
    "LiteWean": { "dir": "model/LiteWean", "displayName": "小薇" },
    "LiteXia":  { "dir": "model/LiteXia",  "displayName": "小霞" }
  }
}
```

- 把 `"model"` 改成 `"LiteXia"`，重启 leanyou.exe 即切换到小霞（窗口标题/托盘/帮助会显示「小霞 LiteXia」）。
- `"model"` 也可以直接写 `model/` 下的子目录名（不登记在 `models` 里也行）。
- `"modelDir"`：直接指定模型目录（绝对路径，或相对本文件的路径），填写后优先级高于 `"model"`。
- `"models"` 里每项：`dir` 模型目录（相对本文件或绝对路径），`displayName` 展示名。

## 解析顺序

1. 命令行参数：`leanyou.exe <model目录>`（最高优先级，覆盖配置）。
2. `model.config.json` 的 `modelDir` → `model`（先查 `models` 登记，再查 `model/<名字>`）。
3. 内置默认：`model/` → `model/LiteWean/` → 开发态仓库 `model/LiteWean/`。

配置文件找不到或 JSON 解析失败时不阻塞启动，直接走内置默认（run.log 会记一行 `model dir=... config=...`）。

## 模型目录里的文件

| 文件 | 作用 |
|---|---|
| `pet.model.json` | 模型外观/身份：name、displayName、canvas、displayHeight、base/blink/breath/sway/layers |
| `animations.json` | **动画清单与播放参数**（动作、帧目录、倍率、播放方式、内循环、淡入淡出…），见 `docs/skills/pet-animation/references/ANIMATION_CONFIG.md` |
| `behavior.json` | 行为调度（自动表演的时间表/组合/仪式）；动作名对应 `animations.json` 的 code |
| `tray.ico` | 托盘图标 |

切换模型：托盘右键「更改模型」/ 画面外 `leanyou.exe model <名>`（写 `model.config.json` 并热加载），或手动改 `model.config.json` 后重启。

## 两个模型的差别

| 模型 | 入口 | 动作素材 |
|---|---|---|
| LiteWean 小薇 | `model/LiteWean/pet.model.json`（v2） | `small/clips/<动作>/fNNN.webp` 帧序列，46 个动作 |
| LiteXia 小霞 | `model/LiteXia/pet.model.json` + `animations.json` | `clips/<动作>.mp4` 原始视频 + `clips_webp/<动作>/fNNN.webp` 运行时帧，42 个动作 |

## 小霞模型第一次用 / 改了动作视频之后

AwAUI.Imaging 只能解码 WebP/PNG，没有视频解码器，所以 `clips/*.mp4` 是原始素材，
运行时读的是 `clips_webp/` 下的透明 WebP 帧（绿幕 #00FF00 抠像 + 去溢色 + 缩放 270×360，与显示高度 360 同尺寸，避免二次缩放）。
### 动作闭环（normalize.py，方案二：各动作自己的站姿帧作基准）

`resources/Xiaoxia_workflow/normalize.py` 负责把原始绿幕视频归一化成 834×1112 / 24fps 的闭环动作：

1. 丢掉开头 1~3 帧（`head_trim`）：原始视频第 0 帧是 AI 垫图起步的偏亮帧（亮度 ~165），第 1~3 帧才落到动作自身平台（135~150）；
2. 以第 k 帧（该动作自己的站姿）为闭环基准 `ref`；
3. 后半段裁到最接近 `ref` 的回位帧，末尾 K 帧 smoothstep 渐变回 `ref`，末帧 = `ref`。

旧做法用统一参考图（`hanfu_anime_board834x1112.png`）当首尾帧，导致首帧比动作主体亮 ~15%（f000 L≈160 vs 片中位 129~146）、
且 42 个动作的首帧像素级几乎相同（两两 mean|d| 0.67~0.95）。新做法首帧亮度落在 132~146（与片中位差 ≤ ±10），
各动作首帧两两 mean|d| 中位 2.0、最大 5.1；首帧→第 2 帧亮度差从均值 -7.9 降到 -1.9。

改了 mp4 后重新生成帧：

```
python resources\Xiaoxia_workflow\mp4_to_frames.py          # 全部
python resources\Xiaoxia_workflow\mp4_to_frames.py bow jump # 只转指定动作
python resources\Xiaoxia_workflow\mp4_to_frames.py --check  # 校验
```

需要 PATH 里有 `ffmpeg`（脚本支持 `FFMPEG` 环境变量覆盖）。

## 模型自己的可选字段（v3）

- `displayHeight`：显示高度（小霞 360，与小薇一致）。
- `cacheMB`：帧缓存预算 MB（小霞 48；整段 120 帧约占 47MB，预算太小会反复解码掉帧）。
- `loopMode: "closed"`：动作首尾同帧、本身闭环，退出仪式不再追加乒乓往返。
- `groups`：托盘菜单分组（`{ name, clips }`）；模型自带分组优先，没有才用代码内置分组。
- `triggerCycle`：双击轮换的动作顺序。
- `clips.<动作>.label`：托盘菜单里显示的中文名。

## 发布

`publish.ps1` 把 `src/Netor.LeanYou/Netor.LeanYou.csproj` 发布到 `dist/`（**`leanyou.exe`**，`AssemblyName=leanyou`；
产品名/窗口标题仍是 Netor.LeanYou 灵悠），
连同 `model/`（两个模型子目录一起）、`behavior.json`、`model.config.json`，并**排除** `model/**/*.mp4`（42 个、约 41MB）—— 视频只是生成素材，运行时只用 `clips_webp/` 的透明帧，
所以 dist 里的小霞模型是 42 个动作 + 约 44MB WebP 帧，不需要 mp4 也能正常播放。

仓库里保留 mp4，是为了以后改了动作能重跑 `mp4_to_frames.py`。
