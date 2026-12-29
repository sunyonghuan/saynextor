# -*- coding: utf-8 -*-
"""一条命令跑完一个动作的整条管线：归一化 → 切 WebP 帧 → 登记 animations.json → 校验。

用法:
  python build_clip.py <模型目录> <动作code> <src.mp4> \
      --label 行礼 --group 说话·招呼 [--canvas 834x1112] [--char-height-ratio 0.6667] \
      [--display-height 360] [--fps 24] [--speed 1.2] [--playback loop] \
      [--flip] [--no-loop] [--quality 80] [--replace] [--no-register] [--dry-run]

做的事:
  1) normalize_clip.py  src.mp4 -> <模型目录>/clips/<code>.mp4（抠绿/居中/脚底对齐/闭环）
  2) 读 pet.model.json 的 canvas / displayHeight 算运行帧尺寸
  3) video_to_webp.py   归一化 mp4 -> <模型目录>/clips_webp/<code>/fNNN.webp
  4) add_clip.py        把动作登记进 animations.json（expectCount 自动取实际 WebP 帧数）
  5) check_animation_assets.py 校验该模型

说明:
  * 源视频已有 alpha 时加 --no-key；不想闭环（oneWay 动作）加 --no-loop。
  * 帧目录固定为 clips_webp/<code>（程序靠这个路径判定「已预缩放」）。
"""
import argparse, json, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
SKILLS = os.path.abspath(os.path.join(HERE, "..", ".."))
PY = sys.executable or "python"


def run(args):
    print(">", " ".join(str(a) for a in args))
    r = subprocess.run(args)
    return r.returncode


def strip_comments(t):
    return "\n".join(l for l in t.splitlines() if not l.lstrip().startswith("//"))


def main():
    ap = argparse.ArgumentParser(description="动作管线一站式构建")
    ap.add_argument("model_dir")
    ap.add_argument("code")
    ap.add_argument("src")
    ap.add_argument("--label", default="")
    ap.add_argument("--group", default="")
    ap.add_argument("--canvas", default="")
    ap.add_argument("--char-height-ratio", type=float, default=None)
    ap.add_argument("--display-height", type=int, default=0)
    ap.add_argument("--fps", type=int, default=None)
    ap.add_argument("--speed", type=float, default=None)
    ap.add_argument("--playback", default="")
    ap.add_argument("--flip", action="store_true")
    ap.add_argument("--no-loop", action="store_true")
    ap.add_argument("--no-key", action="store_true")
    ap.add_argument("--quality", type=int, default=80)
    ap.add_argument("--replace", action="store_true")
    ap.add_argument("--no-register", action="store_true")
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()

    md = os.path.abspath(a.model_dir)
    pm_path = os.path.join(md, "pet.model.json")
    if not os.path.exists(pm_path):
        print("ERROR: 找不到", pm_path); return 1
    pm = json.loads(strip_comments(open(pm_path, encoding="utf-8-sig").read()))
    canvas = pm.get("canvas", [834, 1112])
    disp_h = a.display_height or pm.get("displayHeight", 360)
    ratio = a.char_height_ratio
    if ratio is None:
        ratio = (pm.get("placement", {}) or {}).get("heightRatio", 0.6667)
    win_w = int(round(canvas[0] * disp_h / float(canvas[1])))
    fps = a.fps or 24

    norm_py = os.path.join(SKILLS, "pet-animation-frames", "scripts", "normalize_clip.py")
    webp_py = os.path.join(SKILLS, "pet-animation-frames", "scripts", "video_to_webp.py")
    add_py = os.path.join(SKILLS, "pet-animation-config", "scripts", "add_clip.py")
    chk_py = os.path.join(HERE, "check_animation_assets.py")
    for p in (norm_py, webp_py, add_py, chk_py):
        if not os.path.exists(p):
            print("ERROR: 缺少脚本", p); return 1

    os.makedirs(os.path.join(md, "clips"), exist_ok=True)
    out_mp4 = os.path.join(md, "clips", a.code + ".mp4")
    out_webp = os.path.join(md, "clips_webp", a.code)
    if a.dry_run:
        print("dry-run: 将生成 %s 和 %s（%dx%d，fps %d）" % (out_mp4, out_webp, win_w, disp_h, fps))
        return 0

    # 1) 归一化 + 闭环
    args = [PY, "-X", "utf8", norm_py, a.src, out_mp4,
            "--canvas", "%dx%d" % (canvas[0], canvas[1]),
            "--char-height-ratio", str(ratio), "--fps", str(fps)]
    if a.flip:
        args.append("--flip")
    if a.no_loop:
        args.append("--no-loop")
    if a.no_key:
        args.append("--no-key")
    if run(args) != 0:
        print("ERROR: normalize 失败"); return 1

    # 2) 切 WebP 帧（帧尺寸 = 窗口尺寸）
    args = [PY, "-X", "utf8", webp_py, out_mp4, out_webp,
            "--width", str(win_w), "--height", str(disp_h), "--quality", str(a.quality)]
    if a.no_key:
        args.append("--no-key")
    if run(args) != 0:
        print("ERROR: video_to_webp 失败"); return 1

    n_frames = len([f for f in os.listdir(out_webp) if f.endswith(".webp")])
    if n_frames == 0:
        print("ERROR: 没有生成任何 WebP 帧"); return 1

    # 3) 登记 animations.json
    if not a.no_register:
        args = [PY, "-X", "utf8", add_py, md, a.code, "--dir", "clips_webp/" + a.code,
                "--expectCount", str(n_frames)]
        if a.label:
            args += ["--label", a.label]
        if a.group:
            args += ["--group", a.group]
        if a.fps:
            args += ["--fps", str(a.fps)]
        if a.speed is not None:
            args += ["--speed", str(a.speed)]
        if a.playback:
            args += ["--playback", a.playback]
        if a.no_loop:
            args.append("--oneWay")
        if a.replace:
            args.append("--replace")
        if run(args) != 0:
            print("ERROR: add_clip 失败"); return 1

    # 4) 校验
    rc = run([PY, "-X", "utf8", chk_py, md])
    print("\n完成: %s  %d 帧  %dx%d" % (a.code, n_frames, win_w, disp_h))
    if rc == 0:
        print("下一步: leanyou.exe reload  →  leanyou.exe anims %s  →  leanyou.exe play %s once" % (a.code, a.code))
    return rc


if __name__ == "__main__":
    sys.exit(main())
