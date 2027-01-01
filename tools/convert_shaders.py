#!/usr/bin/env python3
"""The game's shaders' render state, for the engine's draws: <out>/objects/SHADERS.TXT.

    convert_shaders.py --game <game folder> --out <GameData dir> [--workers N]

tools/convert_objects.py keeps only a Shader's name (its compiled programs are of no use on the console). The
engine still needs what Unity reads from the shader to order and blend a material's draws: the render queue
(the first SubShader's "Queue" tag: Background 1000, Geometry 2000, AlphaTest 2450, Transparent 3000, Overlay
4000, plus or minus an offset; Geometry without one), its "RenderType" tag (TransparentCutout: the pixel program
clips by alpha, Cult of the Lamb's UberShader at its _Cutoff), and the first normal pass's blend factors, depth
write and cull, each a number (UnityEngine.Rendering.BlendMode, 0/1, CullMode) or "@" and the material property
that sets it (Spine/Sprite/Unlit's _SrcBlend).

One line per shader name, tab-separated, "#" lines notes:
    name  queue  renderType  srcBlend  dstBlend  zWrite  cull  at  size
at and size: the shader's own properties with their defaults, a line of SHPROPS.TXT beside it (read when a script makes a
material from the shader: Unity gives it them all, and Material.HasProperty says yes): "name f value", "name v x y z w" (colours
too), "name t" (a texture), separated by tabs.
Shaders of one name are copies of one shader in different bundles; differing ones are reported. Reads the game
folder only.
"""
import argparse
import os
import sys
import time
from concurrent.futures import ProcessPoolExecutor

QUEUES = {"background": 1000, "geometry": 2000, "alphatest": 2450, "geometrylast": 2500, "transparent": 3000, "overlay": 4000}


def queue_of(tag):
    """Unity's Queue tag ("Transparent+10", "Geometry-1", "2450") as a number; None when it isn't one."""
    t = tag.strip().lower()
    if t.lstrip("-").isdigit():
        return int(t)
    for name, base in QUEUES.items():
        if t.startswith(name):
            rest = t[len(name):].strip()
            if not rest:
                return base
            try:
                return base + int(rest.replace(" ", ""))
            except ValueError:
                return None
    return None


def state_value(x):
    """A pass state value: its number, or "@" and the property naming it."""
    if not isinstance(x, dict):
        return "?"
    name = x.get("name") or "<noninit>"
    if name != "<noninit>":
        return "@" + name
    v = x.get("val", 0.0)
    return str(int(v)) if float(v).is_integer() else str(v)


def props(pf):
    out = []
    for p in (pf.get("m_PropInfo") or {}).get("m_Props") or []:
        kind, d = p.get("m_Type", 0), [p.get("m_DefValue[%d]" % i, 0.0) for i in range(4)]
        out.append(p["m_Name"] + (" t" if kind == 4 else " v %g %g %g %g" % tuple(d) if kind < 2 else " f %g" % d[0]))
    return "\t".join(out)


def facts(tree):
    return with_props(state_of(tree), props(tree.get("m_ParsedForm") or {}))


def with_props(f, p):
    return f + (p,) if f else None


def state_of(tree):
    pf = tree.get("m_ParsedForm") or {}
    name = pf.get("m_Name") or tree.get("m_Name") or ""
    subs = pf.get("m_SubShaders") or []
    if not name or not subs:
        return None
    sub = subs[0]
    tags = dict((k.lower(), v) for k, v in (sub.get("m_Tags", {}).get("tags") or []))
    q = queue_of(tags["queue"]) if "queue" in tags else 2000
    rtype = tags.get("rendertype", "")
    passes = sub.get("m_Passes") or []
    main = None
    for p in passes:
        ptags = dict((k.lower(), str(v).lower()) for k, v in (p.get("m_Tags", {}).get("tags") or []))
        if p.get("m_Type", 0) == 0 and ptags.get("lightmode") != "shadowcaster":
            main = p
            break
    if main is None:
        return (name, q, rtype, "?", "?", "?", "?")
    st = main.get("m_State") or {}
    rb = st.get("rtBlend0") or ((st.get("rtBlend") or [{}])[0])
    return (name, q if q is not None else 2000, rtype, state_value(rb.get("srcBlend")), state_value(rb.get("destBlend")),
            state_value(st.get("zWrite")), state_value(st.get("culling")))


def scan(path):
    import UnityPy
    out, errors = [], []
    try:
        env = UnityPy.load(path)
        for o in env.objects:
            if o.type is None or o.type.name != "Shader":
                continue
            try:
                f = facts(o.read_typetree())
                if f:
                    out.append(f)
            except Exception as e:  # noqa: BLE001 - recorded, never silent
                errors.append("%s %d: %s" % (os.path.basename(path), o.path_id, e))
    except Exception as e:  # noqa: BLE001 - recorded, never silent
        errors.append("%s: %s" % (os.path.basename(path), e))
    return out, errors


def below_normal():
    if os.name == "nt":
        import ctypes
        k32 = ctypes.windll.kernel32
        k32.SetPriorityClass(k32.GetCurrentProcess(), 0x4000)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--workers", type=int, default=8)
    a = ap.parse_args()
    datas = [d for d in os.listdir(a.game) if d.endswith("_Data") and os.path.exists(os.path.join(a.game, d, "globalgamemanagers"))]
    if not datas:
        sys.exit("not a Unity game folder: " + a.game)
    data = os.path.join(a.game, datas[0])
    if os.path.abspath(a.out).startswith(os.path.abspath(a.game)):
        sys.exit("--out must be outside the game folder")
    paths = [os.path.join(data, f) for f in sorted(os.listdir(data))
             if f == "globalgamemanagers" or f.startswith("level") or f.endswith(".assets")]
    paths += [os.path.join(data, "Resources", f) for f in ("unity default resources", "unity_builtin_extra")]
    for root, _, fs in os.walk(os.path.join(data, "StreamingAssets")):
        paths += [os.path.join(root, f) for f in sorted(fs) if f.endswith(".bundle")]
    paths = [p for p in paths if os.path.exists(p)]
    t0 = time.time()
    by_name, conflicts, errors = {}, [], []
    with ProcessPoolExecutor(max_workers=a.workers, initializer=below_normal) as ex:
        for out, errs in ex.map(scan, paths, chunksize=8):
            errors += errs
            for f in out:
                old = by_name.get(f[0])
                if old is None:
                    by_name[f[0]] = f
                elif old != f:
                    conflicts.append((old, f))
    dst = os.path.join(a.out, "objects", "SHADERS.TXT")
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    own = os.path.join(a.out, "objects", "SHPROPS.TXT")
    with open(dst + ".tmp", "w", encoding="utf-8", newline="\n") as fo, open(own + ".tmp", "wb") as fp:
        fo.write("# Written by tools/convert_shaders.py: name, queue, RenderType, srcBlend, dstBlend, zWrite, cull (@ a property), its line in SHPROPS.TXT\n")
        for name in sorted(by_name):
            line = by_name[name][-1].encode("utf-8")
            fo.write("\t".join(str(x) for x in by_name[name][:-1] + (fp.tell(), len(line))) + "\n")
            fp.write(line + b"\n")
    os.replace(dst + ".tmp", dst)
    os.replace(own + ".tmp", own)
    print("convert_shaders: %d shaders from %d files in %.0f s -> %s" % (len(by_name), len(paths), time.time() - t0, dst))
    for old, new in conflicts[:20]:
        print("  differs:", str(old)[:160], str(new)[:160])
    for e in errors[:20]:
        print("  error:", e)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
