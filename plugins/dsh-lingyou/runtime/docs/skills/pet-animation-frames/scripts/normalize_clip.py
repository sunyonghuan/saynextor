# -*- coding: utf-8 -*-
"""桌宠动作视频归一化（绿幕抠像 / 居中脚底对齐 / 首尾闭环 / 重编码）——动画管线第 3 步 A。

用法:
  python normalize_clip.py <src.mp4> <out.mp4> [选项]

选项:
  --canvas 834x1112          输出画布（默认 834x1112，3:4）
  --char-height-ratio 0.6667 人物高度占画布比例（默认 2/3）
  --fps 24                   输出帧率（默认 24）
  --flip                     水平镜像（walk_left 由 walk_right 镜像生成）
  --no-loop                  不做闭环处理（oneWay / 一次性动作）
  --no-key                   源文件自带 alpha（不做绿幕抠像）
  --head-trim-tol 2.0        首帧亮度平台容差（0 = 不做 head trim）
  --head-trim-limit 4        最多丢掉开头几帧
  --crf 20 / --preset medium 输出 x264 参数
  --stats out.json           写出统计 JSON

输出: 统一画布 + 人物居中 + 脚底基线对齐 + 首尾同帧（闭环）+ 无音轨的 mp4。
"""
import argparse, glob, json, os, shutil, subprocess, sys, tempfile
from collections import deque
import numpy as np
from PIL import Image, ImageFilter

GREEN = (0, 255, 0)


def has_alpha(im):
    if im.mode != "RGBA":
        return False
    a = np.asarray(im.getchannel("A"))
    return bool(a.min() < 250)


HOLE_MIN = 120          # 「内部空洞」最小连通面积（834x1112 画布上的像素数，约 11x11）


def _matte_key(im):
    """色键 matting 抠像（chroma_matte.py，闭式 α + 前景色估计）。失败返回 None 走旧 key_green。"""
    try:
        import chroma_matte
        return chroma_matte.chroma_matte(im)
    except Exception as e:
        print("  [warn] chroma_matte 不可用，回退 key_green:", e)
        return None


def key_green(im, K=70.0):
    """绿幕抠像：从边缘 floodfill 找背景，边缘按绿度做软 alpha，去绿溢色。返回 RGBA。"""
    im = im.convert("RGB")
    matted = _matte_key(im)
    if matted is not None:
        return matted
    a = np.asarray(im).astype(np.float32)
    g, r, b = a[:, :, 1], a[:, :, 0], a[:, :, 2]
    gr = g - np.maximum(r, b)
    hard = gr > 40
    h, w = hard.shape
    bg = np.zeros((h, w), bool)
    dq = deque()
    for x in range(w):
        for y in (0, h - 1):
            if hard[y, x] and not bg[y, x]:
                bg[y, x] = True; dq.append((y, x))
    for y in range(h):
        for x in (0, w - 1):
            if hard[y, x] and not bg[y, x]:
                bg[y, x] = True; dq.append((y, x))
    while dq:
        y, x = dq.popleft()
        for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
            ny, nx = y + dy, x + dx
            if 0 <= ny < h and 0 <= nx < w and hard[ny, nx] and not bg[ny, nx]:
                bg[ny, nx] = True; dq.append((ny, nx))
    # 内部空洞：腿与腿之间、手臂与身体之间被人物围住的绿幕（通常是更暗的绿，边缘 floodfill 进不去）。
    # 不处理的话，成品在动作中会一直留着几块「脏绿」补丁（腿间、臂间最明显）。按连通块面积 + 绿度判断。
    rest = hard & (~bg)
    seen = np.zeros((h, w), bool)
    for y in range(h):
        for x in range(w):
            if rest[y, x] and not seen[y, x]:
                comp = []
                stack = [(y, x)]
                seen[y, x] = True
                while stack:
                    cy, cx = stack.pop()
                    comp.append((cy, cx))
                    for dy, dx in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                        ny, nx = cy + dy, cx + dx
                        if 0 <= ny < h and 0 <= nx < w and rest[ny, nx] and not seen[ny, nx]:
                            seen[ny, nx] = True
                            stack.append((ny, nx))
                if len(comp) >= HOLE_MIN:          # 够大 + 整块都够绿 → 认定为背景空洞
                    ys = np.array([c[0] for c in comp]); xs = np.array([c[1] for c in comp])
                    if float(gr[ys, xs].mean()) >= 45.0:
                        bg[ys, xs] = True
    zone = np.asarray(Image.fromarray((bg * 255).astype("uint8")).filter(ImageFilter.MaxFilter(5))) > 0
    alpha = np.ones((h, w), np.float32); alpha[bg] = 0.0
    edge = zone & (~bg)
    alpha[edge] = np.clip((K - gr[edge]) / K, 0.0, 1.0)
    alpha[bg & (alpha < 0.3)] = 0.0
    alpha[~zone] = 1.0
    out = a.copy()
    sp = edge & (alpha > 0.02) & (alpha < 0.98)
    gb = np.maximum(out[:, :, 0], out[:, :, 2])
    out[:, :, 1] = np.where(sp, np.minimum(out[:, :, 1], gb + 10), out[:, :, 1])
    rgba = np.dstack([np.clip(out, 0, 255).astype("uint8"), np.clip(alpha * 255, 0, 255).astype("uint8")])
    return Image.fromarray(rgba, "RGBA")


def bbox(im, th=110):
    a = np.asarray(im.getchannel("A"))
    ys, xs = np.where(a > th)
    if len(xs) == 0:
        return None
    return int(xs.min()), int(ys.min()), int(xs.max()), int(ys.max())


def smoothstep(x):
    x = min(1.0, max(0.0, x))
    return x * x * (3 - 2 * x)


def _lum(f):
    """人物平均亮度（排除绿幕背景像素）。"""
    g = f[:, :, 1]
    m = (g - np.maximum(f[:, :, 0], f[:, :, 2])) < 60.0
    if not m.any():
        return 0.0
    p = f[m]
    return float((0.299 * p[:, 0] + 0.587 * p[:, 1] + 0.114 * p[:, 2]).mean())


def head_trim(frames, tol=2.0, limit=4):
    """丢掉开头由 AI 垫图起步的偏亮帧，返回该动作自身站姿首帧的索引。"""
    n = len(frames)
    if n < 8 or tol <= 0:
        return 0
    hi = min(n, 21)
    ls = [_lum(f) for f in frames[:hi]]
    plate = float(np.median(ls[3:hi])) if hi > 4 else ls[-1]
    for k in range(0, min(limit, n - 4)):
        if abs(ls[k] - plate) <= tol:
            return k
    return min(3, n - 4)


def process(src, out, canvas=(834, 1112), ratio=0.6667, fps=24, flip=False,
            loop=True, key=True, trim_tol=2.0, trim_limit=4, crf=20, preset="medium"):
    CW, CH = canvas
    TARGET_H = int(round(CH * ratio))
    tmp = tempfile.mkdtemp(prefix="norm_")
    fin, fout = os.path.join(tmp, "i"), os.path.join(tmp, "o")
    os.makedirs(fin); os.makedirs(fout)
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", src, "-vsync", "0",
                    os.path.join(fin, "f%05d.png")], check=True)
    files = sorted(glob.glob(os.path.join(fin, "*.png")))
    if not files:
        shutil.rmtree(tmp, ignore_errors=True)
        raise RuntimeError("no frames: " + src)

    use_key = key
    if not key and not has_alpha(Image.open(files[0])):
        use_key = True          # 源没有 alpha，自动走绿幕抠像

    def load(p):
        im = Image.open(p)
        im = key_green(im) if use_key else im.convert("RGBA")
        if flip:
            im = im.transpose(Image.FLIP_LEFT_RIGHT)
        return im

    f0 = load(files[0])
    bb = bbox(f0) or (0, 0, f0.width - 1, f0.height - 1)
    x0, y0, x1, y1 = bb
    scale = TARGET_H / float(y1 - y0 + 1)
    cx0 = (x0 + x1) / 2.0
    feet0 = y1
    dst_cx = CW / 2.0
    dst_feet = CH / 2.0 + TARGET_H / 2.0
    green = Image.new("RGB", (CW, CH), GREEN if use_key else (0, 0, 0))

    frames = []
    for k, f in enumerate(files):
        im = f0 if k == 0 else load(f)
        nw = max(1, int(round(im.width * scale)))
        nh = max(1, int(round(im.height * scale)))
        im2 = im.resize((nw, nh), Image.LANCZOS)
        ox = int(round(dst_cx - cx0 * scale))
        oy = int(round(dst_feet - feet0 * scale))
        c = green.copy().convert("RGBA")
        c.alpha_composite(im2, (ox, oy))
        frames.append(np.asarray(c.convert("RGB")).astype(np.float32))
    n0 = len(frames)

    anchor = head_trim(frames, trim_tol, trim_limit) if loop else 0
    frames = frames[anchor:]
    st = dict(src=os.path.basename(src), frames=n0, anchor=anchor, loop=loop, scale=round(scale, 4))
    if loop:
        ref = frames[0].copy()
        d = np.array([float(np.abs(f - ref).mean()) for f in frames])
        peak = int(np.argmax(d))
        start = max(peak + 3, int(len(frames) * 0.45))
        tail = d[start:]
        t = (start + int(np.argmin(tail))) if len(tail) else (len(frames) - 1)
        dt = float(d[t])
        frames = frames[:t + 1]
        n = len(frames)
        K = int(min(n - 1, max(5, min(14, np.ceil(dt / 0.6) if dt > 0 else 5))))
        for j in range(K):
            idx = n - K + j
            w = smoothstep((j + 1) / float(K))
            frames[idx] = frames[idx] * (1 - w) + ref * w
        frames[-1] = ref.copy()
        st.update(peak=peak, ret=t, ret_diff=round(dt, 2), blend=K)
    st["kept"] = len(frames)

    for i, f in enumerate(frames):
        Image.fromarray(np.clip(f, 0, 255).astype("uint8")).save(os.path.join(fout, "o%05d.png" % i))
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-framerate", str(fps),
                    "-i", os.path.join(fout, "o%05d.png"),
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", "-crf", str(crf),
                    "-preset", preset, "-movflags", "+faststart", "-an", out], check=True)
    shutil.rmtree(tmp, ignore_errors=True)
    return st


def main():
    ap = argparse.ArgumentParser(description="动作视频归一化（抠像/对齐/闭环）")
    ap.add_argument("src"); ap.add_argument("out")
    ap.add_argument("--canvas", default="834x1112")
    ap.add_argument("--char-height-ratio", type=float, default=0.6667)
    ap.add_argument("--fps", type=int, default=24)
    ap.add_argument("--flip", action="store_true")
    ap.add_argument("--no-loop", action="store_true")
    ap.add_argument("--no-key", action="store_true")
    ap.add_argument("--head-trim-tol", type=float, default=2.0)
    ap.add_argument("--head-trim-limit", type=int, default=4)
    ap.add_argument("--crf", type=int, default=20)
    ap.add_argument("--preset", default="medium")
    ap.add_argument("--stats", default="")
    a = ap.parse_args()
    cw, ch = [int(v) for v in a.canvas.lower().split("x")]
    st = process(a.src, a.out, (cw, ch), a.char_height_ratio, a.fps, a.flip,
                 not a.no_loop, not a.no_key, a.head_trim_tol, a.head_trim_limit, a.crf, a.preset)
    print(st)
    if a.stats:
        with open(a.stats, "w", encoding="utf-8") as fh:
            json.dump(st, fh, ensure_ascii=False, indent=2)
    return 0


if __name__ == "__main__":
    sys.exit(main())
