#!/usr/bin/env python3
"""What the game's shaders do: properties, pass states and their Direct3D 11 programs, disassembled.

    shader_dump.py --game <game folder> --out <folder> [--name <regex>] [--asm]

Writes one text file per shader name matching --name: its properties with defaults, tags, every pass's blend, depth,
cull, stencil and colour mask, and with --asm the disassembly (Windows' own d3dcompiler_47.dll) of the pixel and
vertex programs of the first copy found. The port's shaders are written against these; the output is derived from
the player's game and stays out of the repository. Reads the game folder only.
"""
import argparse
import ctypes
import os
import re
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

COMP = ["Disabled", "Never", "Less", "Equal", "LEqual", "Greater", "NotEqual", "GEqual", "Always"]
OPS = ["Keep", "Zero", "Replace", "IncrSat", "DecrSat", "Invert", "IncrWrap", "DecrWrap"]


def val(x, names=None):
    if not isinstance(x, dict):
        return "?"
    n = x.get("name") or "<noninit>"
    if n != "<noninit>":
        return "@" + n
    v = x.get("val", 0.0)
    if names and float(v).is_integer() and 0 <= int(v) < len(names):
        return names[int(v)]
    return "%g" % v


def disassemble(code):
    d3d = ctypes.WinDLL("d3dcompiler_47.dll")
    blob = ctypes.c_void_p()
    if d3d.D3DDisassemble(code, ctypes.c_size_t(len(code)), 0, None, ctypes.byref(blob)) != 0 or not blob:
        return "(not disassembled)"
    vt = ctypes.cast(ctypes.cast(blob, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
    ptr = ctypes.WINFUNCTYPE(ctypes.c_void_p, ctypes.c_void_p)(vt[3])(blob)
    size = ctypes.WINFUNCTYPE(ctypes.c_size_t, ctypes.c_void_p)(vt[4])(blob)
    text = ctypes.string_at(ptr, size).decode("latin-1").rstrip("\0")
    ctypes.WINFUNCTYPE(ctypes.c_ulong, ctypes.c_void_p)(vt[2])(blob)
    return text


def flat(x):
    return [z for y in x for z in flat(y)] if isinstance(x, (list, tuple)) else [x]


def programs(tree):
    """Every DXBC container in the shader's Direct3D 11 blob (platform 4), whole."""
    import lz4.block
    plats = tree.get("platforms") or []
    if 4 not in plats:
        return []
    i = plats.index(4)
    pick = lambda k: flat([tree[k][i]])
    data = bytes(tree["compressedBlob"])
    out, seen = [], set()
    for off, clen, dlen in zip(pick("offsets"), pick("compressedLengths"), pick("decompressedLengths")):
        seg = lz4.block.decompress(data[off:off + clen], uncompressed_size=dlen)
        at = seg.find(b"DXBC")
        while at >= 0:
            size = struct.unpack_from("<I", seg, at + 24)[0]
            code = seg[at:at + size]
            if len(code) == size and code not in seen:
                seen.add(code)
                out.append(code)
            at = seg.find(b"DXBC", at + 4)
    return out


def describe(tree, asm):
    pf = tree["m_ParsedForm"]
    L = ["shader " + pf["m_Name"], "keywords " + " ".join(pf.get("m_KeywordNames") or [])]
    for p in (pf.get("m_PropInfo") or {}).get("m_Props") or []:
        d = [p.get("m_DefValue[%d]" % k, 0) for k in range(4)]
        L.append("prop %s \"%s\" type %s def %s tex %s" % (p["m_Name"], p.get("m_Description", ""), p.get("m_Type"),
                 " ".join("%g" % v for v in d), (p.get("m_DefTexture") or {}).get("m_DefaultName", "")))
    for si, s in enumerate(pf.get("m_SubShaders") or []):
        L.append("subshader %d lod %s tags %s" % (si, s.get("m_LOD"), dict((s.get("m_Tags") or {}).get("tags") or [])))
        for pi, p in enumerate(s.get("m_Passes") or []):
            st = p.get("m_State") or {}
            b = st.get("rtBlend0") or {}
            f = lambda o: "comp %s pass %s fail %s zfail %s" % (val(o.get("comp"), COMP), val(o.get("pass"), OPS), val(o.get("fail"), OPS), val(o.get("zFail"), OPS))
            L.append(" pass %d %s type %s tags %s" % (pi, st.get("m_Name"), p.get("m_Type"), dict((st.get("m_Tags") or {}).get("tags") or [])))
            L.append("  blend %s %s, alpha %s %s, op %s, mask %s; ztest %s zwrite %s cull %s" % (
                val(b.get("srcBlend")), val(b.get("destBlend")), val(b.get("srcBlendAlpha")), val(b.get("destBlendAlpha")),
                val(b.get("blendOp")), val(b.get("colMask")), val(st.get("zTest"), COMP), val(st.get("zWrite")), val(st.get("culling"))))
            L.append("  stencil ref %s read %s write %s; %s; front %s; back %s" % (
                val(st.get("stencilRef")), val(st.get("stencilReadMask")), val(st.get("stencilWriteMask")),
                f(st.get("stencilOp") or {}), f(st.get("stencilOpFront") or {}), f(st.get("stencilOpBack") or {})))
    if asm:
        for k, code in enumerate(programs(tree)):
            L += ["", "==== program %d" % k, disassemble(code)]
    return "\n".join(L) + "\n"


def scan(job):
    path, pattern, asm = job
    import UnityPy
    out = []
    try:
        for o in UnityPy.load(path).objects:
            if o.type is not None and o.type.name == "Shader":
                t = o.read_typetree()
                name = t["m_ParsedForm"]["m_Name"]
                if re.search(pattern, name):
                    out.append((name, describe(t, asm)))
    except Exception as e:  # noqa: BLE001 - reported by the caller
        out.append(("", "%s: %r" % (path, e)))
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--name", default=".")
    ap.add_argument("--asm", action="store_true")
    ap.add_argument("--workers", type=int, default=4)
    a = ap.parse_args()
    data = os.path.join(a.game, next(d for d in os.listdir(a.game) if d.endswith("_Data")))
    paths = [os.path.join(data, f) for f in sorted(os.listdir(data)) if f.endswith(".assets") or f == "globalgamemanagers"]
    paths += [os.path.join(data, "Resources", "unity_builtin_extra")]
    for root, _, fs in os.walk(os.path.join(data, "StreamingAssets")):
        paths += [os.path.join(root, f) for f in sorted(fs) if f.endswith(".bundle")]
    paths = [p for p in paths if os.path.exists(p)]
    os.makedirs(a.out, exist_ok=True)
    seen = set()
    with ProcessPoolExecutor(max_workers=a.workers) as ex:
        for res in ex.map(scan, [(p, a.name, a.asm) for p in paths], chunksize=16):
            for name, text in res:
                if not name:
                    print("  error", text)
                elif name not in seen:
                    seen.add(name)
                    with open(os.path.join(a.out, re.sub(r"[^A-Za-z0-9_.-]+", "_", name) + ".txt"), "w", encoding="utf-8", newline="\n") as f:
                        f.write(text)
    print("shader_dump: %d shaders -> %s" % (len(seen), a.out))


if __name__ == "__main__":
    sys.exit(main())
