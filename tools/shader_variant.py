#!/usr/bin/env python3
"""One variant of a game shader, its Direct3D 11 code with the constants and textures by name.

    shader_variant.py --game game --index work/shaders/index.json UberShader --keywords "DIRECTIONAL _FADEINTOWOODS_ON" [--stage ps|vs|both]
    shader_variant.py --game game --index ... UberShader --list      (every variant of the pass: its keywords)

--index: shader name -> file and object, made at the first use (every file of the game read once). Without an exact match
the variant with the most of the asked keywords and the fewest others is taken, and said. --pass picks another pass than
the first forward one. Names come from the serialized shader (common and per-variant parameters).
"""
import argparse
import json
import os
import re
import struct
import sys
from concurrent.futures import ProcessPoolExecutor

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from shader_dump import disassemble, flat  # noqa: E402


def files(game):
    data = os.path.join(game, next(d for d in os.listdir(game) if d.endswith("_Data")))
    paths = [os.path.join(data, f) for f in sorted(os.listdir(data)) if f.endswith(".assets") or f == "globalgamemanagers"]
    paths += [os.path.join(data, "Resources", "unity_builtin_extra")]
    for root, _, fs in os.walk(os.path.join(data, "StreamingAssets")):
        paths += [os.path.join(root, f) for f in sorted(fs) if f.endswith(".bundle")]
    return sorted((p for p in paths if os.path.exists(p)), key=os.path.getsize, reverse=True)


def names_in(path):
    import UnityPy
    out = []
    try:
        for o in UnityPy.load(path).objects:
            if o.type is not None and o.type.name == "Shader":
                out.append((o.read_typetree()["m_ParsedForm"]["m_Name"], path, o.path_id))
    except Exception as e:  # noqa: BLE001
        print("  error", path, repr(e)[:100], file=sys.stderr)
    return out


def index(game, at):
    if os.path.exists(at):
        return json.load(open(at))
    ix = {}
    with ProcessPoolExecutor(6) as ex:
        for r in ex.map(names_in, files(game), chunksize=8):
            for n, p, i in r:
                ix.setdefault(n, [p.replace("\\", "/"), i])
    os.makedirs(os.path.dirname(at) or ".", exist_ok=True)
    json.dump(ix, open(at, "w"), indent=0)
    return ix


def entries(tree):
    """The blob's entries (platform 4): bytes by blob index."""
    import lz4.block
    i = tree["platforms"].index(4)
    pick = lambda k: flat([tree[k][i]])
    data = bytes(tree["compressedBlob"])
    segs = [lz4.block.decompress(data[o:o + c], uncompressed_size=d) for o, c, d in zip(pick("offsets"), pick("compressedLengths"), pick("decompressedLengths"))]
    n = struct.unpack_from("<i", segs[0], 0)[0]
    for size in (12, 8):
        ok = True
        es = []
        for k in range(n):
            o, l = struct.unpack_from("<ii", segs[0], 4 + k * size)
            s = struct.unpack_from("<i", segs[0], 12 + k * size)[0] if size == 12 else 0
            if s < 0 or s >= len(segs) or o < 0 or l < 0 or o + l > len(segs[s]):
                ok = False
                break
            es.append(segs[s][o:o + l])
        if ok:
            return es
    return []


class Params:
    """A parameter blob's (or the common parameters') names: constant buffers, their members, textures."""
    def __init__(self):
        self.cb, self.bind, self.tex = {}, {}, {}

    def member(self, cb, at, name, size):
        self.cb.setdefault(cb, {})[at] = (name, size)

    def common(self, c, names):
        nm = lambda v: names.get(v["m_NameIndex"], "?%d" % v["m_NameIndex"])
        for b in c.get("m_ConstantBuffers") or []:
            for v in b.get("m_VectorParams") or []:
                self.member(nm(b), v["m_Index"], nm(v), 4 * v.get("m_Dim", 4) * max(1, v.get("m_ArraySize", 0)))
            for v in b.get("m_MatrixParams") or []:
                self.member(nm(b), v["m_Index"], nm(v), 64 * max(1, v.get("m_ArraySize", 0)))
        for v in c.get("m_ConstantBufferBindings") or []:
            self.bind[v["m_Index"]] = nm(v)
        for v in c.get("m_TextureParams") or []:
            self.tex[v["m_Index"]] = nm(v)

    def blob(self, d):
        """ParameterBlob (Unity 2021.3 on): vectors, matrices, textures, buffers... read as far as they make sense."""
        p = [0]
        def i32():
            v = struct.unpack_from("<i", d, p[0])[0]; p[0] += 4; return v
        def text():
            n = i32()
            if n < 0 or n > 200: raise ValueError("name length %d at %d" % (n, p[0]))
            s = d[p[0]:p[0] + n].decode("utf-8"); p[0] += (n + 3) & ~3; return s
        def members(cb, base=0):
            for _ in range(i32()):
                n = text(); i32(); i32(); i32(); mat = i32(); arr = i32(); at = i32()
                self.member(cb, base + at, n, (64 if mat else 16) * max(1, arr))
        i32()   # version
        groups = i32()
        for _ in range(4): i32()
        for _ in range(groups):
            cur = text(); i32()
            members(cur)
            for _ in range(i32()):   # structs: an instanced material's properties
                text(); base = i32(); i32(); i32()
                members(cur, base)
        count = i32()
        while count == 0 and p[0] < len(d): count = i32()
        for _ in range(count):
            n = text(); kind = i32(); at = i32(); i32()
            if kind == 0:
                i32(); self.tex[at] = n
            elif kind == 1:
                self.bind[at] = n


def annotate(asm, par):
    """cbN[k].swizzle -> the member's name."""
    out = []
    for line in asm.split("\n"):
        if line.startswith("//") and len(line) < 4:
            continue
        said = []
        for m in re.finditer(r"cb(\d+)\[(\d+)\](?:\.([xyzw]+))?", line):
            cb = par.bind.get(int(m[1]))
            base = int(m[2]) * 16
            for ch in dict.fromkeys(m[3] or "x"):
                at = base + "xyzw".index(ch) * 4
                hit = next(("%s%s" % (n, "" if s <= 4 else "[%d].%s" % ((at - o) // 16, ch) if s > 16 else "." + "xyzw"[(at - o) // 4]) for o, (n, s) in sorted(par.cb.get(cb, {}).items()) if o <= at < o + s), None)
                said.append(hit or "%s@%d" % (cb or "cb" + m[1], at))
        for m in re.finditer(r"\bt(\d+)\b", line):
            if "sample" in line or "dcl_resource" in line:
                said.append(par.tex.get(int(m[1]), "t" + m[1]))
        out.append(line + ("   // " + ", ".join(dict.fromkeys(said)) if said else ""))
    return "\n".join(out)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True)
    ap.add_argument("--index", default="work/shaders/index.json")
    ap.add_argument("name")
    ap.add_argument("--keywords", default="DIRECTIONAL")
    ap.add_argument("--stage", default="ps", choices=["ps", "vs", "both"])
    ap.add_argument("--pass", type=int, default=-1, dest="which")
    ap.add_argument("--list", action="store_true")
    a = ap.parse_args()
    ix = index(a.game, a.index)
    if a.name not in ix:
        sys.exit("no shader %r; like it: %s" % (a.name, [n for n in ix if a.name.lower() in n.lower()][:20]))
    import UnityPy
    path, pid = ix[a.name]
    tree = next(o for o in UnityPy.load(path).objects if o.path_id == pid and o.type.name == "Shader").read_typetree()
    pf = tree["m_ParsedForm"]
    kw = pf.get("m_KeywordNames") or []
    passes = pf["m_SubShaders"][0]["m_Passes"]
    which = a.which if a.which >= 0 else next(i for i, p in enumerate(passes) if p["m_Type"] == 0)
    p = passes[which]
    ni = p["m_NameIndices"]
    names = {v: k for k, v in (ni if isinstance(ni, list) else ni.items())}
    es = entries(tree)
    want = set(a.keywords.split())
    for stage in (("vs", "ps") if a.stage == "both" else (a.stage,)):
        prog = p["progVertex" if stage == "vs" else "progFragment"]
        subs = [(tier, k, s) for tier, l in enumerate(prog.get("m_PlayerSubPrograms") or []) for k, s in enumerate(l)]
        have = [(set(kw[i] for i in s["m_KeywordIndices"]), tier, k, s) for tier, k, s in subs]
        if a.list:
            for ks, tier, k, s in have:
                print(stage, tier, k, "type", s["m_GpuProgramType"], "blob", s["m_BlobIndex"], " ".join(sorted(ks)))
            continue
        if not have:
            sys.exit("no programs in pass %d" % which)
        ks, tier, k, s = max(have, key=lambda h: (len(h[0] & want) - 0.5 * len(h[0] - want)))
        par = Params()
        par.common(prog.get("m_CommonParameters") or {}, names)
        pb = prog.get("m_ParameterBlobIndices") or []
        if tier < len(pb) and k < len(pb[tier]):
            try:
                par.blob(es[pb[tier][k]])
            except Exception as e:  # noqa: BLE001
                print("// parameters read as far as %r" % e)
        code = es[s["m_BlobIndex"]]
        at = code.find(b"DXBC")
        size = struct.unpack_from("<I", code, at + 24)[0]
        print("// %s pass %d %s: %s%s" % (a.name, which, stage, " ".join(sorted(ks)), "" if ks == want else "   (asked: %s)" % " ".join(sorted(want))))
        print(annotate(disassemble(code[at:at + size]), par))


if __name__ == "__main__":
    sys.exit(main())
