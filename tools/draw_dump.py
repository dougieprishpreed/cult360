#!/usr/bin/env python3
"""Draw the PC host's frame dumps to PNG: what the console's renderer is handed, drawn in software.

    U360_DUMP_DRAW=work/runs/x/frames.bin:60 host_native.exe ...     (every 60th frame, and frames.bin.keys)
    (and frames.bin.px, the pixels of textures made at run time, as the drawn frames had them)
    draw_dump.py work/runs/x/frames.bin --textures work/GameData/textures --out work/runs/x [--frames 60,120] [--list]

Items of the screen's views in order: sprites and canvas graphics (premultiplied over), distance-field text, UGUI's
masks in a stencil buffer (u360_item.uistencil) and the game's particle shader (modes 52 to 54: particle.frag and
particlepolar.frag, worked out here as they are written there). 3D items, the GPU's meshes too (u360_expand_mesh), go
through a depth buffer of the console's 24-bit steps, blended or cut out as their modes say. Render textures' views are
drawn too, and sampled by what draws them after; the scene program's items (modes 56 to 59: scene.frag, scenelong.frag), the
light shapes (61 to 65) and the colour grade (60) are worked out here as their shaders are written. Not drawn: the other
effects (drawn as sprites). --plain puts the picture up ungraded, --mask its light mask. --textures takes a folder of .tex files or the console's CTEX0.PAK.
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


SCENE = np.dtype([("o", "f4", 40)])   # u360_scene.vert's varyings
RT_BASE = 0x40000000


def frames(path):
    size = [t.itemsize for t in (VIEW, ITEM, VERT, FX, VERT3)]
    with open(path, "rb") as f:
        while True:
            h = f.read(28)
            if len(h) < 28:
                return
            no, length, nv, ni, nx, nf, n3 = struct.unpack("<7I", h)
            plain = 20 + sum(n * s for n, s in zip((nv, ni, nx, nf, n3), size))
            ns = struct.unpack("<I", f.read(4))[0] if length != plain else 0   # the older dumps: no scene program
            yield no, [np.frombuffer(f.read(n * t.itemsize), t) for n, t in ((nv, VIEW), (ni, ITEM), (nx, VERT), (nf, FX), (n3, VERT3), (ns, SCENE))]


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


def texel(img, u, v, wrap=False):
    """The nearest texel, held at the edges or repeating."""
    h, w = img.shape[:2]
    x, y = np.floor(u * w).astype(np.int64), np.floor(v * h).astype(np.int64)
    return img[y % h, x % w] if wrap else img[np.clip(y, 0, h - 1), np.clip(x, 0, w - 1)]


def room(tx, it, fx, uv, depth):
    """room.frag: the picture with the fill lights in its alpha, the sun's shadows and the clouds', exposed, to be graded."""
    p = fx["v"].reshape(7, 4).astype(np.float64)
    ground = tx.get(int(fx["textures"][2]))
    c = sample(tx.get(int(it["texture"])), uv[..., 0], uv[..., 1], 0)
    d = texel(depth, uv[..., 0], uv[..., 1])
    d = np.where(d >= 0.99999, np.minimum(-(p[3][0] * uv[..., 0] + p[3][1] * uv[..., 1] + p[3][3]) / p[3][2], 1), d)
    q = np.dstack([uv[..., 0], uv[..., 1], d, np.ones_like(d)])
    k = 1 / (q @ p[2])
    fill = np.dstack([(q @ p[0]) * k, (q @ p[1]) * k])
    e = (q @ p[3]) * k
    own = fill + p[4][:2] * e[..., None]
    at = own + p[4][2:] * e[..., None]
    h = np.maximum(e, 0) + 0.025
    l = at * 512 - 0.5
    f = l - np.floor(l)
    b = (np.floor(l) + 0.5) / 512
    g = [np.clip((sample(ground, b[..., 0] + ox / 512, b[..., 1] + oy / 512, 0)[..., 1] - h) * 32, 0, 1) for oy in (0, 1) for ox in (0, 1)]
    s = (g[0] + (g[1] - g[0]) * f[..., 0]) * (1 - f[..., 1]) + (g[2] + (g[3] - g[2]) * f[..., 0]) * f[..., 1]
    y = np.clip(sample(ground, own[..., 0], own[..., 1], 0)[..., 0] * 2, 0, 1) * np.clip(1 - k * p[5][3], 0, 1)
    m = np.minimum(c[..., 3] + sample(ground, fill[..., 0], fill[..., 1], 0)[..., 3], 1)
    shade = (1 - p[5][:3] * s[..., None]) * (1 - p[6][:3] * y[..., None])
    shade = shade + (1 - shade) * np.clip((np.ptp(c[..., :3], 2) - 0.52) * 5, 0, 1)[..., None]
    return np.dstack([c[..., :3] * shade * p[6][3], m]).astype(np.float32)


def paper(tx, it, fx, uv):
    """paper.frag"""
    p = fx["v"].reshape(7, 4)
    first, second, tile = (tx.get(int(i)) for i in fx["textures"])
    c = sample(tx.get(int(it["texture"])), uv[..., 0], uv[..., 1], 0)[..., :3]
    u, v = uv[..., 0] * p[0][0], uv[..., 1] * p[0][1]
    n = texel(tile, u + p[0][2], v + p[0][3], True)[..., :3] * 2 - 1
    row = texel(tile, u, v, True)[..., 3] * p[1][2]
    lum = c @ np.array([0.2126, 0.7152, 0.0722])
    i = np.clip(np.clip(c + c * n * (p[1][0] * (1 - p[1][1] * np.sqrt(np.maximum(lum, 1e-6))))[..., None], 0, 1) * 16, 0.5, 15.5)
    x, y = np.floor(i[..., 0]) / 16 + i[..., 2] / 256, row + i[..., 1] * p[2][0]
    a, b = texel(first, x, y)[..., :3], texel(second, x, y)[..., :3]
    return np.dstack([c + (a + (b - a) * p[1][3] - c) * p[2][1], np.ones_like(x)])


def uilines(tx, it, fx, uv, col, bl, px, py):
    """uilines.frag; px, py: gl_FragCoord."""
    p = fx["v"].reshape(7, 4)
    noise, lines, mask = (tx.get(int(i)) if i >= 0 else None for i in fx["textures"])
    sx, sy = px * p[0][0], 1 - py * p[0][1]
    bx, by = sx * 0.5 + 0.5, sy * 0.5 + 0.5
    n = sample(noise, (bx + p[0][2]) * p[0][3], (by + p[0][2]) * p[0][3], 6)
    t = sample(lines, bx * n[..., 0] * p[1][0], by * n[..., 1] * p[1][0], 6)
    def wave(x):
        y = (x * 0.63661977 + 0.5) % 1.0 * 2 - 1
        return 4 * y * (1 - np.abs(y))
    u, v = uv[..., 0], uv[..., 1]
    wu, wv = wave(u * p[1][2] + p[1][3]), wave(v * p[1][2] + p[1][3] + 0.39269908)
    shape = sample(tx.get(int(it["texture"])), u + (wu - u) * p[1][1], v + (wv - v) * p[1][1], 0)[..., 3]
    a = t[..., 3] * shape * shape * col[..., 3] * sample(mask, sx, sy, 0)[..., 0]
    c = col[..., :3]
    rgb = c + (c * t[..., :3] - c) * np.clip(c[..., 0:1], 0, 0.5)
    return np.dstack([rgb * a[..., None], a])


def simplex(x, y):
    """logo.frag's snoise."""
    m289 = lambda a: a - np.floor(a / 289.0) * 289.0
    perm = lambda a: m289((a * 34.0 + 1.0) * a)
    s = (x + y) * 0.366025403784439
    i, j = np.floor(x + s), np.floor(y + s)
    t = (i + j) * 0.211324865405187
    x0, y0 = x - i + t, y - j + t
    a = (x0 > y0).astype(np.float64)
    xs = [x0, x0 + 0.211324865405187 - a, x0 - 0.577350269189626]
    ys = [y0, y0 + 0.211324865405187 - (1 - a), y0 - 0.577350269189626]
    i, j = m289(i), m289(j)
    n = 0.0
    for k, (di, dj) in enumerate(((0, 0), (a, 1 - a), (1, 1))):
        p = perm(perm(j + dj) + i + di)
        m = np.maximum(0.5 - xs[k] ** 2 - ys[k] ** 2, 0) ** 4
        g = 2 * ((p * 0.024390243902439) % 1.0) - 1
        h = np.abs(g) - 0.5
        a0 = g - np.floor(g + 0.5)
        n = n + m * (1.79284291400159 - 0.85373472095314 * (a0 * a0 + h * h)) * (a0 * xs[k] + h * ys[k])
    return 130.0 * n


def logo(img, it, uv, col, bl, px, py):
    """logo.frag: the Massive Monster logo by the screen, the title's (a height of -1) by its own uv."""
    p = it["params"]
    own = p[15] <= 0
    t = sample(img, uv[..., 0], uv[..., 1], 0)
    sy = uv[..., 1] if own else 1 - py * p[15]
    n = simplex((uv[..., 0] if own else px) * p[8] + p[10], sy * p[9] + p[10]) * 0.5 + 0.5
    pw = np.maximum(sy + p[11], 1e-6) ** p[12]
    s = np.clip((pw * (1 - n) - p[13]) * p[14], 0, 1)
    s = (s * s * (3 - 2 * s))[..., None]
    pw = pw[..., None]
    under, over = np.minimum(s * pw, 1), 1 - pw * s
    lum = np.array([0.299, 0.587, 0.114])
    if own:
        top, low = np.clip(over * p[0:3] * t[..., :3], 0, 1), ((t[..., :3] * p[4:7]) @ lum)[..., None]
    else:
        top, low = np.clip(over * p[0:3], 0, 1), p[4:7]
    a = t[..., 3:] * (1 if own else t[..., :1]) * col[..., 3:] * bl[..., 3:]
    return np.dstack([np.clip(under * low + top, 0, 1) * col[..., :3] * bl[..., :3] * a, a])


def goop(tx, it, fx, uv, col, bl):
    """goop.frag"""
    p = fx["v"].reshape(7, 4).astype(np.float64)
    look = lambda i, x, y, f: sample(tx.get(int(fx["textures"][i])), x, y, f)
    u, v = uv[..., 0], uv[..., 1]
    ax, ay = u * p[0][0] + p[0][2], v * p[0][1] + p[0][3]
    n = (simplex(ax * p[1][0], ay * p[1][0]) * 0.5 + 0.5)[..., None]
    push = (look(1, ax, ay, 6)[..., :2] + n) * (p[1][1] - col[..., 3:] * p[1][2])
    qx, qy = u + push[..., 0] - p[2][0], v + push[..., 1] - p[2][1]
    s = look(0, p[2][0] + qx * p[2][2] + qy * p[2][3], p[2][1] + qy * p[2][2] - qx * p[2][3], 0)
    a = np.clip((0.1 - s[..., :1]) * 10, 0, 1)
    own = sample(tx.get(int(it["texture"])), uv[..., 0] * p[4][0] + p[4][2], uv[..., 1] * p[4][1] + p[4][3], int(it["filter"]) & 7)[..., 3:]
    a = a * a * (3 - 2 * a) * col[..., 3:] * p[1][3] * (1 + (own - 1) * p[5][0])
    a = np.minimum(a, p[3][3])
    return np.dstack([(s[..., :3] * col[..., :3] * p[1][3] + p[3][:3]) * a * a, a]), np.ones(u.shape, bool)


def trail(tx, it, fx, uv, col, bl):
    """trail.frag"""
    p = fx["v"].reshape(7, 4).astype(np.float64)
    m = sample(tx.get(int(fx["textures"][0])), uv[..., 0] * p[0][0] + p[0][2], uv[..., 1] * p[0][1] + p[0][3], 0)
    n = sample(tx.get(int(fx["textures"][1])), uv[..., 0] * p[1][0] + p[1][2], uv[..., 1] * p[1][1] + p[1][3], 6)[..., 0]
    x = (m[..., 0] + (m[..., 3] - m[..., 0]) * p[5][3]) * col[..., 3] - n * p[2][0] + p[2][1]
    s = np.clip(x / p[2][1], 0, 1)
    s = (s * s * (3 - 2 * s))[..., None]
    c = p[3] * s * col
    c = c + (p[4] - c) * ((x >= p[2][1]) * p[4][3])[..., None]
    on = np.minimum(x, c[..., 3] - p[2][2]) >= 0
    rgb = c[..., :3] * col[..., :3] * p[2][3]
    by = c[..., 3:] + (rgb - c[..., 3:]) * p[5][1]
    return np.dstack([rgb * (by + (1 - by) * p[5][0]), c[..., 3] * p[5][2]]), on


def particle(tx, it, fx, uv, col, bl):
    if fx["v"][24] < -1.5:
        return trail(tx, it, fx, uv, col, bl)
    if fx["v"][24] < 0:
        return goop(tx, it, fx, uv, col, bl)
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


def soft(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def scene(img, filt, o, px, py):
    """scene.frag, and scenelong.frag (the filter's bit 6): the colour premultiplied, and where it is kept. px, py: gl_FragCoord."""
    t = sample(img, o[..., 4], o[..., 5], filt & 7)
    c = t * o[..., 0:4]
    a = c[..., 3]
    keep = a >= o[..., 6]
    rgb = c[..., :3]
    if filt & 64:
        gx, gy = px * o[..., 37] - o[..., 32], py * o[..., 37] - o[..., 33]
        near = soft((2 * np.sqrt(np.maximum(gx * gx + gy * gy, 1e-9)) - o[..., 35]) * o[..., 34])
        f = np.minimum(near + np.clip(o[..., 38], 0, 1), 1) * np.clip(o[..., 30], 0, 1)

        def two(x, y):
            x, y = np.floor(x), np.floor(y)
            return (x * 0.5 + y * y * 0.75) % 1.0
        bayer = (4 * two(px * 0.5, py * 0.5) + 16 * two(px, py) + 1) / 17
        keep &= (1 + (a * f - bayer - 1) * o[..., 36] >= 0) & (o[..., 31] >= 0)
        rgb = rgb + ((rgb @ np.array([0.299, 0.587, 0.114]))[..., None] - rgb) * o[..., 15:16]
    rgb = (rgb * o[..., 11:12] + o[..., 8:11] * t[..., 3:]) * o[..., 12:15]
    if filt & 64:
        wave = lambda x: soft(np.abs((x - 0.25) % 1.0 * 2 - 1))
        k = soft(o[..., 16] - 0.5 * o[..., 19] * wave(o[..., 17]))
        rgb = rgb + (o[..., 20:23] - rgb) * ((1 - k) * o[..., 23])[..., None]
        b = soft(o[..., 16] - 3 * o[..., 19] * wave(o[..., 18]))
        far = o[..., 20:23] + (rgb - o[..., 20:23]) * (0.2 + 0.2 * b)[..., None]
        d = soft((np.sqrt(np.maximum((o[..., 24:27] ** 2).sum(-1), 1e-9)) - o[..., 28]) * o[..., 29])
        rgb = rgb + (far - rgb) * (d * o[..., 27])[..., None]
    return np.dstack([rgb * (a + (1 - a) * o[..., 7])[..., None], a]), keep


def volume(img, o):
    """volume.frag"""
    w = np.maximum(o[..., 10], 1e-4)
    x, y = o[..., 8] / w * 0.5 + 0.5, o[..., 9] / w * 0.5 + 0.5
    k = sample(img, o[..., 4], np.zeros_like(x), 0)[..., 0] * soft(y * 3.0303) * soft(x * 5) * soft(5 - x * 5) * np.clip(o[..., 5], 0, 1) * o[..., 6]
    return np.dstack([o[..., 0:3] * k[..., None], k])


def grade(img, tables, uv, gain=1.0):
    """grade.frag; uv None: of img's pixels as they are (room.frag's)"""
    p = img if uv is None else sample(img, uv[..., 0], uv[..., 1], 0) * np.array([gain, gain, gain, 1.0])
    c = np.minimum(p, 0.999)
    x = c[..., 0] * 0.030273438 + 0.00048828125 + np.floor(c[..., 2] * 31 + 0.5) / 32
    y = (c[..., 1] * 0.96875 + 0.015625) * 0.5
    dark, lit = sample(tables, x, y, 0)[..., :3], sample(tables, x, y + 0.5, 0)[..., :3]
    return np.dstack([(dark + (lit - dark) * p[..., 3:]) * np.maximum(p[..., :3], 1), np.ones_like(x)])


COMPARE = [lambda a, b: np.zeros_like(b, bool), np.less, np.equal, np.less_equal, np.greater, np.not_equal, np.greater_equal,
           lambda a, b: np.ones_like(b, bool)]


def clipped(vs, own):
    """An item's triangles cut at the near plane (z + w = 0) as the GPU does it: one that passes behind the eye was left
    out whole (the stone path's long ones, under the player's feet: a hole in the picture that no screen shows)."""
    c = vs["xyzw"].astype(np.float64)
    d = c[:, 2] + c[:, 3]
    n = len(vs) // 3
    behind = (d[:n * 3].reshape(n, 3) < 0)
    cut = np.nonzero(behind.any(1) & ~behind.all(1))[0]
    if not len(cut):
        return vs, own
    def mix(a, i, j, t):
        o = a[i:i + 1].copy()
        for f in a.dtype.names or ():
            v = a[f][i] + (a[f][j].astype(np.float64) - a[f][i]) * t
            o[f] = np.round(v) if a.dtype[f].base.kind in "iu" else v
        return o if a.dtype.names else (a[i:i + 1] + (a[j:j + 1].astype(np.float64) - a[i:i + 1]) * t).astype(a.dtype)
    gone = set(cut.tolist())
    va, oa = [], []
    for t in range(n):   # in their order: blended ones lie over each other
        if t not in gone:
            va.append(vs[t * 3:t * 3 + 3])
            if own is not None:
                oa.append(own[t * 3:t * 3 + 3])
            continue
        vp, op = [], []
        for e in range(3):
            i, j = t * 3 + e, t * 3 + (e + 1) % 3
            if d[i] >= 0:
                vp.append(vs[i:i + 1])
                op.append(own[i:i + 1] if own is not None else None)
            if (d[i] >= 0) != (d[j] >= 0):
                k = d[i] / (d[i] - d[j])
                vp.append(mix(vs, i, j, k))
                op.append(mix(own, i, j, k) if own is not None else None)
        for e in range(1, len(vp) - 1):
            va += [vp[0], vp[e], vp[e + 1]]
            if own is not None:
                oa += [op[0], op[e], op[e + 1]]
    return np.concatenate(va), (np.concatenate(oa) if own is not None else None)


def draw(no, data, tx, SW, SH, listing, crop=None, fights=0, at=None, show=None):
    views, items, verts, fxs, verts3, scenes = data
    canvases = {}
    pairs = {}
    for vi, view in enumerate(views):
        target = int(view["target"])
        W, H = (int(view["tw"]), int(view["th"])) if target else (SW, SH)
        if target not in canvases:   # colour (rows from the bottom), stencil, depth, the item whose depth is there
            canvases[target] = (np.zeros((H, W, 4), np.float32), np.zeros((H, W), np.uint8), np.ones((H, W), np.float64), np.full((H, W), -1, np.int32))
            tx.mem[RT_BASE + target] = canvases[target][0]
        screen, stencil, depth, owner = canvases[target]
        x0, y0 = max(0, int(view["x"])), max(0, int(view["y"]))
        x1, y1 = min(W, int(view["x"] + view["w"])), min(H, int(view["y"] + view["h"]))
        if crop and (W, H) == (SW, SH):
            x0, y0, x1, y1 = max(x0, crop[0]), max(y0, H - crop[3]), min(x1, crop[2]), min(y1, H - crop[1])
        if view["clear"] & 1:
            screen[y0:y1, x0:x1] = [*view["rgb"], view["a"] if target else 1]
        if view["clear"] & 2:
            stencil[y0:y1, x0:x1] = 0
            depth[y0:y1, x0:x1] = 1
            owner[y0:y1, x0:x1] = -1
        for k in range(view["first"], view["first"] + view["items"]):
            it = items[k]
            if listing:
                print("frame %d view %d item %d mode %d tex %s corners %d box %s ui stencil %08x" % (
                    no, vi, k, it["mode"], tx.keys.get(int(it["texture"]), it["texture"]), it["count"], [int(b) for b in it["box"]], it["uistencil"]))
            mode = int(it["mode"])
            flat = not (40 <= mode <= 50 or 53 <= mode <= 59 or 61 <= mode <= 65 or mode == 67 or 70 <= mode <= 72 or mode in (74, 75))
            own = scenes["o"][it["block"]:it["block"] + it["count"]] if 56 <= mode <= 62 and mode != 60 or mode == 67 else None
            vs = (verts if flat else verts3)[it["first"]:it["first"] + it["count"]]
            if flat:
                pts = vs["xy"].astype(np.float64)
            else:
                vs, own = clipped(vs, own)
                c = vs["xyzw"].astype(np.float64)
                with np.errstate(all="ignore"):
                    pts = np.stack([(c[:, 0] / c[:, 3] + 1) * W / 2, (c[:, 1] / c[:, 3] + 1) * H / 2], 1)
                    zs = ((c[:, 2] + c[:, 3]) * 0.5) / c[:, 3]
                    iw = 1 / c[:, 3]
            img = tx.get(int(it["texture"])) if it["texture"] >= 0 else None
            if it["texture"] >= 0 and img is None and (it["mode"] < 52 or it["mode"] > 54):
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
                writes = it["mode"] in (40, 42, 45, 54, 56, 59)
                if not flat:
                    Z = np.round((L @ zs[t:t + 3]) * 16777215) / 16777215   # D24
                    old = depth[ay:by, ax:bx]
                    near = on & (np.abs(Z - old) * 16777215 <= fights) & (owner[ay:by, ax:bx] >= 0) if fights and writes else None
                    on = on & ((Z <= old) | (mode in (63, 64, 67, 70, 71, 72) or (mode == 53 and fxs[it["block"]]["v"][24] < -1.5))) & (Z >= 0)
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
                D = screen[ay:by, ax:bx]
                if mode == 67:
                    o = L @ own[t:t + 3].astype(np.float64)
                    on = on & (sample(img, o[..., 4], o[..., 5], int(it["filter"]) & 7)[..., 3] * o[..., 3] >= o[..., 1])
                    D[on, 1] = np.maximum(D[..., 1], np.round(o[..., 0] * 255) / 255)[on]
                    continue
                if own is not None:
                    o = L @ own[t:t + 3].astype(np.float64)
                    if mode < 60:
                        out, keep = scene(img, int(it["filter"]), o, X, Y if target else H - Y)
                        on = on & keep
                        if near is not None:
                            near = near & keep
                        if mode < 58:
                            D[on] = out[on]
                    else:
                        out = volume(img, o)
                        if mode == 61:
                            out[..., 3] = 0
                        else:
                            D[on, 3] = np.minimum(D[..., 3] + out[..., 3], 1)[on]
                elif mode == 60:
                    out = grade(img, tx.get(int(it["textures"][0])), uv, float((col * bl)[..., 0].max()) / 0.3)
                    if show:
                        out = np.dstack([sample(img, uv[..., 0], uv[..., 1], 0)[..., {"plain": [0, 1, 2], "mask": [3, 3, 3]}[show]], np.ones_like(X)])
                elif mode == 66:
                    c = room(tx, it, fxs[it["block"]], uv, canvases[int(it["texture"]) - RT_BASE][2])
                    out = grade(c, tx.get(int(it["textures"][0])), None)
                    if show:
                        out = np.dstack([c[..., {"plain": [0, 1, 2], "mask": [3, 3, 3]}[show]], np.ones_like(X)])
                elif mode == 68:
                    out = paper(tx, it, fxs[it["block"]], uv)
                elif mode == 69:
                    out = uilines(tx, it, fxs[it["block"]], uv, col, bl, X, Y if target else H - Y)
                elif mode in (63, 64, 65):
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]) & 7)
                    if mode == 65:
                        c = c * col
                        D[on, :3] = np.clip(2 * D[..., :3] * np.clip(0.5 - 0.5 * c[..., 3:] + c[..., :3] * c[..., 3:], 0, 1), 0, 1)[on]
                    else:
                        D[on, 3] = 0 if mode == 64 else np.minimum(D[..., 3] + np.clip(c[..., 0] * c[..., 3] * col[..., 3] * 2, 0, 1), 1)[on]
                    out = c
                elif mode in (74, 75):
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]) & 7) * col
                    on = on & (c[..., 3] >= 0.5)
                    r = np.minimum(c[..., 0] * 1.15, 1)
                    if mode == 74:
                        D[on, 1:3] = np.clip(r[..., None] - D[..., 1:3], 0, 1)[on]
                    else:
                        D[on, 0] = r[on]
                        D[on, 3] = 1
                    out = c
                elif mode in (70, 71, 72):
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]) & 7) * col * 2
                    s, a = c[..., :3], c[..., 3:]
                    if mode == 72:
                        out = np.dstack([np.maximum(s * 2 - 1, 0) * a * bl[..., :1], np.zeros_like(X)])
                    else:
                        m = np.maximum(np.minimum(s, 1 - s), 0) if mode == 71 else s
                        D[on, :3] = np.clip(2 * D[..., :3] * np.clip(0.5 + m * a, 0, 1), 0, 1)[on]
                        out = c
                elif mode == 73:
                    p = it["params"]
                    w = 2 * np.pi * (uv * p[5] + p[6])
                    u = uv + (np.dstack([np.cos(w[..., 0]), np.sin(w[..., 1])]) - uv) * p[4]
                    c = sample(img, u[..., 0], u[..., 1], int(it["filter"]) & 7) * col * bl
                    rgb = c[..., :3] + (c[..., :3].mean(axis=2, keepdims=True) - c[..., :3]) * p[7]
                    out = np.dstack([(rgb + (np.asarray(p[0:3]) - rgb) * p[3]) * c[..., 3:], c[..., 3:]])
                elif mode == 51:
                    out = logo(img, it, uv, col, bl, X, Y)
                elif it["mode"] == 55:
                    c = sample(img, uv[..., 0], uv[..., 1], int(it["filter"]))
                    out = np.dstack([c[..., :3] * col[..., :3] * c[..., 3:] ** 3, np.zeros_like(c[..., 3])])
                elif 52 <= it["mode"] <= 54:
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
                if mode not in (56, 57, 62, 63, 64, 65, 70, 71, 74, 75):
                    D[on] = np.clip(out + D * (1 - out[..., 3:]), 0, 1)[on]
                if at and ax <= at[0] < bx and ay <= H - 1 - at[1] < by and on[H - 1 - at[1] - ay, at[0] - ax]:
                    p = (H - 1 - at[1] - ay, at[0] - ax)
                    print("frame %d at %d,%d: item %d mode %d tex %s corner %d colour %s blend %s drew %s: now %s" % (
                        no, at[0], at[1], k, it["mode"], tx.keys.get(int(it["texture"]), it["texture"]), t, np.round(col[p], 3).tolist(), np.round(bl[p], 3).tolist(),
                        np.round(out[p], 3).tolist(), np.round(D[p], 3).tolist()))
    for (o, k), n in sorted(pairs.items(), key=lambda x: -x[1])[:40]:
        print("frame %d: %d pixels where items %d (%s, mode %d) and %d (%s, mode %d) lie within %d depth steps" % (
            no, n, o, tx.keys.get(int(items[o]["texture"]), "-"), items[o]["mode"], k, tx.keys.get(int(items[k]["texture"]), "-"), items[k]["mode"], fights))
    screen, H = canvases[0][0], SH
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
    ap.add_argument("--plain", action="store_true", help="a graded picture as it is before the grade")
    ap.add_argument("--mask", action="store_true", help="a graded picture's light mask")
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
        draw(no, data, tx, 1280, 720, a.list, [int(x) for x in a.crop.split(",")] if a.crop else None, a.steps if a.fights else 0,
             show="mask" if a.mask else "plain" if a.plain else None).save(fn)
        print(fn)


if __name__ == "__main__":
    sys.exit(main())
