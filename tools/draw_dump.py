#!/usr/bin/env python3
"""Draw the PC host's frame dumps to PNG: what the console's renderer is handed, drawn in software.

    U360_DUMP_DRAW=work/runs/x/frames.bin:60 host_native.exe ...     (every 60th frame, and frames.bin.keys)
    (and frames.bin.px, the pixels of textures made at run time, as the drawn frames had them)
    draw_dump.py work/runs/x/frames.bin --textures work/GameData/textures --out work/runs/x [--frames 60,120] [--list]

Items of the screen's views in order: sprites and canvas graphics (premultiplied over), distance-field text, UGUI's
masks in a stencil buffer (u360_item.uistencil) and the game's particle shader (modes 52 to 54: particle.frag and
particlepolar.frag, worked out here as they are written there). 3D items made on the CPU are drawn over each other
without depth. Not drawn: meshes the GPU transforms, render textures' views, the other effects (drawn as sprites).
"""
import argparse
import os
import struct
import sys

import numpy as np
from PIL import Image

VIEW = np.dtype([("x", "f4"), ("y", "f4"), ("w", "f4"), ("h", "f4"), ("clear", "u4"), ("rgb", "f4", 3), ("first", "u4"),
                 ("items", "u4"), ("target", "u4"), ("tw", "u4"), ("th", "u4"), ("a", "f4")])
ITEM = np.dtype([("texture", "i4"), ("mode", "u4"), ("first", "u4"), ("count", "u4"), ("box", "f4", 4), ("textures", "i4", 2),
                 ("params", "f4", 16), ("stencil", "u4"), ("mesh", "u4"), ("block", "u4"), ("env", "u4"), ("filter", "u4"),
                 ("uistencil", "u4")])
VERT = np.dtype([("xy", "f4", 2), ("uv", "f4", 2), ("color", "u1", 4), ("blend", "u1", 4)])
FX = np.dtype([("textures", "i4", 3), ("v", "f4", 28)])
VERT3 = np.dtype([("xyzw", "f4", 4), ("uv", "f4", 2), ("color", "u1", 4), ("blend", "u1", 4)])


def frames(path):
    with open(path, "rb") as f:
        while True:
            h = f.read(28)
            if len(h) < 28:
                return
            no, _, nv, ni, nx, nf, n3 = struct.unpack("<7I", h)
            yield no, [np.frombuffer(f.read(n * t.itemsize), t) for n, t in ((nv, VIEW), (ni, ITEM), (nx, VERT), (nf, FX), (n3, VERT3))]


class Textures:
    def __init__(self, folder, keys):
        self.folder, self.mem, self.keys = folder, {}, {}
        for line in open(keys):
            i, k = line.rstrip("\n").split(" ", 1)
            self.keys[int(i)] = k
        self.px = open(keys[:-5] + ".px", "rb") if os.path.exists(keys[:-5] + ".px") else None
        self.ahead = None

    def pixels(self, no):
        """The runtime textures' pixels (fonts, videos) given up to frame no (<dump>.px)."""
        while self.px:
            if self.ahead is None:
                h = self.px.read(16)
                if len(h) < 16:
                    self.px = None
                    return
                self.ahead = struct.unpack("<4I", h)
            f, i, w, hh = self.ahead
            if f > no:
                return
            a = np.frombuffer(self.px.read(w * hh * 4), np.uint8).reshape(hh, w, 4)
            self.mem[i] = a[..., [2, 1, 0, 3]].astype(np.float32) / 255
            self.ahead = None

    def get(self, i):
        """float32 rows from v = 0, RGBA 0..1; None: not here."""
        if i in self.mem:
            return self.mem[i]
        import texture2ddecoder as td
        img = None
        p = os.path.join(self.folder, self.keys.get(i, "?") + ".tex")
        if os.path.exists(p):
            d = open(p, "rb").read()
            _, fmt, w, h, _, _ = struct.unpack("<6I", d[4:28])
            b = d[28:]
            dec = {10: td.decode_bc1, 12: td.decode_bc3, 25: td.decode_bc7, 26: td.decode_bc4}.get(fmt)
            if dec:
                img = np.frombuffer(dec(b, w, h), np.uint8).reshape(h, w, 4)[..., [2, 1, 0, 3]]
            elif fmt in (4, 5, 14):
                img = np.frombuffer(b, np.uint8, w * h * 4).reshape(h, w, 4)[..., {4: [0, 1, 2, 3], 5: [1, 2, 3, 0], 14: [2, 1, 0, 3]}[fmt]]
            elif fmt == 3:
                img = np.dstack([np.frombuffer(b, np.uint8, w * h * 3).reshape(h, w, 3), np.full((h, w), 255, np.uint8)])
            elif fmt == 1:
                a = np.frombuffer(b, np.uint8, w * h).reshape(h, w)
                img = np.dstack([np.full_like(a, 255)] * 3 + [a])
            else:
                print("texture", self.keys.get(i), "format", fmt, "not read")
        if img is not None:
            img = img.astype(np.float32) / 255
        self.mem[i] = img
        return img


def sample(img, u, v, bits):
    """Bilinear; bits 1 and 2 of the filter word repeat u and v, else clamped."""
    if img is None:
        return np.ones(u.shape + (4,), np.float32)
    h, w = img.shape[:2]
    x, y = np.nan_to_num(u) * w - 0.5, np.nan_to_num(v) * h - 0.5
    x0, y0 = np.floor(x).astype(np.int64), np.floor(y).astype(np.int64)
    fx, fy = (x - x0)[..., None], (y - y0)[..., None]
    X = lambda i: i % w if bits & 2 else np.clip(i, 0, w - 1)
    Y = lambda i: i % h if bits & 4 else np.clip(i, 0, h - 1)
    a, b, c, d = img[Y(y0), X(x0)], img[Y(y0), X(x0 + 1)], img[Y(y0 + 1), X(x0)], img[Y(y0 + 1), X(x0 + 1)]
    return ((a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy).astype(np.float32)


def particle(tx, it, fx, uv, col, bl):
    """particle.frag: premultiplied colour, and where it is kept."""
    p = fx["v"].reshape(7, 4)
    u, v = uv[..., 0], uv[..., 1]

    def place(st, polar):
        x, y = u * st[0], v * st[1]
        if polar > 0:
            qx, qy = x - p[3][0], y - p[3][1]
            x, y = np.sqrt(qx * qx + qy * qy) * p[3][2], np.arctan2(qx, qy) * p[3][3]
        return x + st[2], y + st[3]

    def tex(i, a, b, bits):
        return sample(tx.get(i) if i >= 0 else None, a, b, bits)
    ax, ay = place(p[1], p[6][0])
    bx, by = place(p[2], p[6][1])
    na = tex(fx["textures"][1], ax + bl[..., 2], ay + bl[..., 2], 6)[..., 0] * 2
    nb = tex(fx["textures"][2], bx, by, 6)[..., 0] * 2
    s = tex(it["texture"], u * p[0][0] + p[0][2], v * p[0][1] + p[0][3], it["filter"])[..., 0]
    for n, k in ((na, p[5][0]), (nb, p[5][1])):
        m = max(k, 0)
        s = np.clip(s * (1 - m + m * n) + min(k, 0) * n, 0, 1)
    z = 1 - p[4][0] * bl[..., 0]
    w = np.maximum(p[4][1] * bl[..., 1], 1e-4)
    lo = z - w / 2
    y = ((s - lo) / w - lo) / w
    g = tex(fx["textures"][0], np.clip((s + p[4][3] - z) * p[4][2], 0, 1), np.zeros_like(s), 0)
    a = g[..., 3] * np.clip(y, 0, 1) * col[..., 3]
    a = a * (1 - p[6][2]) + p[6][2]
    rgb = np.clip(g[..., :3] * col[..., :3] * p[5][2], 0, 1) * a[..., None]
    return np.dstack([rgb, a * p[6][3]]), y >= 0.01


COMPARE = [lambda a, b: np.zeros_like(b, bool), np.less, np.equal, np.less_equal, np.greater, np.not_equal, np.greater_equal,
           lambda a, b: np.ones_like(b, bool)]


def draw(no, data, tx, W, H, listing):
    views, items, verts, fxs, verts3 = data
    screen = np.zeros((H, W, 4), np.float32)   # rows from the bottom
    stencil = np.zeros((H, W), np.uint8)
    for vi, view in enumerate(views):
        if view["target"]:
            continue
        x0, y0 = max(0, int(view["x"])), max(0, int(view["y"]))
        x1, y1 = min(W, int(view["x"] + view["w"])), min(H, int(view["y"] + view["h"]))
        if view["clear"] & 1:
            screen[y0:y1, x0:x1] = [*view["rgb"], 1]
        if view["clear"] & 2:
            stencil[y0:y1, x0:x1] = 0
        for k in range(view["first"], view["first"] + view["items"]):
            it = items[k]
            if listing:
                print("frame %d view %d item %d mode %d tex %s corners %d box %s ui stencil %08x" % (
                    no, vi, k, it["mode"], tx.keys.get(int(it["texture"]), it["texture"]), it["count"], [int(b) for b in it["box"]], it["uistencil"]))
            if it["mesh"]:
                continue
            flat = not (40 <= it["mode"] <= 50 or it["mode"] in (53, 54))
            vs = (verts if flat else verts3)[it["first"]:it["first"] + it["count"]]
            if flat:
                pts = vs["xy"].astype(np.float64)
            else:
                c = vs["xyzw"].astype(np.float64)
                pts = np.stack([(c[:, 0] / c[:, 3] + 1) * W / 2, (c[:, 1] / c[:, 3] + 1) * H / 2], 1)
            img = tx.get(int(it["texture"])) if it["texture"] >= 0 else None
            if it["texture"] >= 0 and img is None and it["mode"] < 52:
                continue
            for t in range(0, len(vs) - 2, 3):
                P = pts[t:t + 3]
                if not np.isfinite(P).all() or (not flat and (vs["xyzw"][t:t + 3, 3] <= 0).any()):
                    continue
                ax, ay = np.maximum(np.floor(P.min(0)).astype(int), [x0, y0])
                bx, by = np.minimum(np.ceil(P.max(0)).astype(int), [x1, y1])
                if ax >= bx or ay >= by:
                    continue
                X, Y = np.meshgrid(np.arange(ax, bx) + 0.5, np.arange(ay, by) + 0.5)
                den = (P[1, 1] - P[2, 1]) * (P[0, 0] - P[2, 0]) + (P[2, 0] - P[1, 0]) * (P[0, 1] - P[2, 1])
                if abs(den) < 1e-9:
                    continue
                l0 = ((P[1, 1] - P[2, 1]) * (X - P[2, 0]) + (P[2, 0] - P[1, 0]) * (Y - P[2, 1])) / den
                l1 = ((P[2, 1] - P[0, 1]) * (X - P[2, 0]) + (P[0, 0] - P[2, 0]) * (Y - P[2, 1])) / den
                L = np.stack([l0, l1, 1 - l0 - l1], -1)
                on = (L >= -1e-9).all(-1)
                if (np.sign(den) > 0):   # shared edges once, near enough
                    on &= (L > 1e-12).any(-1)
                if not on.any():
                    continue
                uv, col, bl = (L @ vs[f][t:t + 3].astype(np.float64) for f in ("uv", "color", "blend"))
                col, bl = col / 255, bl / 255
                S = stencil[ay:by, ax:bx]
                us = int(it["uistencil"])
                if us:
                    ref, rd, wr = us >> 8 & 255, us >> 16 & 255, us >> 24 & 255
                    on = on & COMPARE[us & 7](ref & rd, S & rd)
                if it["mode"] == 7:
                    on = on & (sample(img, uv[..., 0], uv[..., 1], 0)[..., 3] * col[..., 3] >= bl[..., 3] - 1e-6)
                    if us:
                        op = us >> 3 & 7
                        S[on] = (S[on] & (~wr & 255)) | ((ref if op == 2 else 0) & wr)
                    continue
                if it["mode"] >= 52:
                    out, keep = particle(tx, it, fxs[it["block"]], uv, col, bl)
                    on = on & keep
                else:
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]))
                    if it["mode"] == 5:
                        a = np.clip((c[..., 3] - bl[..., 0]) * bl[..., 1] * 63.75 + 0.5, 0, 1) * col[..., 3] * bl[..., 3]
                        out = np.dstack([col[..., :3] * a[..., None], a])
                    else:
                        c = c * col * (bl if flat else 1)
                        out = np.dstack([c[..., :3] * c[..., 3:], c[..., 3]])
                D = screen[ay:by, ax:bx]
                D[on] = (out + D * (1 - out[..., 3:]))[on]
    return Image.fromarray((np.clip(screen[::-1, :, :3], 0, 1) * 255 + 0.5).astype(np.uint8))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("dump")
    ap.add_argument("--textures", default="work/GameData/textures")
    ap.add_argument("--out", default=".")
    ap.add_argument("--frames", help="comma-separated, or a-b (default: all in the file)")
    ap.add_argument("--list", action="store_true", help="each item's line")
    ap.add_argument("--no-image", action="store_true")
    a = ap.parse_args()
    want = None
    if a.frames:
        want = range(int(a.frames.split("-")[0]), int(a.frames.split("-")[1]) + 1) if "-" in a.frames else [int(x) for x in a.frames.split(",")]
    tx = Textures(a.textures, a.dump + ".keys")
    for no, data in frames(a.dump):
        tx.pixels(no)
        if want is not None and no not in want:
            continue
        if a.no_image:
            modes = {}
            for it in data[1]:
                modes[int(it["mode"])] = modes.get(int(it["mode"]), 0) + 1
            print("frame", no, "views", len(data[0]), "modes", modes, "ui stencil", sum(1 for i in data[1] if i["uistencil"]))
            continue
        fn = os.path.join(a.out, "draw_%06d.png" % no)
        draw(no, data, tx, 1280, 720, a.list).save(fn)
        print(fn)


if __name__ == "__main__":
    sys.exit(main())
