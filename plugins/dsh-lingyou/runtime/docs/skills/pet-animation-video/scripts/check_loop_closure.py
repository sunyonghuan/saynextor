# -*- coding: utf-8 -*-
"""动作视频「首尾闭环」闸门检查（生成后立刻跑，不合格直接重生成，不要往下游走）。

三条硬规则：
  ① 首帧 = 待机站姿（角色定稿图的那一个姿势）
  ② 末帧 = 同一个待机站姿（不是"首尾自己相等"就行：整段都是背身/侧身的视频首尾也相等，但接不上待机）
  ③ 首尾差 <= 正常一帧的变化（ratio = seam / step <= 2.0）

**只比人物像素**：AI 视频经常把绿幕背景重新打光（纯绿 #00FF00 变成暗绿），整幅比差会被背景吃掉。
所以抠绿取前景掩码，所有差都在「参与比较的前景并集」上算。

用法:
  python check_loop_closure.py <视频.mp4> --ref <待机定稿图> [--tol 2.0] [--ref-tol 22] [--save-frames out_dir]
  python check_loop_closure.py <目录> --ref <待机定稿图>

输出：
  OK   fox_idle.mp4  frames=136 seam=1.72 step=3.67 ratio=0.47 first_ref=10.2 last_ref=10.4 area_drift=12.5%
  FAIL ... 原因: 首帧不是待机站姿 / 末帧不是待机站姿 / 首尾不是同一姿势
"""
import argparse, glob, os, shutil, subprocess, sys, tempfile
import numpy as np
from PIL import Image

W, H = 180, 240


def extract(video, out_dir, w=W, h=H):
    os.makedirs(out_dir, exist_ok=True)
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", video, "-vsync", "0",
                    "-vf", "scale=%d:%d" % (w, h), os.path.join(out_dir, "f%05d.png")], check=True)
    return sorted(glob.glob(os.path.join(out_dir, "*.png")))


def fg(a):
    """绿幕前景掩码：g 明显高于 r/b 的是背景。"""
    return (a[:, :, 1] - np.maximum(a[:, :, 0], a[:, :, 2])) < 40


def check(video, tol=2.0, ref=None, ref_tol=22.0, save=None):
    tmp = tempfile.mkdtemp(prefix="loop_")
    try:
        files = extract(video, tmp)
        if len(files) < 5:
            return dict(name=os.path.basename(video), ok=False, frames=len(files), why="帧太少，抽帧失败")
        A = np.stack([np.asarray(Image.open(f).convert("RGB")).astype(np.float32) for f in files])
        M = np.stack([fg(a) for a in A])
        n = len(A)
        px = M[0] | M[-1]
        seam = float(np.abs(A[0] - A[-1])[px].mean())
        steps = []
        for i in range(n - 1):
            p = M[i] | M[i + 1]
            steps.append(float(np.abs(A[i] - A[i + 1])[p].mean()))
        step = float(np.mean(steps))
        ratio = seam / max(step, 1e-6)
        areas = M.sum(axis=(1, 2)).astype(np.float32)
        r = dict(name=os.path.basename(video), frames=n, seam=round(seam, 2), step=round(step, 2),
                 ratio=round(ratio, 2), area_drift=round(100.0 * (areas.max() - areas.min()) / areas.mean(), 1),
                 ok=True)
        if ref:
            R = np.asarray(Image.open(ref).convert("RGB").resize((W, H))).astype(np.float32)
            MR = fg(R)
            r["first_ref"] = round(float(np.abs(A[0] - R)[MR | M[0]].mean()), 2)
            r["last_ref"] = round(float(np.abs(A[-1] - R)[MR | M[-1]].mean()), 2)
            if r["first_ref"] > ref_tol:
                r["ok"] = False
                r["why"] = "首帧不是待机站姿（first_ref=%.2f > %.2f）" % (r["first_ref"], ref_tol)
            elif r["last_ref"] > ref_tol:
                r["ok"] = False
                r["why"] = "末帧不是待机站姿（last_ref=%.2f > %.2f）" % (r["last_ref"], ref_tol)
        if r["ok"] and ratio > tol:
            r["ok"] = False
            r["why"] = "首尾不是同一姿势（ratio=%.2f > %.2f）" % (ratio, tol)
        if save:
            os.makedirs(save, exist_ok=True)
            Image.open(files[0]).save(os.path.join(save, "first.png"))
            Image.open(files[-1]).save(os.path.join(save, "last.png"))
        return r
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


def main():
    ap = argparse.ArgumentParser(description="动作视频首尾闭环闸门检查")
    ap.add_argument("target", nargs="+", help="mp4 文件或目录（可多个）")
    ap.add_argument("--tol", type=float, default=2.0, help="seam/step 阈值，默认 2.0")
    ap.add_argument("--ref", default="", help="待机定稿图（强烈建议传）：首帧和末帧都必须是这个姿势")
    ap.add_argument("--ref-tol", type=float, default=22.0, help="首/末帧 vs 待机图 阈值，默认 22")
    ap.add_argument("--save-frames", default="", help="把首/末帧另存到该目录便于目检")
    a = ap.parse_args()

    videos = []
    for t in a.target:
        if os.path.isfile(t):
            videos.append(t)
        else:
            videos.extend(sorted(glob.glob(os.path.join(t, "*.mp4"))))
    if not videos:
        print("没有找到视频:", " ".join(a.target))
        return 1
    if not a.ref:
        print("警告: 没有传 --ref，只能验「首尾自己相等」，验不了「首尾都是待机站姿」")
    bad = 0
    for v in videos:
        r = check(v, a.tol, a.ref or None, a.ref_tol, a.save_frames or None)
        tail = (" first_ref=%s last_ref=%s" % (r.get("first_ref", "-"), r.get("last_ref", "-"))) if "first_ref" in r else ""
        if r["ok"]:
            print("OK   %-22s frames=%3d seam=%5.2f step=%5.2f ratio=%4.2f area_drift=%4.1f%%%s" % (
                r["name"], r["frames"], r["seam"], r["step"], r["ratio"], r["area_drift"], tail))
        else:
            bad += 1
            print("FAIL %-22s frames=%3d seam=%5.2f step=%5.2f ratio=%4.2f area_drift=%4.1f%%%s  原因: %s" % (
                r.get("name"), r.get("frames", 0), r.get("seam", -1), r.get("step", -1),
                r.get("ratio", -1), r.get("area_drift", -1), tail, r.get("why", "?")))
    print("\n通过 %d / %d" % (len(videos) - bad, len(videos)))
    return 0 if bad == 0 else 2


if __name__ == "__main__":
    sys.exit(main())
