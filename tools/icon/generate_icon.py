"""OmniAudio Translator のアプリアイコン（案A: 全方位リング）を生成する。

SVG や ImageMagick に依存せず、Pillow + numpy だけで描いて .ico / .png を書き出す。
アイコンの形・色を変えるときはこのファイルの定数を編集して再実行する。

    python tools/icon/generate_icon.py
"""

from __future__ import annotations

import struct
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw

REPO_ROOT = Path(__file__).resolve().parents[2]
APP_ASSETS = REPO_ROOT / "src" / "OmniAudioTranslator.App" / "Assets"
DOC_ASSETS = REPO_ROOT / "assets"

ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]

INK_DEEP = "#070A0E"
INK_TOP = "#171D27"
ARC_BRIGHT = "#FF6E42"
ARC_DEEP = "#D33A1C"
CREAM = "#F7F0E4"
BAR_INK = "#10141A"

SS_BIG = 8
SS_SMALL = 8


def _rgb(value: str) -> np.ndarray:
    return np.array([int(value[i : i + 2], 16) for i in (1, 3, 5)], dtype=np.float64)


def _lerp(a: np.ndarray, b: np.ndarray, t: np.ndarray) -> np.ndarray:
    t = t[..., None]
    return a * (1.0 - t) + b * t


def _params(px: int) -> dict:
    """サイズごとに輪郭を微調整する。小さいほど線と帯を太らせて潰れを防ぐ。"""
    if px <= 20:
        return dict(radius=52, ring_cx=128, ring_cy=104, ring_r=50, ring_w=40,
                    bar_x=24, bar_y=170, bar_w=208, bar_h=52, bar_r=17, lines=False)
    if px <= 24:
        return dict(radius=54, ring_cx=128, ring_cy=104, ring_r=51, ring_w=38,
                    bar_x=25, bar_y=170, bar_w=206, bar_h=51, bar_r=16, lines=False)
    if px <= 32:
        return dict(radius=56, ring_cx=128, ring_cy=105, ring_r=52, ring_w=34,
                    bar_x=27, bar_y=169, bar_w=202, bar_h=50, bar_r=15, lines=False)
    return dict(radius=58, ring_cx=128, ring_cy=106, ring_r=54, ring_w=30,
                bar_x=30, bar_y=168, bar_w=196, bar_h=48, bar_r=14, lines=True)


def render(px: int) -> Image.Image:
    p = _params(px)
    ss = SS_SMALL if px <= 32 else SS_BIG
    n = px * ss
    k = n / 256.0

    yy, xx = np.mgrid[0:n, 0:n]
    u = (xx + 0.5) / n
    v = (yy + 0.5) / n

    tile_mask = Image.new("L", (n, n), 0)
    ImageDraw.Draw(tile_mask).rounded_rectangle(
        (0, 0, n - 1, n - 1), radius=p["radius"] * k, fill=255
    )
    tile = np.asarray(tile_mask, dtype=np.float64) / 255.0

    t = np.clip((u * 0.55 + v * 0.45), 0.0, 1.0)
    rgb = _lerp(_rgb(INK_TOP), _rgb(INK_DEEP), t)

    arc_mask = Image.new("L", (n, n), 0)
    cx, cy, r, w = p["ring_cx"] * k, p["ring_cy"] * k, p["ring_r"] * k, p["ring_w"] * k
    ImageDraw.Draw(arc_mask).ellipse((cx - r - w / 2, cy - r - w / 2, cx + r + w / 2, cy + r + w / 2),
                                     outline=255, width=max(1, round(w)))
    arc = np.asarray(arc_mask, dtype=np.float64) / 255.0 * tile
    arc_t = np.clip((u * 0.4 + v * 0.6), 0.0, 1.0)
    rgb = rgb * (1.0 - arc[..., None]) + _lerp(_rgb(ARC_BRIGHT), _rgb(ARC_DEEP), arc_t) * arc[..., None]

    bar_mask = Image.new("L", (n, n), 0)
    ImageDraw.Draw(bar_mask).rounded_rectangle(
        (p["bar_x"] * k, p["bar_y"] * k,
         (p["bar_x"] + p["bar_w"]) * k - 1, (p["bar_y"] + p["bar_h"]) * k - 1),
        radius=p["bar_r"] * k, fill=255,
    )
    bar = np.asarray(bar_mask, dtype=np.float64) / 255.0
    rgb = rgb * (1.0 - bar[..., None]) + _rgb(CREAM) * bar[..., None]

    if p["lines"]:
        line_y = p["bar_y"] + (p["bar_h"] - 12) / 2
        for lx, lw, alpha in ((p["bar_x"] + 22, 78, 0.82), (p["bar_x"] + 114, 50, 0.36)):
            lm = Image.new("L", (n, n), 0)
            ImageDraw.Draw(lm).rounded_rectangle(
                (lx * k, line_y * k, (lx + lw) * k - 1, (line_y + 12) * k - 1), radius=6 * k, fill=255
            )
            l = np.asarray(lm, dtype=np.float64) / 255.0 * alpha
            rgb = rgb * (1.0 - l[..., None]) + _rgb(BAR_INK) * l[..., None]

    rgba = np.concatenate([np.clip(rgb, 0, 255), (tile * 255.0)[..., None]], axis=2)
    master = Image.fromarray(rgba.astype(np.uint8), "RGBA")
    return master.resize((px, px), Image.Resampling.LANCZOS)


def _dib(im: Image.Image) -> bytes:
    """ICO 埋め込み用の 32bpp DIB（BITMAPINFOHEADER + BGRA + ANDマスク）。"""
    w, h = im.size
    px = np.asarray(im.convert("RGBA"), dtype=np.uint8)
    bgra = px[::-1][:, :, [2, 1, 0, 3]].tobytes()
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    stride = ((w + 31) // 32) * 4
    return header + bgra + bytes(stride * h)


def _png(im: Image.Image) -> bytes:
    import io

    buf = io.BytesIO()
    im.save(buf, "PNG", optimize=True)
    return buf.getvalue()


def write_ico(path: Path, images: list[Image.Image]) -> None:
    frames = [(im, _png(im) if im.width >= 128 else _dib(im)) for im in images]
    offset = 6 + 16 * len(frames)
    out = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    body = bytearray()
    for im, data in frames:
        dim = 0 if im.width >= 256 else im.width
        out += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        body += data
        offset += len(data)
        if len(data) % 4:
            pad = 4 - len(data) % 4
            body += bytes(pad)
            offset += pad
    path.write_bytes(bytes(out + body))


def main() -> None:
    images = [render(s) for s in ICO_SIZES]
    APP_ASSETS.mkdir(parents=True, exist_ok=True)
    DOC_ASSETS.mkdir(parents=True, exist_ok=True)

    write_ico(APP_ASSETS / "app.ico", images)
    render(256).save(APP_ASSETS / "app-256.png")
    render(256).save(DOC_ASSETS / "icon.png")

    print(f"wrote {APP_ASSETS / 'app.ico'} ({len(ICO_SIZES)} sizes)")


if __name__ == "__main__":
    main()
