# -*- coding: utf-8 -*-
"""RVM（Robust Video Matting）+ chroma_matte 混合抠像。

alpha 用 RVM 的（发丝/尾毛/薄纱的半透明过渡比纯色键软），
前景色用 chroma_matte 的（RVM 自己输出的 fgr 在绿幕上严重偏红偏暗，不能用）。

必读（踩过的坑，改代码前先看）：
1. 必须整片「连续递推」：r1i~r4i 传上一帧的输出。逐帧冷启动会让躯干/衣袖/尾巴大面积半透明
   （实测半透明像素占比 11.5% → 连续递推 2.6%）。
2. 递推状态首帧传 [1,C,1,1] 零张量，靠广播撑开。不要自己按 输入H/16 之类算递推尺寸：
   解码器特征图实际是 90x120 / 45x60 / 23x30 / 12x15，算错就报
   「Expand ... invalid expand shape」——那不是 onnxruntime 版本问题（1.27 和 1.31 都报）。
3. 冷启动首帧仍偏透明：整片先热身一遍（丢弃结果），再带着热身后的状态从第 0 帧正式跑。
   素材首尾闭环（末帧≈首帧），所以热身末态≈首帧稳态。
4. 输入按 3:4 竖版缩放（720x960），别横竖颠倒拉伸。

一般不用直接调，走 video_to_webp.py --matte rvm；本文件也能单独出 RGBA PNG 序列：
  python rvm_matte.py <src.mp4> <out_dir> [--width 720 --height 960] [--warmup 1]
"""
import os
import numpy as np
from PIL import Image

CHANNELS = (16, 20, 40, 64)
IN_W, IN_H = 720, 960
DOWN_RATIO = 0.25
MODEL_REL = os.path.join("resources", "models", "rvm", "rvm_mobilenetv3_fp32.onnx")


def _repo_root():
    here = os.path.dirname(os.path.abspath(__file__))
    return os.path.abspath(os.path.join(here, "..", "..", "..", ".."))


def model_path(path=None):
    if path:
        return path
    env = os.environ.get("RVM_MODEL")
    if env:
        return env
    return os.path.join(_repo_root(), MODEL_REL)


class RvmMatte(object):
    """一条片子一个实例（内部维护递推状态），不要跨片子复用状态。"""

    def __init__(self, model=None, in_size=(IN_W, IN_H), downsample_ratio=DOWN_RATIO,
                 providers=None):
        import onnxruntime as ort
        p = model_path(model)
        if not os.path.exists(p):
            raise RuntimeError(
                "找不到 RVM 模型: %s（放到 resources/models/rvm/ 或设环境变量 RVM_MODEL）" % p)
        self.sess = ort.InferenceSession(p, providers=providers or ["CPUExecutionProvider"])
        self.w, self.h = in_size
        self.ratio = downsample_ratio
        self.reset()

    def reset(self):
        self.rec = [np.zeros((1, c, 1, 1), np.float32) for c in CHANNELS]

    def alpha(self, im):
        """im: PIL RGB/RGBA → alpha float32 HxW（与 im 同尺寸，0..1），并推进递推状态。"""
        rgb = im.convert("RGB")
        x = np.asarray(rgb.resize((self.w, self.h), Image.LANCZOS)).astype(np.float32) / 255.0
        src = ((x - 0.5) / 0.5).transpose(2, 0, 1)[None]
        feeds = {"src": src, "downsample_ratio": np.array([self.ratio], np.float32)}
        for i, r in enumerate(self.rec, 1):
            feeds["r%di" % i] = r
        outs = self.sess.run(None, feeds)
        self.rec = outs[2:]
        a = np.clip(outs[1][0, 0], 0.0, 1.0)
        up = Image.fromarray(a, mode="F").resize(rgb.size, Image.BILINEAR)
        return np.asarray(up, dtype=np.float32)


def compose(im, alpha, chroma_matte=None):
    """前景色取 chroma_matte 的解混结果（含 despill），alpha 用 RVM 的 → PIL RGBA。"""
    if chroma_matte is None:
        import chroma_matte as chroma_matte
    _, F = chroma_matte.matte(im)
    a = np.asarray(alpha, dtype=np.float64)
    out = np.dstack([F, a[..., None] if a.ndim == 2 else a])
    return Image.fromarray((np.clip(out, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), "RGBA")


_ENGINE = None


def engine(**kw):
    """进程内单例：批量出图时避免反复加载模型。"""
    global _ENGINE
    if _ENGINE is None:
        _ENGINE = RvmMatte(**kw)
    return _ENGINE


def sequence(paths, eng=None, warmup=1):
    """按顺序吐 (image, alpha)。paths 必须可重复遍历（list）。

    会先整片热身 warmup 遍（结果丢弃）再正式输出；每片开头会 reset 状态。
    """
    eng = eng or engine()
    eng.reset()
    for _ in range(max(0, int(warmup))):
        for p in paths:
            eng.alpha(Image.open(p).convert("RGB"))
    for p in paths:
        img = Image.open(p).convert("RGB")
        yield img, eng.alpha(img)


def main():
    import argparse, glob, shutil, subprocess, tempfile, time
    ap = argparse.ArgumentParser(description="RVM 抠像 → RGBA PNG 序列")
    ap.add_argument("src")
    ap.add_argument("out")
    ap.add_argument("--width", type=int, default=IN_W)
    ap.add_argument("--height", type=int, default=IN_H)
    ap.add_argument("--ratio", type=float, default=DOWN_RATIO)
    ap.add_argument("--warmup", type=int, default=1)
    ap.add_argument("--pattern", default="f%04d.png")
    a = ap.parse_args()

    ffmpeg = os.environ.get("FFMPEG", "ffmpeg")
    tmp = tempfile.mkdtemp(prefix="rvm_")
    try:
        subprocess.run([ffmpeg, "-v", "error", "-y", "-i", a.src, "-vsync", "0",
                        os.path.join(tmp, "s%05d.png")], check=True)
        paths = sorted(glob.glob(os.path.join(tmp, "s*.png")))
        os.makedirs(a.out, exist_ok=True)
        eng = engine(in_size=(a.width, a.height), downsample_ratio=a.ratio)
        t0 = time.time()
        n = 0
        for i, (img, al) in enumerate(sequence(paths, eng, a.warmup)):
            compose(img, al).save(os.path.join(a.out, a.pattern % i))
            n += 1
        print("%s -> %d frames  %.1fs" % (os.path.basename(a.src), n, time.time() - t0))
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
