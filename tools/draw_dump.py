#!/usr/bin/env python3
"""Draw the PC host's frame dumps to PNG: what the console's renderer is handed, drawn in software.

    U360_DUMP_DRAW=work/runs/x/frames.bin:60 host_native.exe ...     (every 60th frame, and frames.bin.keys)
    (and frames.bin.px, the pixels of textures made at run time, as the drawn frames had them)
    draw_dump.py work/runs/x/frames.bin --textures work/GameData/textures --out work/runs/x [--frames 60,120] [--list]

Items of the screen's views in order: sprites and canvas graphics (premultiplied over), distance-field text, UGUI's
masks in a stencil buffer (u360_item.uistencil) and the game's particle shader (modes 52 to 54: particle.frag and
particlepolar.frag, worked out here as they are written there). 3D items, the GPU's meshes too (u360_expand_mesh), go
through a depth buffer of the console's 24-bit steps, blended or cut out as their modes say. Not drawn: render textures'
views, the other effects (drawn as sprites). --textures takes a folder of .tex files or the console's CTEX0.PAK.
--fights lists the pixels where two items that write depth lie within --steps depth steps of each other: they flicker
as the view moves. --at x,y names every item that changes one pixel. --crop x0,y0,x1,y1 (rows from the top) draws that part alone.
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


def fnv64(key):
    h = 0xcbf29ce484222325
    for c in key.encode("utf-8"):
        h = ((h ^ c) * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF
    return h


class Pack:
    """The console's textures (CTEX0.PAK: tools/stage_console.py; its entries: tools/convert_console.py)."""
    def __init__(self, path):
        self.f = open(path, "rb")
        n = struct.unpack("<4s3I", self.f.read(16))[2]
        e = np.frombuffer(self.f.read(n * 24), "<u4").reshape(n, 6)
        self.at = {(int(a) << 32) | int(b): (int(o), int(s), int(z)) for a, b, o, s, z, _ in e}

    def get(self, key):
        import texture2ddecoder as td
        import lz4.block
        e = self.at.get(fnv64(key))
        if e is None:
            return None
        self.f.seek(e[0])
        d = self.f.read(e[1])
        if e[1] != e[2]:
            n = struct.unpack_from("<I", d)[0]
            sizes = struct.unpack_from("<%dI" % n, d, 4)
            at, out = 4 + 4 * n, []
            for i, s in enumerate(sizes):
                out.append(lz4.block.decompress(d[at:at + s], uncompressed_size=min(262144, e[2] - i * 262144)))
                at += s
            d = b"".join(out)
        kind, w, h = struct.unpack_from("<3I", d, 4)
        b = d[28:]
        if kind != 3:
            b = (td.decode_bc1 if kind == 1 else td.decode_bc3)(b, w, h)
        return np.frombuffer(b, np.uint8, w * h * 4).reshape(h, w, 4)[..., [2, 1, 0, 3]]


class Textures:
    def __init__(self, folder, keys):
        self.folder, self.mem, self.keys = folder, {}, {}
        self.pack = Pack(folder) if folder.upper().endswith(".PAK") else None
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
        if self.pack:
            img = self.pack.get(self.keys.get(i, "?"))
        elif os.path.exists(p):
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


def draw(no, data, tx, W, H, listing, crop=None, fights=0, at=None):
    views, items, verts, fxs, verts3 = data
    screen = np.zeros((H, W, 4), np.float32)   # rows from the bottom
    stencil = np.zeros((H, W), np.uint8)
    depth = np.ones((H, W), np.float64)
    owner = np.full((H, W), -1, np.int32)   # the item whose depth is there
    pairs = {}
    for vi, view in enumerate(views):
        if view["target"]:
            continue
        x0, y0 = max(0, int(view["x"])), max(0, int(view["y"]))
        x1, y1 = min(W, int(view["x"] + view["w"])), min(H, int(view["y"] + view["h"]))
        if crop:
            x0, y0, x1, y1 = max(x0, crop[0]), max(y0, H - crop[3]), min(x1, crop[2]), min(y1, H - crop[1])
        if view["clear"] & 1:
            screen[y0:y1, x0:x1] = [*view["rgb"], 1]
        if view["clear"] & 2:
            stencil[y0:y1, x0:x1] = 0
            depth[y0:y1, x0:x1] = 1
            owner[y0:y1, x0:x1] = -1
        for k in range(view["first"], view["first"] + view["items"]):
            it = items[k]
            if listing:
                print("frame %d view %d item %d mode %d tex %s corners %d box %s ui stencil %08x" % (
                    no, vi, k, it["mode"], tx.keys.get(int(it["texture"]), it["texture"]), it["count"], [int(b) for b in it["box"]], it["uistencil"]))
            flat = not (40 <= it["mode"] <= 50 or it["mode"] in (53, 54, 55))
            vs = (verts if flat else verts3)[it["first"]:it["first"] + it["count"]]
            if flat:
                pts = vs["xy"].astype(np.float64)
            else:
                c = vs["xyzw"].astype(np.float64)
                with np.errstate(all="ignore"):
                    pts = np.stack([(c[:, 0] / c[:, 3] + 1) * W / 2, (c[:, 1] / c[:, 3] + 1) * H / 2], 1)
                    zs = ((c[:, 2] + c[:, 3]) * 0.5) / c[:, 3]
                    iw = 1 / c[:, 3]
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
                writes = it["mode"] in (40, 42, 45, 54)
                if not flat:
                    Z = np.round((L @ zs[t:t + 3]) * 16777215) / 16777215   # D24
                    old = depth[ay:by, ax:bx]
                    near = on & (np.abs(Z - old) * 16777215 <= fights) & (owner[ay:by, ax:bx] >= 0) if fights and writes else None
                    on = on & (Z <= old) & (Z >= 0)
                    L = L * iw[t:t + 3]   # perspective-correct
                    L = L / L.sum(-1, keepdims=True)
                    if not on.any() and near is None:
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
                if it["mode"] == 55:
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]))
                    out = np.dstack([c[..., :3] * col[..., :3] * c[..., 3:] ** 3, np.zeros_like(c[..., 3])])
                elif it["mode"] >= 52:
                    out, keep = particle(tx, it, fxs[it["block"]], uv, col, bl)
                    on = on & keep
                else:
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]))
                    if it["mode"] == 5:
                        a = np.clip((c[..., 3] - bl[..., 0]) * bl[..., 1] * 63.75 + 0.5, 0, 1) * col[..., 3] * bl[..., 3]
                        out = np.dstack([col[..., :3] * a[..., None], a])
                    elif it["mode"] == 44:
                        a = np.clip((c[..., 3] - bl[..., 0]) * bl[..., 1] * 63.75 + 0.5, 0, 1) * col[..., 3]
                        out = np.dstack([col[..., :3] * a[..., None], a])
                    else:
                        c = c * col * (bl if flat else 1)
                        out = np.dstack([c[..., :3] * c[..., 3:], c[..., 3]])
                        if it["mode"] in (42, 50):
                            keep = c[..., 3] >= bl[..., 3]
                            on = on & keep
                            if near is not None:
                                near = near & keep
                            out = np.dstack([c[..., :3] + bl[..., :3], np.ones_like(c[..., 3])])
                        elif it["mode"] == 40:
                            out = np.dstack([out[..., :3], np.ones_like(c[..., 3])])
                        elif it["mode"] == 43:
                            out[..., 3] = 0
                if not flat and near is not None and near.any():
                    for o, n in zip(*np.unique(owner[ay:by, ax:bx][near], return_counts=True)):
                        if o != k:
                            pairs[(int(o), k)] = pairs.get((int(o), k), 0) + int(n)
                if not flat and writes:
                    depth[ay:by, ax:bx][on] = Z[on]
                    owner[ay:by, ax:bx][on] = k
                D = screen[ay:by, ax:bx]
                D[on] = (out + D * (1 - out[..., 3:]))[on]
                if at and ax <= at[0] < bx and ay <= H - 1 - at[1] < by and on[H - 1 - at[1] - ay, at[0] - ax]:
                    p = (H - 1 - at[1] - ay, at[0] - ax)
                    print("frame %d at %d,%d: item %d mode %d tex %s corner %d colour %s blend %s drew %s: now %s" % (
                        no, at[0], at[1], k, it["mode"], tx.keys.get(int(it["texture"]), it["texture"]), t, np.round(col[p], 3).tolist(), np.round(bl[p], 3).tolist(),
                        np.round(out[p], 3).tolist(), np.round(D[p], 3).tolist()))
    for (o, k), n in sorted(pairs.items(), key=lambda x: -x[1])[:40]:
        print("frame %d: %d pixels where items %d (%s, mode %d) and %d (%s, mode %d) lie within %d depth steps" % (
            no, n, o, tx.keys.get(int(items[o]["texture"]), "-"), items[o]["mode"], k, tx.keys.get(int(items[k]["texture"]), "-"), items[k]["mode"], fights))
    if crop:
        screen = screen[H - crop[3]:H - crop[1], crop[0]:crop[2]]
    return Image.fromarray((np.clip(screen[::-1, :, :3], 0, 1) * 255 + 0.5).astype(np.uint8))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("dump")
    ap.add_argument("--textures", default="work/GameData/textures")
    ap.add_argument("--out", default=".")
    ap.add_argument("--frames", help="comma-separated, or a-b (default: all in the file)")
    ap.add_argument("--list", action="store_true", help="each item's line")
    ap.add_argument("--no-image", action="store_true")
    ap.add_argument("--crop", help="x0,y0,x1,y1 of the screen, from its top left")
    ap.add_argument("--at", help="x,y from the top left: each item that changes this pixel, in order (only its surroundings are drawn)")
    ap.add_argument("--fights", action="store_true")
    ap.add_argument("--steps", type=int, default=4)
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
        if a.at:
            x, y = (int(v) for v in a.at.split(","))
            draw(no, data, tx, 1280, 720, False, [x, y, x + 1, y + 1], 0, (x, y))
            continue
        fn = os.path.join(a.out, "draw_%06d.png" % no)
        draw(no, data, tx, 1280, 720, a.list, [int(x) for x in a.crop.split(",")] if a.crop else None, a.steps if a.fights else 0).save(fn)
        print(fn)


if __name__ == "__main__":
    sys.exit(main())
