# -*- coding: utf-8 -*-
"""桌宠动作视频 -> 运行时透明 WebP 帧序列（动画管线第 3 步 B）。

运行时只有 WebP/PNG 解码器（没有视频解码器），所以离线把归一化后的绿幕 mp4
转成 clips_webp/<动作>/fNNN.webp：

    chromakey(0x00FF00) -> despill(green) -> scale(lanczos) -> libwebp(yuva420p)

默认输出尺寸 270x360 = displayHeight 360 下的窗口尺寸（3:4 画布等比缩放）。
帧目录名里带 clips_webp/ 或 small/ 的素材会被程序识别为「已预缩放」，运行时不再
二次缩放（否则画面会被缩小再放大，发糊）。

用法:
  python video_to_webp.py <src.mp4> <out_dir> [选项]

选项:
  --width 270 --height 360    输出帧尺寸（= displayHeight * 画布宽高比）
  --quality 80                WebP 质量（0-100）
  --compression 4             WebP compression_level
  --pattern f%03d.webp        输出文件名模板
  --no-key                    源已有 alpha 时跳过 chromakey/despill
  --matte [rvm|chroma]        抠像走 matte 链路替代 ffmpeg chromakey：
                              chroma（默认）= chroma_matte；rvm = RVM alpha + chroma 前景色（尾毛/薄纱会丢，未通过验收）
                              chroma = 纯 chroma_matte 色键 matting（旧行为，无 onnx 依赖）
  --keep-tail                 保留与首帧重复的末帧（默认自动去掉，循环才无缝）
  --tail-tol 1.2              判定「末帧与首帧几乎相同」的 RGBA 平均绝对差阈值

也可以一次转换整个目录:
  python video_to_webp.py --dir <src_dir> <dst_root> --width 270 --height 360
"""
import argparse, os, shutil, subprocess, sys, time

FFMPEG = os.environ.get("FFMPEG", "ffmpeg")
KEY = "chromakey=0x00FF00:0.20:0.05"
DESPILL = "despill=type=green:mix=0.5"


def vf_string(w, h, key=True):
    parts = []
    if key:
        parts += [KEY, DESPILL]
    parts.append("scale=%d:%d:flags=lanczos" % (w, h))
    return ",".join(parts)


def convert(src, out_dir, w, h, quality=80, compression=4, pattern="f%03d.webp",
            key=True, keep_tail=False, tail_tol=1.2, matte=False):
    if not os.path.exists(src):
        print("skip (no src)", src); return 0, 0.0
    if os.path.isdir(out_dir):
        shutil.rmtree(out_dir)
    os.makedirs(out_dir, exist_ok=True)
    t0 = time.time()
    if matte and key:
        mode = "chroma" if matte is True else str(matte)
        return _convert_matte(src, out_dir, w, h, quality, compression, pattern,
                              keep_tail, tail_tol, mode)
    r = subprocess.run([FFMPEG, "-v", "error", "-y", "-i", src, "-vf", vf_string(w, h, key),
                        "-fps_mode", "passthrough", "-start_number", "0",
                        "-c:v", "libwebp", "-quality", str(quality),
                        "-compression_level", str(compression),
                        "-pix_fmt", "yuva420p", os.path.join(out_dir, pattern)],
                       capture_output=True, text=True)
    if r.returncode != 0:
        print("FAIL", os.path.basename(src), r.stderr.strip()[:300]); return 0, 0.0
    files = sorted(f for f in os.listdir(out_dir) if f.endswith(".webp"))
    n = len(files)
    # 归一化后末帧 = 首帧：去掉与首帧重复的末帧，循环才无缝（帧数从 N 变 N-1）
    if not keep_tail and n >= 2 and _is_loop_tail(os.path.join(out_dir, files[0]),
                                                  os.path.join(out_dir, files[-1]), tail_tol):
        os.remove(os.path.join(out_dir, files[-1]))
        n -= 1
    kb = sum(os.path.getsize(os.path.join(out_dir, f)) for f in files[:n]) / 1024
    print("%-16s %3d frames %7.0f KB  %.1fs" % (os.path.basename(src), n, kb, time.time() - t0))
    return n, kb


def _convert_matte(src, out_dir, w, h, quality, compression, pattern,
                   keep_tail, tail_tol, mode="chroma"):
    """抠像后出 WebP 帧。mode:
    chroma = chroma_matte（自适应色阶 + 解混 + 颜色外延）；
    rvm    = RVM alpha + chroma 前景色（alpha 更软更细，需 onnxruntime 与模型文件）。
    两者都比 ffmpeg chromakey 更能保住珠串/流苏/发丝（ffmpeg 会把细珠串削成断续的点）。"""
    import tempfile, glob
    from PIL import Image
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import chroma_matte as cm
    t0 = time.time()
    tmp = tempfile.mkdtemp(prefix="w2w_")
    tag = "[matte]"
    try:
        subprocess.run([FFMPEG, "-v", "error", "-y", "-i", src, "-vsync", "0",
                        os.path.join(tmp, "s%05d.png")], check=True)
        files = sorted(glob.glob(os.path.join(tmp, "s*.png")))
        if mode == "rvm":
            import rvm_matte as rm          # 连续递推：必须整片按顺序喂
            eng = rm.engine()
            for i, (img, al) in enumerate(rm.sequence(files, eng, warmup=1)):
                im = rm.compose(img, al, cm)
                im.resize((w, h), Image.LANCZOS).save(
                    os.path.join(out_dir, pattern % i), "WEBP",
                    quality=quality, method=compression, exact=True)
            tag = "[matte:rvm]"
        else:
            for i, f in enumerate(files):
                im = cm.chroma_matte(Image.open(f).convert("RGB"))
                im = im.resize((w, h), Image.LANCZOS)
                im.save(os.path.join(out_dir, pattern % i), "WEBP",
                        quality=quality, method=compression, exact=True)
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    names = sorted(f for f in os.listdir(out_dir) if f.endswith(".webp"))
    n = len(names)
    if not keep_tail and n >= 2 and _is_loop_tail(os.path.join(out_dir, names[0]),
                                                  os.path.join(out_dir, names[-1]),
                                                  tail_tol):
        os.remove(os.path.join(out_dir, names[-1]))
        n -= 1
    kb = sum(os.path.getsize(os.path.join(out_dir, f)) for f in names[:n]) / 1024
    print("%-16s %3d frames %7.0f KB  %.1fs  %s" % (os.path.basename(src), n,
                                                    kb, time.time() - t0, tag))
    return n, kb


def _is_loop_tail(first, last, tol=1.2):
    try:
        import numpy as np
        from PIL import Image
        a = np.asarray(Image.open(first).convert("RGBA"), dtype=np.int16)
        b = np.asarray(Image.open(last).convert("RGBA"), dtype=np.int16)
        return float(np.abs(a - b).mean()) < tol
    except Exception:
        return False


def check(src_paths, out_root, w, h):
    bad = []
    total = 0
    for src in src_paths:
        name = os.path.splitext(os.path.basename(src))[0]
        d = os.path.join(out_root, name)
        files = sorted(f for f in os.listdir(d) if f.endswith(".webp")) if os.path.isdir(d) else []
        if not files:
            bad.append((name, "no frames")); continue
        kb = sum(os.path.getsize(os.path.join(d, f)) for f in files) / 1024
        total += kb
        p = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "stream=width,height",
                            "-of", "csv=p=0", os.path.join(d, files[0])],
                           capture_output=True, text=True)
        wh = p.stdout.strip()
        if wh != "%d,%d" % (w, h):
            bad.append((name, "size=" + wh))
    print("total %.1f MB" % (total / 1024))
    print("BAD:", bad if bad else "none")
    return 1 if bad else 0


def main():
    ap = argparse.ArgumentParser(description="动作视频 -> 透明 WebP 帧")
    ap.add_argument("src", nargs="?")
    ap.add_argument("out", nargs="?")
    ap.add_argument("--dir", default="", help="批量：源 mp4 目录（输出 <out>/<动作>/）")
    ap.add_argument("--check", action="store_true", help="只校验已生成帧")
    ap.add_argument("--width", type=int, default=270)
    ap.add_argument("--height", type=int, default=360)
    ap.add_argument("--quality", type=int, default=80)
    ap.add_argument("--compression", type=int, default=4)
    ap.add_argument("--pattern", default="f%03d.webp")
    ap.add_argument("--no-key", action="store_true")
    ap.add_argument("--keep-tail", action="store_true")
    ap.add_argument("--tail-tol", type=float, default=1.2)
    ap.add_argument("--matte", nargs="?", const="rvm", default=False,
                    choices=["chroma", "rvm"],
                    help="抠像走 matte 链路替代 ffmpeg chromakey：rvm（默认，RVM alpha）或 chroma")
    a = ap.parse_args()

    srcs = []
    if a.dir:
        out_root = a.out or a.src or a.dir
        srcs = sorted(os.path.join(a.dir, f) for f in os.listdir(a.dir) if f.lower().endswith(".mp4"))
        if a.check:
            return check(srcs, out_root, a.width, a.height)
        tn = tk = 0
        for s in srcs:
            n, kb = convert(s, os.path.join(out_root, os.path.splitext(os.path.basename(s))[0]),
                            a.width, a.height, a.quality, a.compression, a.pattern,
                            not a.no_key, a.keep_tail, a.tail_tol, a.matte)
            tn += n; tk += kb
        print("TOTAL %d frames %.1f MB" % (tn, tk / 1024))
        return 0

    if not a.src or not a.out:
        ap.error("需要 <src.mp4> <out_dir>，或 --dir <src_dir> <dst_root>")
    if a.check:
        return check([a.src], os.path.dirname(os.path.abspath(a.out)), a.width, a.height)
    convert(a.src, a.out, a.width, a.height, a.quality, a.compression, a.pattern,
            not a.no_key, a.keep_tail, a.tail_tol, a.matte)
    return 0


if __name__ == "__main__":
    sys.exit(main())
