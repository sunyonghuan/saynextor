# -*- coding: utf-8 -*-
"""新建一个桌宠模型骨架（pet.model.json + animations.json + behavior.json + 目录）。

用法:
  python new_model.py <模型目录> --name LiteXia --display-name 小霞 \
      [--canvas 834x1112] [--display-height 360] [--char-ratio 0.6667] \
      [--background "#00FF00"] [--character "唐制汉服少女（2D 动漫风）"] \
      [--closed] [--cache-mb 48] [--force]

生成物:
  <模型目录>/pet.model.json      外观/身份
  <模型目录>/animations.json     动作清单（骨架：一个待机动作 + 6 个空分组）
  <模型目录>/behavior.json       行为调度（复制仓库根 behavior.json）
  <模型目录>/clips/              原始动作视频放这里（可选）
  <模型目录>/clips_webp/         运行时帧（每个动作一个子目录）
  <模型目录>/tray.ico            托盘图标（从仓库 model/<已有模型>/tray.ico 复制）

注意：模型目录会被 model.config.json 的 models 表 / model/ 目录扫描自动发现，
无需改代码即可用托盘「更改模型」或 `leanyou.exe model <目录名>` 切换。
"""
import argparse, json, os, shutil, sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))


def w_json(path, obj):
    open(path, "w", encoding="utf-8", newline="\n").write(
        json.dumps(obj, ensure_ascii=False, indent=2) + "\n")


def main():
    ap = argparse.ArgumentParser(description="新建桌宠模型骨架")
    ap.add_argument("dir")
    ap.add_argument("--name", default="")
    ap.add_argument("--display-name", default="")
    ap.add_argument("--character", default="2D 动漫风角色")
    ap.add_argument("--canvas", default="834x1112")
    ap.add_argument("--display-height", type=int, default=360)
    ap.add_argument("--char-ratio", type=float, default=0.6667)
    ap.add_argument("--width-ratio", type=float, default=0.5)
    ap.add_argument("--background", default="#00FF00")
    ap.add_argument("--closed", action="store_true",
                    help="动作素材首尾闭环（loopMode=closed + crossFadeSec=0）")
    ap.add_argument("--cache-mb", type=int, default=48)
    ap.add_argument("--speed", type=float, default=1.2)
    ap.add_argument("--fps", type=int, default=24)
    ap.add_argument("--force", action="store_true")
    a = ap.parse_args()

    md = os.path.abspath(a.dir)
    name = a.name or os.path.basename(md.rstrip("\\/"))
    if os.path.exists(os.path.join(md, "pet.model.json")) and not a.force:
        print("ERROR: 已存在 pet.model.json（加 --force 覆盖）:", md); return 1
    cw, ch = [int(v) for v in a.canvas.lower().split("x")]
    os.makedirs(os.path.join(md, "clips"), exist_ok=True)
    os.makedirs(os.path.join(md, "clips_webp"), exist_ok=True)

    pm = {
        "version": 3,
        "name": name,
        "displayName": a.display_name or name,
        "character": a.character,
        "canvas": [cw, ch],
        "displayHeight": a.display_height,
        "background": a.background,
        "placement": {"heightRatio": a.char_ratio, "widthRatio": a.width_ratio, "anchor": "center"},
    }
    w_json(os.path.join(md, "pet.model.json"), pm)

    anim = {
        "version": 1,
        "model": name,
        "cacheMB": a.cache_mb,
        "defaults": {
            "fps": a.fps,
            "speed": a.speed,
            "playback": "loop",
            "pattern": "f*.webp",
            "transition": {"crossFadeSec": 0 if a.closed else 0.25},
        },
        "groups": [
            {"id": 1, "name": "待机·姿势", "clips": ["idle_video"]},
            {"id": 2, "name": "说话·招呼", "clips": []},
            {"id": 3, "name": "行走·奔跑", "clips": []},
            {"id": 4, "name": "跳跃·旋转", "clips": []},
            {"id": 5, "name": "情绪·表情", "clips": []},
            {"id": 6, "name": "生活·情境", "clips": []},
        ],
        "idle": {"clip": "idle_video"},
        "triggerCycle": ["idle"],
        "showcase": {"order": ["idle_video"], "holdSec": 4.0, "idleSec": 2.5},
        "clips": {
            "idle_video": {
                "label": "待机呼吸",
                "group": "待机·姿势",
                "frames": {"dir": "clips_webp/idle_video", "pattern": "f*.webp"},
                "fps": a.fps,
                "preload": True,
            }
        },
    }
    if a.closed:
        anim["loopMode"] = "closed"
    w_json(os.path.join(md, "animations.json"), anim)

    beh_src = os.path.join(REPO, "behavior.json")
    if os.path.exists(beh_src):
        shutil.copyfile(beh_src, os.path.join(md, "behavior.json"))
    ico = ""
    model_root = os.path.join(REPO, "model")
    if os.path.isdir(model_root):
        for d in sorted(os.listdir(model_root)):
            p = os.path.join(model_root, d, "tray.ico")
            if os.path.exists(p):
                ico = p
                break
    if ico:
        shutil.copyfile(ico, os.path.join(md, "tray.ico"))

    print("模型骨架已创建:", md)
    print("  pet.model.json    canvas=%dx%d displayHeight=%d" % (cw, ch, a.display_height))
    print("  animations.json   %d 个分组, 1 个占位动作 idle_video" % len(anim["groups"]))
    print("下一步:")
    print("  1) 把动作视频/帧放进 %s" % os.path.join(md, "clips_webp", "<动作>"))
    print("  2) python add_clip.py %s <动作> --label ... --dir clips_webp/<动作> --group ..." % md)
    print("  3) python check_animation_assets.py %s" % md)
    print("  4) leanyou.exe model %s   （或托盘右键「更改模型」）" % os.path.basename(md.rstrip("\\/")))
    return 0


if __name__ == "__main__":
    sys.exit(main())
