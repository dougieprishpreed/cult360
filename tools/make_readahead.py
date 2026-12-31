#!/usr/bin/env python3
"""GameData/READS.PAK: the object packs' pages in the order the scene loads ask for them (console/u360_readahead.c).

    make_readahead.py --packs <folder with OBJECTS<n>.PAK> --out <READS.PAK> trace.txt [trace.txt ...]

The traces are host_native's (U360_IO_TRACE=<file>, console settings: work/pc50.sh), in the order they should lie:
the boot, the title and the first scenes, then others. The reads are played through a ring of the console's size: a page
still in it is not stored again, one asked for after it has left is given another place. Each trace starts with an empty
ring, so any of them can be begun at its start.
"""
import argparse
import os
import re
import struct
import sys

import lz4.block
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))


def constants():
    text = open(os.path.join(HERE, "..", "console", "u360_readahead.h"), encoding="utf-8").read()
    return {k: int(v) for k, v in re.findall(r"#define (RA_\w+) (\d+)u", text)}


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--packs", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("traces", nargs="+")
    a = ap.parse_args()
    C = constants()
    page, group = C["RA_PAGE"], C["RA_GROUP"]
    behind = C["RA_RING"] - C["RA_AHEAD"] - 2 * group   # what a ring filled ahead still holds behind the last read
    packs = [os.path.join(a.packs, "OBJECTS%d.PAK" % n) for n in range(4)]
    sizes = [os.path.getsize(p) if os.path.exists(p) else 0 for p in packs]
    stream = []
    for t in a.traces:
        last, first, asked, reads = {}, len(stream), 0, 0
        for line in open(t):
            f = line.split()
            if len(f) != 4:
                continue
            n, off, size = int(f[1]), int(f[2]), int(f[3])
            reads += 1
            asked += size
            if size == 0:
                continue
            for p in range(off // page, (off + size - 1) // page + 1):
                key = n << 28 | p
                at = last.get(key)
                if at is not None and at >= len(stream) - behind:
                    continue
                last[key] = len(stream)
                stream.append(key)
        while len(stream) % group:
            stream.append(stream[-1])
        print("%s: %d reads, %.1f MB asked for, %d pages (%.1f MB), %d of them twice or more" % (
            os.path.basename(t), reads, asked / 1048576, len(stream) - first, (len(stream) - first) * page / 1048576,
            len(stream) - first - len(set(stream[first:]))))
    if not stream:
        sys.exit("no reads")
    files = [open(p, "rb") if s else None for p, s in zip(packs, sizes)]
    groups = len(stream) // group
    head = 32 + 4 * (groups + 1) + 12 * len(stream)
    ats, at = [], head
    tmp = a.out + ".tmp"
    with open(tmp, "wb") as out:
        out.write(b"\0" * head)
        for g in range(groups):
            raw = bytearray()
            for key in stream[g * group:(g + 1) * group]:
                f = files[key >> 28]
                f.seek((key & 0xFFFFFFF) * page)
                b = f.read(page)
                raw += b + b"\0" * (page - len(b))
            packed = lz4.block.compress(bytes(raw), mode="high_compression", compression=12, store_size=False)
            blob = struct.pack("<I", len(packed)) + packed if len(packed) < len(raw) * 0.95 else struct.pack("<I", 0) + bytes(raw)
            ats.append(at)
            at += len(blob)
            out.write(blob)
        ats.append(at)
        order = np.lexsort((np.arange(len(stream)), np.array(stream, np.uint32)))
        table = np.empty((len(stream), 2), "<u4")
        table[:, 0] = np.array(stream, np.uint32)[order]
        table[:, 1] = order
        out.seek(0)
        out.write(struct.pack("<4s7I", b"CHRA", 1, groups, len(stream), *sizes))
        out.write(struct.pack("<%dI" % len(ats), *ats))
        out.write(np.array(stream, "<u4").tobytes())
        out.write(table.tobytes())
    os.replace(tmp, a.out)
    print("%s: %d groups, %.1f MB of pages in %.1f MB" % (a.out, groups, len(stream) * page / 1048576, at / 1048576))


if __name__ == "__main__":
    main()
