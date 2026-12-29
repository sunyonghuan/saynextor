# -*- coding: utf-8 -*-
"""动画素材与配置一致性检查（动画管线最后一步验收）。

用法:
  python check_animation_assets.py <模型目录> [--json out.json] [--strict] [--loop-check]

检查项（逐动作）:
  * frames 目录/文件是否存在、帧数是否与 expectCount 一致
  * 帧尺寸是否等于「displayHeight × 画布宽高比」的窗口尺寸（避免运行时二次缩放）
  * 边缘是否残留绿幕（人物区域 g 明显高于 r/b 的像素占比）
  * 循环动作首末帧是否闭环（RGBA 平均绝对差；仅 --loop-check 或 loopMode=closed 时告警）
  * 分组 / idle / triggerCycle / showcase 引用的动作是否存在
  * speed / fps / loopRange 是否越界

退出码: 0 = 全部通过（可能有警告），1 = 有错误。
"""
import argparse, glob, json, os, re, sys


def load_jsonc(path):
    """读带 // 行注释的 JSON（animations.json 允许行注释）。"""
    t = open(path, encoding="utf-8-sig").read()
    out = []
    for line in t.splitlines():
        if line.lstrip().startswith("//"):
            continue
        out.append(line)
    return json.loads("\n".join(out))


def natural_key(s):
    return [int(x) if x.isdigit() else x.lower() for x in re.split(r"(\d+)", s)]


def resolve_frames(model_dir, cfg, clip):
    d = cfg.get("defaults", {})
    fr = clip.get("frames")
    root = cfg.get("framesRoot", "")
    files = []
    if isinstance(fr, str):
        fr = {"dir": fr}
    if isinstance(fr, dict):
        if "files" in fr:
            files = [os.path.join(model_dir, f) for f in fr["files"]]
        elif "dir" in fr:
            rel = os.path.join(root, fr["dir"]) if root else fr["dir"]
            pat = fr.get("pattern") or d.get("pattern", "f*.webp")
            files = sorted(glob.glob(os.path.join(model_dir, rel, pat)),
                           key=lambda p: natural_key(os.path.basename(p)))
            if fr.get("from"):
                files = files[int(fr["from"]):]
            if fr.get("count"):
                files = files[:int(fr["count"])]
            if fr.get("reverse"):
                files = list(reversed(files))
    elif isinstance(fr, list):
        files = [os.path.join(model_dir, f) for f in fr]
    return files


def main():
    ap = argparse.ArgumentParser(description="检查模型动画素材与配置")
    ap.add_argument("model_dir")
    ap.add_argument("--json", default="")
    ap.add_argument("--strict", action="store_true")
    ap.add_argument("--loop-check", action="store_true", help="把「首末帧不闭环」也报为警告")
    a = ap.parse_args()

    errors, warns, rows = [], [], []
    md = a.model_dir
    pj = os.path.join(md, "pet.model.json")
    if not os.path.exists(pj):
        print("ERROR: 缺少 pet.model.json:", pj); return 1
    pm = load_jsonc(pj)
    canvas = pm.get("canvas", [834, 1112])
    disp_h = pm.get("displayHeight", 360)
    scale = disp_h / float(canvas[1])
    win_w, win_h = int(round(canvas[0] * scale)), int(disp_h)

    aj = os.path.join(md, pm.get("animations", "animations.json"))
    if not os.path.exists(aj):
        print("ERROR: 缺少 animations.json:", aj); return 1
    cfg = load_jsonc(aj)
    d = cfg.get("defaults", {})
    clips = cfg.get("clips", {})
    loop_check = a.loop_check or cfg.get("loopMode") == "closed"

    try:
        import numpy as np
        from PIL import Image
    except Exception as e:  # noqa
        print("WARN: 无法导入 numpy/PIL，跳过像素级检查:", e)
        np = None

    for code, c in clips.items():
        files = resolve_frames(md, cfg, c)
        r = {"clip": code, "frames": len(files), "expect": c.get("expectCount", 0)}
        if not files:
            errors.append("%s: 没有可用帧" % code); rows.append(r); continue
        if not os.path.exists(files[0]):
            errors.append("%s: 首帧不存在 %s" % (code, files[0])); rows.append(r); continue
        exp = c.get("expectCount", 0)
        if exp and exp != len(files):
            errors.append("%s: 帧数 %d != expectCount %d" % (code, len(files), exp))

        sp = c.get("speed", d.get("speed", 1.2))
        if not (0.2 <= float(sp) <= 4.0):
            errors.append("%s: speed=%s 超出 0.2~4.0" % (code, sp))
        if c.get("fps", d.get("fps", 24)) < 0:
            errors.append("%s: fps < 0" % code)
        lr = c.get("loopRange")
        if lr:
            if lr.get("to", 0) <= lr.get("from", 0):
                errors.append("%s: loopRange.to <= from" % code)
            if lr.get("to", 0) > len(files):
                errors.append("%s: loopRange.to 超出帧数 %d" % (code, len(files)))
            if lr.get("mode", "pingpong") not in ("pingpong", "loop"):
                errors.append("%s: loopRange.mode 只能是 pingpong/loop" % code)
            if lr.get("from", 0) >= len(files):
                errors.append("%s: loopRange.from 超出帧数 %d" % (code, len(files)))

        if np is not None:
            try:
                im0 = Image.open(files[0]).convert("RGBA")
                r["size"] = "%dx%d" % im0.size
                if im0.size != (win_w, win_h):
                    warns.append("%s: 帧尺寸 %dx%d != 窗口尺寸 %dx%d（运行时会二次缩放，可能发糊）"
                                 % (code, im0.size[0], im0.size[1], win_w, win_h))
                a0 = np.asarray(im0, dtype=np.float32)
                body = a0[:, :, 3] > 40
                cov = float(body.mean())
                r["coverage"] = round(cov, 3)
                if cov < 0.02:
                    warns.append("%s: 人物像素占比仅 %.1f%%（可能抠像过度）" % (code, cov * 100))
                if body.any():
                    # 残留绿要看**多帧**：第 0 帧是待机站姿（人物轮廓闭合，腿间/臂间没缝），
                    # 动作中（抬腿、摆臂）才会露出被人物围住的绿幕空洞，只查第 0 帧会漏。
                    samples = sorted(set([0, len(files) // 4, len(files) // 2, 3 * len(files) // 4, len(files) - 1]))
                    greenish = 0.0
                    for si in samples:
                        ai = np.asarray(Image.open(files[si]).convert("RGBA"), dtype=np.float32)
                        bi = ai[:, :, 3] > 40
                        if not bi.any():
                            continue
                        px = ai[bi]
                        gi = float(((px[:, 1] - np.maximum(px[:, 0], px[:, 2])) > 40).mean())
                        greenish = max(greenish, gi)
                    r["green"] = round(greenish, 4)
                    if greenish > 0.005:
                        warns.append("%s: 人物区域残留绿色像素 %.2f%%（绿边/绿幕未扣净）" % (code, greenish * 100))
                playback = c.get("playback", d.get("playback", "loop"))
                if lr and lr.get("from", 0) > 0 and lr.get("to", 0) > lr.get("from", 0) and lr.get("to", 0) <= len(files):
                    # 配了内循环段（loopRange）：循环闭环只看内循环段首尾，不看整段首末帧
                    # （整段首末帧允许不闭环：loopRange 动作会播外圈 intro + 内循环 + 收尾段）
                    a_from = np.asarray(Image.open(files[lr["from"]]).convert("RGBA"), dtype=np.float32)
                    a_to = np.asarray(Image.open(files[lr["to"] - 1]).convert("RGBA"), dtype=np.float32)
                    diff = float(np.abs(a_from - a_to).mean())
                    r["loop_diff"] = round(diff, 2)
                    r["loop_range"] = "%d..%d" % (lr["from"], lr["to"])
                    lr_mode = lr.get("mode", "pingpong")
                    # pingpong 是往返播放，不要求首尾闭环；只有 mode=loop 才校验闭环
                    if loop_check and lr_mode == "loop" and diff > 3.0:
                        warns.append("%s: 内循环段首尾差异 %.2f（[%d,%d) mode=loop 不闭环：改用 pingpong 或调整区间）"
                                     % (code, diff, lr["from"], lr["to"]))
                elif playback != "once" and len(files) > 1:
                    b_last = np.asarray(Image.open(files[-1]).convert("RGBA"), dtype=np.float32)
                    diff = float(np.abs(a0 - b_last).mean())
                    r["loop_diff"] = round(diff, 2)
                    if loop_check and diff > 1.5:
                        warns.append("%s: 首末帧差异 %.2f（循环不闭环：考虑闭环归一化，或改 playback=pingpong）" % (code, diff))
            except Exception as ex:
                warns.append("%s: 帧检查失败 %s" % (code, ex))
        rows.append(r)

    sc = cfg.get("showcase")
    showcase = sc.get("order", []) if isinstance(sc, dict) else (sc or [])
    for key, lst in (("groups", [c for g in cfg.get("groups", []) for c in g.get("clips", [])]),
                     ("triggerCycle", [c for c in cfg.get("triggerCycle", []) if c != "idle"]),
                     ("showcase", showcase),
                     ("states", [v.get("clip") for v in (cfg.get("states", {}) or {}).values()])):
        for c in lst:
            if c and c not in clips:
                errors.append("%s 引用了不存在的动作 %s" % (key, c))
    idle = cfg.get("idle", {}) or {}
    if idle.get("clip") and idle["clip"] not in clips:
        errors.append("idle.clip 引用了不存在的动作 %s" % idle["clip"])
    for v in idle.get("variants", []) or []:
        code = v.get("clip") if isinstance(v, dict) else v
        if code and code not in clips:
            errors.append("idle.variants 引用了不存在的动作 %s" % code)

    total_frames = sum(r["frames"] for r in rows)
    print("模型: %s  画布 %dx%d  displayHeight %d  目标帧尺寸 %dx%d  动作 %d  帧 %d"
          % (os.path.basename(md.rstrip("\\/")), canvas[0], canvas[1], disp_h, win_w, win_h, len(clips), total_frames))
    for r in rows:
        extra = " ".join("%s=%s" % (k, r[k]) for k in ("size", "coverage", "green", "loop_diff") if k in r)
        print("  %-14s frames=%-4d %s" % (r["clip"], r["frames"], extra))
    print("\n错误 %d 条:" % len(errors))
    for e in errors:
        print("  [E]", e)
    print("警告 %d 条:" % len(warns))
    for w in warns:
        print("  [W]", w)
    if a.json:
        json.dump({"model": md, "errors": errors, "warnings": warns, "clips": rows},
                  open(a.json, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
    if errors or (a.strict and warns):
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
