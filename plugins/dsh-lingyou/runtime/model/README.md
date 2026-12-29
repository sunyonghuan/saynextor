# model 模型目录

本目录按角色拆成两个模型子目录，由上一级 `model.config.json` 的 `"model"` 选择启动时加载哪个
（也可用 `leanyou.exe model <名>` 或托盘右键「更改模型」热切换）。

| 目录 | 角色 | 运行时内容 | 动作数 | 说明 |
|---|---|---|---:|---|
| `LiteWean/` | 小薇 LiteWean | `pet.model.json`、`animations.json`、`small/`（239×360 WebP 帧 + 部件）、`behavior.json`、`tray.ico` | 46 | 帧序列模型，带物理层（眨眼/呼吸/步摇/披帛） |
| `LiteXia/` | 小霞 LiteXia | `pet.model.json`、`animations.json`、`clips_webp/`（270×360 WebP 帧）、`tray.ico` | 51 | 视频转帧模型，全部动作闭环；仓库里另有 `clips/*.mp4` 源视频，**发布包不含** |

每个模型目录的固定三件套：

- `pet.model.json`：外观与身份（画布、显示高度、物理层部件等）
- `animations.json`：动作清单与播放参数（帧目录、帧率、倍率、播放方式、内循环、淡入淡出、分组…）
- `behavior.json`（可选）：模型级自动表演配置；没有时用 exe 目录那份

完整说明见发布文档：

- `../MODELS.md`：两个模型的差别与全部动作清单
- `../CONFIG.md`：`pet.model.json` / `animations.json` / `behavior.json` 逐字段说明

## 备注（开发侧）

- 运行时只用预缩放帧：路径含 `small/` 或 `clips_webp/` 的帧按「已预缩放」处理，不再二次缩放；
  帧尺寸必须等于窗口尺寸，否则画面发糊（`leanyou.exe anims check` 会报警告）。
- 小霞的 `clips/*.mp4` 是源素材（834×1112 绿幕 24fps），改了 mp4 要重跑 `resources/Xiaoxia_workflow/mp4_to_frames.py` 生成 `clips_webp/`；
  `publish.ps1` 打包时会排除 `model/**/*.mp4`。
- 旧模型（没有 `animations.json`）仍可运行：程序回退读 `pet.model.json` 里的旧 `clips` 字段。
- 新模型/新动作的生成流程与脚本见仓库 `docs/skills/pet-animation/`。
