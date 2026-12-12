#!/usr/bin/env python3
"""Lay each prefab's objects out together in converted object files (.chob, tools/convert_objects.py).

    chob_reorder.py <work/GameData/objects> [--min-gameobjects 64] [--check]

Unity keeps a bundle's objects in path id order, and Addressables path ids are hashes, so one prefab's GameObjects,
components and children lie scattered over the whole file: run 14 (build 47b) instantiated the UI Manager in 3,400
reads of ~35 KB at offsets all over its bundles (25 s on the console's USB drive, ~6 ms a request). This rewrites each
file's objects hierarchy by hierarchy: a root GameObject, its components, then each child's GameObject the same way
(depth first), then the objects in no hierarchy in their old order. The index (CHIX records) keeps its path id order,
each record pointing at the object's new place; every object keeps its 16-byte header before it, so the file still
reads front to back (tools/chob.py). Files done are listed in REORDERED.txt (name, size, mtime) and skipped next time.
--check: parse every object of each rewritten file before and after and compare.
"""
import argparse
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import chob  # noqa: E402

GAMEOBJECT, TRANSFORM, RECTTRANSFORM = 1, 4, 224
REC = struct.Struct("<qiIIIII")


def parse_at(data, strings, off):
    c = chob.Chob.__new__(chob.Chob)
    c.d, c.strings, c.p = data, strings, off
    return c.value()


def read_file(data):
    if data[:4] != b"CHOB":
        return None
    p = 8
    (n,) = struct.unpack_from("<I", data, p)
    p += 4
    strings = []
    for _ in range(n):
        (ln,) = struct.unpack_from("<I", data, p)
        p += 4
        strings.append(data[p:p + ln].decode("utf-8", "surrogateescape"))
        p += ln
    table_at, count, magic, ver = struct.unpack_from("<II4sI", data, len(data) - 16)
    if magic != b"CHIX" or ver != 1 or table_at + count * REC.size + 16 != len(data):
        return None
    recs = [list(REC.unpack_from(data, table_at + i * REC.size)) for i in range(count)]
    return strings, table_at, recs


def order_of(data, strings, recs):
    """Record numbers in their new body order, or None when the file has too few GameObjects to matter."""
    by_id = {r[0]: i for i, r in enumerate(recs)}
    gos = [i for i, r in enumerate(recs) if r[1] == GAMEOBJECT]
    comps_of, children_of, father_of = {}, {}, {}
    for i in gos:
        t = parse_at(data, strings, recs[i][3])
        comps = []
        for c in (t.get("m_Component") or []) if isinstance(t, dict) else []:
            pp = c.get("component") if isinstance(c, dict) else None
            if isinstance(pp, chob.PPtr) and pp.file == 0 and pp.path in by_id:
                comps.append(by_id[pp.path])
        comps_of[i] = comps
        for ci in comps:
            if recs[ci][1] in (TRANSFORM, RECTTRANSFORM):
                tt = parse_at(data, strings, recs[ci][3])
                if not isinstance(tt, dict):
                    continue
                kids = []
                for k in tt.get("m_Children") or []:
                    if isinstance(k, chob.PPtr) and k.file == 0 and k.path in by_id:
                        kids.append(by_id[k.path])
                children_of[i] = kids
                f = tt.get("m_Father")
                father_of[i] = f.path if isinstance(f, chob.PPtr) and f.file == 0 and f.path in by_id else 0
                break
    # a child Transform's GameObject
    go_of_tr = {}
    for i in gos:
        for ci in comps_of[i]:
            if recs[ci][1] in (TRANSFORM, RECTTRANSFORM):
                go_of_tr[ci] = i
    placed = [False] * len(recs)
    out = []

    def emit(i):
        if not placed[i]:
            placed[i] = True
            out.append(i)

    def walk(g):
        stack = [g]
        while stack:
            g = stack.pop()
            if placed[g]:
                continue
            emit(g)
            for ci in comps_of.get(g, ()):
                emit(ci)
            kids = [go_of_tr[k] for k in children_of.get(g, ()) if k in go_of_tr]
            stack.extend(reversed(kids))

    # roots in their old body order
    roots = [i for i in gos if father_of.get(i, 0) == 0]
    roots.sort(key=lambda i: recs[i][3])
    for g in roots:
        walk(g)
    for g in sorted(gos, key=lambda i: recs[i][3]):   # GameObjects under a parent not found in this file
        walk(g)
    for i in sorted(range(len(recs)), key=lambda i: recs[i][3]):
        emit(i)
    return out


def rewrite(path, min_gos, check):
    data = open(path, "rb").read()
    got = read_file(data)
    if got is None:
        return "not a CHOB with a CHIX table"
    strings, table_at, recs = got
    ngos = sum(1 for r in recs if r[1] == GAMEOBJECT)
    if ngos < min_gos:
        return None
    by_off = sorted(range(len(recs)), key=lambda i: recs[i][3])
    # the objects must lie back to back (16-byte header + bytes), from the first header to the table
    first = recs[by_off[0]][3] - 16
    at = first
    for i in by_off:
        if recs[i][3] - 16 != at:
            return "objects not back to back at %d" % at
        at = recs[i][3] + recs[i][4]
    if at != table_at:
        return "objects end at %d, the table at %d" % (at, table_at)
    order = order_of(data, strings, recs)
    if order == by_off:
        return "in order already"
    body = bytearray(data[:first])
    new = [list(r) for r in recs]
    for i in order:
        r = recs[i]
        body += data[r[3] - 16:r[3] + r[4]]
        new[i][3] = len(body) - r[4]
        if r[6]:
            new[i][5] = new[i][3] + (r[5] - r[3])
    assert len(body) == table_at
    table = bytearray()
    for r in new:
        table += REC.pack(*r)
    table += struct.pack("<II4sI", table_at, len(new), b"CHIX", 1)
    out = bytes(body) + bytes(table)
    if check:
        for i, (a, b) in enumerate(zip(recs, new)):
            if parse_at(data, strings, a[3]) != parse_at(out, strings, b[3]):
                return "object %d differs after the move" % a[0]
    tmp = path + ".tmp"
    with open(tmp, "wb") as f:
        f.write(out)
    os.replace(tmp, path)
    return "%d GameObjects, %d objects" % (ngos, len(recs))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("objects")
    ap.add_argument("--min-gameobjects", type=int, default=64)
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    listing = os.path.join(a.objects, "REORDERED.txt")
    done = {}
    if os.path.exists(listing):
        for line in open(listing, encoding="utf-8"):
            parts = line.rstrip("\n").split("\t")
            if len(parts) == 3:
                done[parts[0]] = (int(parts[1]), int(parts[2]))
    files = []
    for root, _, fs in os.walk(a.objects):
        for f in fs:
            if f.endswith(".chob"):
                files.append(os.path.join(root, f))
    files.sort()
    n = 0
    for p in files:
        rel = os.path.relpath(p, a.objects).replace(os.sep, "/")
        st = os.stat(p)
        if done.get(rel) == (st.st_size, int(st.st_mtime)):
            continue
        msg = rewrite(p, a.min_gameobjects, a.check)
        if msg is not None and not msg.startswith(("not ", "objects ", "object ")):
            st = os.stat(p)
            done[rel] = (st.st_size, int(st.st_mtime))
            n += 1
            print("%s: %s" % (rel, msg), flush=True)
        elif msg is not None:
            print("%s: SKIPPED, %s" % (rel, msg), flush=True)
        else:
            done[rel] = (st.st_size, int(st.st_mtime))
    with open(listing, "w", encoding="utf-8", newline="\n") as f:
        for rel in sorted(done):
            f.write("%s\t%d\t%d\n" % (rel + "", done[rel][0], done[rel][1]))
    print("%d files rewritten" % n)


if __name__ == "__main__":
    main()
