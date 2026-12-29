# -*- coding: utf-8 -*-
"""绿幕抠像 v4（自适应色阶色键 + 局部绿幕归一化 + 双路前景色：解混/外延）。

对应「PS 里反相→黑白→调色阶→蒙版抠图」的自动化版。相对旧版的两处关键改动：

1. 局部绿幕基准而不是全局阈值：AI 视频会重打光，绿幕亮暗差很多（阴影、腿间是暗绿）。
   先用 Otsu 找纯绿区，归一化卷积出局部「绿度场 bg_g」和「局部绿幕色 B(x,y)」。

2. 两个 α 分工，这是 v2/v3 反复失败的原因：
   - al_raw = 1 − (gr − LO)/(bg_g − LO)  物理混合系数，只用来解混前景色；
   - al_out = 色阶(al_raw, SOFT_LO, SOFT_HI)  显示用透明度（PS 拖色阶端点那一步）。
   两者混用会把薄处（珠串/流苏/发丝）直接换成混了绿的原始像素 → 一圈绿边。

3. 前景色分两路：
   - al_raw 够大（≥BLEND_HI）：解混 F=(C−(1−α)B)/α，严格 despill（G 不超过 max(R,B)，
     削掉的绿能量一半回补到 R/B，避免边缘发黑）；
   - al_raw 很小（≤BLEND_LO，细珠串/发丝根）：解混信噪比差，改为从最近实心前景色外延，
     并轻度高斯平滑，避免噪点。两路按 al_raw 平滑过渡。
依赖 numpy / scipy；缺失时上层 normalize_clip 回退旧 key_green。
"""
import numpy as np
from PIL import Image

try:
    from scipy import ndimage as ndi
except Exception:                     # pragma: no cover
    ndi = None

LO = 0.03          # 绿度 ≤ LO 视为纯前景
SOFT_LO = 0.04     # 输出色阶下界
SOFT_HI = 0.88     # 输出色阶上界
BG_SIGMA = 40.0    # 局部绿幕场平滑半径（像素）
UNMIX_MIN = 0.22   # al_raw 低于该值时不再解混（改外延）
SPECK_AL = 0.15    # 碎片检测的 alpha 下限
SPECK_MIN = 400    # 小于这个面积的孤立连通块算碎片
SPECK_DIST = 150   # 距主体圆心超过这个距离的碎片才删（近处可能是步摇珠串）
SOLID_AL = 0.92    # 实心前景（颜色外延的取样源）
BLEND_LO = 0.35
BLEND_HI = 0.55
DESPILL_RESTORE = 0.5


def greenness(a):
    return a[:, :, 1] - np.maximum(a[:, :, 0], a[:, :, 2])


def _otsu(x, bins=256):
    lo, hi = float(x.min()), float(x.max())
    if hi - lo < 1e-6:
        return hi
    hist, edges = np.histogram(x, bins=bins, range=(lo, hi))
    p = hist.astype(np.float64)
    p /= max(p.sum(), 1.0)
    centers = (edges[:-1] + edges[1:]) * 0.5
    omega = np.cumsum(p)
    mu = np.cumsum(p * centers)
    mu_t = mu[-1]
    with np.errstate(invalid="ignore", divide="ignore"):
        sigma_b = (mu_t * omega - mu) ** 2 / (omega * (1.0 - omega))
    sigma_b[~np.isfinite(sigma_b)] = -1.0
    return float(centers[int(np.argmax(sigma_b))])


def _norm_conv(img, w, sigma, fallback):
    num = ndi.gaussian_filter(img * w, sigma)
    den = ndi.gaussian_filter(w, sigma)
    out = num / np.maximum(den, 1e-6)
    return np.where(den > 1e-3, out, fallback)


def bg_fields(a, gr):
    t = _otsu(gr)
    m = ndi.binary_erosion(gr > t, iterations=2)
    w = m.astype(np.float64)
    if w.mean() < 0.03:            # 几乎没有绿幕（异常帧）→ 退回全局估计
        bg_g = np.full_like(gr, float(np.percentile(gr, 92)))
        bg_rgb = np.tile(np.array([0.0, 1.0, 0.0]), gr.shape + (1,))
        return bg_g, bg_rgb
    bg_g = _norm_conv(gr, w, BG_SIGMA, float(np.median(gr[m])))
    bg_rgb = np.empty(a.shape, np.float64)
    for c in range(3):
        bg_rgb[:, :, c] = _norm_conv(a[:, :, c], w, BG_SIGMA,
                                     float(np.median(a[:, :, c][m])))
    return np.maximum(bg_g, LO + 0.08), bg_rgb


def _strict_despill(F, restore=DESPILL_RESTORE):
    """G 不得超过 max(R,B)；削掉的绿能量按比例回补 R/B，避免边缘发暗发灰。"""
    cap = np.minimum(np.maximum(F[:, :, 0], F[:, :, 2]),
                     0.5 * (F[:, :, 0] + F[:, :, 2]) + 0.02)
    ex = np.clip(F[:, :, 1] - cap, 0.0, None)
    out = F.copy()
    out[:, :, 1] = np.minimum(F[:, :, 1], cap)
    out[:, :, 0] = np.clip(out[:, :, 0] + ex * restore, 0.0, 1.0)
    out[:, :, 2] = np.clip(out[:, :, 2] + ex * restore, 0.0, 1.0)
    return out


def _unmix(a, al_raw, bg_rgb):
    al3 = np.clip(al_raw, 1e-3, 1.0)[..., None]
    F = np.clip((a - (1.0 - al3) * bg_rgb) / al3, 0.0, 1.0)
    return _strict_despill(F)


def _extend(F_base, source, sigma=1.4):
    """把 source 掩码内的颜色外延到全图（最近邻 + 轻微平滑）。"""
    idx = ndi.distance_transform_edt(~source, return_distances=False,
                                     return_indices=True)
    ext = F_base[idx[0], idx[1]]
    ext = ndi.gaussian_filter(ext, sigma=(sigma, sigma, 0))
    return _strict_despill(ext, 0.0)


def drop_specks(alpha, min_area=SPECK_MIN, min_dist=SPECK_DIST, th=SPECK_AL):
    """删掉离主体很远的小孤立块（AI 生成的浮空光点/碎屑）。

    为什么不连近处的小块一起删：步摇珠子可能被细链断开成孤立块，
    它们离人物中心只有 150~250px，属于真实内容。只删「面积很小 且 离主体
    圆心很远」的块，实测 idle 帧删 53px、bow 帧删 4px，珠串完好。
    """
    if ndi is None:
        return alpha
    m = alpha > th
    lab, n = ndi.label(m)
    if n <= 1:
        return alpha
    areas = ndi.sum(np.ones_like(alpha), lab, range(1, n + 1))
    main = int(np.argmax(areas)) + 1
    ys, xs = np.where(lab == main)
    cy, cx = ys.mean(), xs.mean()
    out = alpha.copy()
    for i in range(1, n + 1):
        if i == main or areas[i - 1] >= min_area:
            continue
        ys2, xs2 = np.where(lab == i)
        if np.hypot(ys2.mean() - cy, xs2.mean() - cx) > min_dist:
            out[lab == i] = 0.0
    return out


def matte(im):
    """im: PIL RGB → (alpha HxW, F HxWx3) float64 0..1。"""
    if ndi is None:
        raise RuntimeError("chroma_matte 需要 scipy")
    a = np.asarray(im.convert("RGB")).astype(np.float64) / 255.0
    gr = greenness(a)
    bg_g, bg_rgb = bg_fields(a, gr)
    al_raw = np.clip(1.0 - (gr - LO) / np.maximum(bg_g - LO, 1e-3), 0.0, 1.0)

    F_un = _unmix(a, al_raw, bg_rgb)
    F_solid = _strict_despill(a, 0.3)
    solid = al_raw >= SOLID_AL
    if solid.any():
        F_ext = _extend(F_solid, solid)
    else:
        F_ext = F_solid
    w = np.clip((al_raw - BLEND_LO) / (BLEND_HI - BLEND_LO), 0.0, 1.0)[..., None]
    F = F_un * w + F_ext * (1.0 - w)
    F = _strict_despill(F)

    al = np.clip((al_raw - SOFT_LO) / (SOFT_HI - SOFT_LO), 0.0, 1.0)
    al[gr > LO + 0.8 * (bg_g - LO)] = 0.0      # 明显偏绿 → 完全透明
    al = drop_specks(al)
    return al, F


def chroma_matte(im):
    """im: PIL RGB → PIL RGBA。"""
    alpha, F = matte(im)
    out = np.dstack([F, alpha])
    return Image.fromarray((np.clip(out, 0.0, 1.0) * 255.0 + 0.5).astype(np.uint8), "RGBA")
