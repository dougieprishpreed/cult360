#!/usr/bin/env python3
"""The colour tables (convert_console.is_strip) of texture packs made before they were kept uncompressed, converted again
from the game and put into the packs: a full conversion takes half an hour, this a few minutes.

    repack_strips.py --game <game folder> --work <scratch folder> [--workers 4] CTEX0.PAK [CTEX0.PAK ...]

Each new entry goes to the end of its pack and the index points there; the old bytes stay unused. A pack already done
changes nothing.
"""
import argparse
import multiprocessing
import os
import struct
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import convert_console   # noqa: E402
import convert_textures  # noqa: E402
import stage_console     # noqa: E402


def strips(job):
    """The strips of one serialized file or bundle, as <work>/textures/<key>.tex; their keys."""
    import UnityPy
    path, rel, out = job
    keys = []

    def one(sf, rel):
        pick = {}
        for pid, obj in sf.objects.items():
            if obj.type is not None and obj.type.name == "Texture2D":
                t = obj.read()
                if convert_console.is_strip(max(1, t.m_Width), max(1, t.m_Height)):
                    pick[pid] = obj
        if not pick:
            return
        sf.objects = pick
        stats = {"textures": 0, "bytes": 0, "errors": []}
        convert_textures.export(sf, rel, out, stats, False)
        for e in stats["errors"]:
            print("  error:", e, flush=True)
        keys.extend(convert_textures.key_for(rel, pid) for pid in pick)

    def walk(files):
        for fname, sf in list(files.items()):
            if hasattr(sf, "objects"):
                one(sf, rel % os.path.basename(fname) if "%s" in rel else rel)
            elif hasattr(sf, "files"):
                walk(sf.files)
    walk(UnityPy.load(path).files)
    return keys


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True)
    ap.add_argument("--work", required=True)
    ap.add_argument("--workers", type=int, default=4)
    ap.add_argument("packs", nargs="+")
    a = ap.parse_args()
    data = os.path.join(a.game, [d for d in os.listdir(a.game) if d.endswith("_Data")][0])
    tex, ctex = os.path.join(a.work, "textures"), os.path.join(a.work, "ctex")
    os.makedirs(tex, exist_ok=True)
    os.makedirs(ctex, exist_ok=True)
    jobs = [(os.path.join(data, f), f + ".chob", tex) for f in sorted(os.listdir(data)) if f.startswith("level") and not f.endswith(".resS") or f.endswith(".assets")]
    jobs += [(p, "bundles/%s/%%s.chob" % os.path.basename(p), tex) for p in convert_textures.bundle_paths(data)]
    with multiprocessing.Pool(a.workers, initializer=stage_console.below_normal) as pool:
        keys = sorted({k for ks in pool.imap_unordered(strips, jobs) for k in ks})
    new = {}
    for k in keys:
        dst = os.path.join(ctex, k + ".ctx")
        if convert_console.convert(os.path.join(tex, k + ".tex"), dst, 2048):
            new[stage_console.fnv64(k)] = (k, stage_console.pack_bytes((dst, True)))
    print("%d strips in the game" % len(new))
    for path in a.packs:
        with open(path, "r+b") as f:
            magic, _, n, _ = struct.unpack("<4s3I", f.read(16))
            if magic != b"CHPK":
                sys.exit(path + " is not a pack")
            index = np.frombuffer(f.read(24 * n), "<u4").reshape(n, 6).copy()
            done = 0
            for row in index:
                e = new.get(int(row[0]) << 32 | int(row[1]))
                if e is None:
                    continue
                stored, size = e[1]
                f.seek(int(row[2]))
                if int(row[3]) == len(stored) and f.read(len(stored)) == stored:
                    continue
                f.seek(0, 2)
                at = f.tell()
                if at + len(stored) > stage_console.PACK_LIMIT:
                    sys.exit(path + " is full")
                f.write(stored)
                row[2:5] = at, len(stored), size
                done += 1
            f.seek(16)
            f.write(index.tobytes())
        print("%s: %d of its textures put in again" % (path, done))


if __name__ == "__main__":
    main()
