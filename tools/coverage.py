"""What host_native_cov's run executed (tools/build_console.py --coverage; U360_COVERAGE_OUT): the translated
functions that ran and those that never did, by size of their console code (the XEX map) and by assembly.

  python tools/coverage.py work/runs/cov_xx.bin [more.bin ...] [--map work/hw/default_x46.map] [--out list.txt]

Several files are merged (a function run in any counts as run). --out writes "R fN" / "N fN" lines with each
function's console bytes: the list the cold-code split reads.

  python tools/coverage.py new.bin [more.bin ...] --update work/managed/ran_functions.txt

--update makes tools/paging.py's list again for the build the coverage ran (its linkmap and player.h still there): what
ran in these runs, what the list had as run before (by name, so other routes' functions stay in the XEX), and the rest as
never run. A build's new functions are in neither part of the old list and would all stay in the XEX.
"""
import argparse
import os
import re
import struct
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "tools"))


def read_cov(paths):
    calls, first = {}, {}
    for p in paths:
        data = open(p, "rb").read()
        n = len(data) // 8
        vals = struct.unpack("<%dI" % (2 * n), data[:8 * n])
        for i in range(n):
            c = vals[2 * i]
            if c:
                calls[i] = calls.get(i, 0) + c
                fr = vals[2 * i + 1]
                first[i] = min(first.get(i, fr), fr)
    return calls, first


def map_sizes(path):
    """fN -> bytes of its console code, from the GNU ld map: each symbol's address to the next symbol or input
    section start in .text (the player's files are not split by function)."""
    sym = re.compile(r"^ {16}0x([0-9a-f]{8,16})\s+(\S+)\s*$")
    sec = re.compile(r"^ \.text\S*\s+0x([0-9a-f]{8,16})\s+0x([0-9a-f]+)")
    marks = []
    text_lo = text_hi = None
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            if text_lo is None:
                m = re.match(r"^\.text\s+0x([0-9a-f]+)\s+0x([0-9a-f]+)", line)
                if m:
                    text_lo = int(m.group(1), 16)
                    text_hi = text_lo + int(m.group(2), 16)
                continue
            m = sym.match(line)
            if m:
                ad = int(m.group(1), 16)
                if text_lo <= ad < text_hi:
                    marks.append((ad, m.group(2)))
                continue
            m = sec.match(line)
            if m:
                ad = int(m.group(1), 16)
                if text_lo <= ad < text_hi:
                    marks.append((ad, ""))
                    marks.append((ad + int(m.group(2), 16), ""))
            elif line.startswith(".") and not line.startswith(".text"):
                if marks:
                    break
    marks.sort()
    sizes = {}
    for (ad, name), (nx, _) in zip(marks, marks[1:]):
        if name and re.match(r"^f\d+$", name):
            sizes[int(name[1:])] = nx - ad
    return sizes


def update(path, calls, first):
    from build_managed import function_names, LINKMAP
    from paging import read_list
    names = function_names(LINKMAP, os.path.join(ROOT, "work", "managed", "c", "player.h"))
    before = read_list(path)[0] if os.path.exists(path) else set()
    ran, never, kept = [], [], 0
    for fn in sorted(names, key=lambda f: int(f[1:])):
        i, name = int(fn[1:]), names[fn]
        if i in calls:
            ran.append("R %d %d %s" % (calls[i], first[i], name))
        elif name in before:
            ran.append("R 0 0 %s" % name)
            kept += 1
        else:
            never.append("N " + name)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write("# host_native_cov runs (tools/coverage.py --update): every function of the build measured, by name;\n"
                "# R <calls> <first frame> <name>: ran; N <name>: never ran. The C stage pages the N ones (tools/paging.py).\n")
        f.write("\n".join(ran + never) + "\n")
    print("%s: %d ran (%d of them only in earlier lists), %d never ran; the list before had %d" % (path, len(ran), kept, len(never), len(before)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cov", nargs="+")
    ap.add_argument("--update")
    ap.add_argument("--map", default=os.path.join(ROOT, "work", "hw", "default_x46.map"))
    ap.add_argument("--out")
    a = ap.parse_args()
    calls, first = read_cov(a.cov)
    if a.update:
        return update(a.update, calls, first)
    sizes = map_sizes(a.map)
    total = sum(sizes.values())
    ran = sum(s for f, s in sizes.items() if f in calls)
    print("functions in the map: %d, %.1f MB; ran: %d (%.1f%%), %.1f MB (%.1f%%); never ran: %d, %.1f MB" % (
        len(sizes), total / 1048576, sum(1 for f in sizes if f in calls), 100.0 * sum(1 for f in sizes if f in calls) / max(1, len(sizes)),
        ran / 1048576, 100.0 * ran / max(1, total), sum(1 for f in sizes if f not in calls), (total - ran) / 1048576))
    # by the frame of the first call
    marks = [0, 100, 600, 1200, 3000, 5000, 6000, 6200, 6500, 7000, 8000, 9000, 1 << 30]
    for lo, hi in zip(marks, marks[1:]):
        fs = [f for f, fr in first.items() if lo <= fr < hi and f in sizes]
        if fs:
            print("  first run in frames %d-%d: %d functions, %.1f MB" % (lo, hi - 1, len(fs), sum(sizes[f] for f in fs) / 1048576))
    try:
        from build_managed import function_names, LINKMAP
        names = function_names(LINKMAP, os.path.join(ROOT, "work", "managed", "c", "player.h"))
    except Exception as e:  # noqa
        print("no names (%s)" % e)
        names = {}
    if names:
        by = {}
        for f, s in sizes.items():
            n = names.get("f%d" % f, "?")
            asm = n.split("_", 1)[0] if n.startswith("S_P_") is False else n
            m = re.match(r"^([A-Za-z0-9]+(?:_[A-Za-z0-9]+)?)_", n)
            asm = m.group(1) if m else n[:20]
            r = by.setdefault(asm, [0, 0])
            r[0] += s
            if f in calls:
                r[1] += s
        print("by name prefix (MB in all, MB ran):")
        for k, (t, r) in sorted(by.items(), key=lambda kv: -kv[1][0])[:25]:
            print("  %-40s %7.1f %7.1f" % (k, t / 1048576, r / 1048576))
    if a.out:
        with open(a.out, "w", encoding="utf-8") as f:
            for fn in sorted(sizes):
                f.write("%s f%d %d %d\n" % ("R" if fn in calls else "N", fn, sizes[fn], calls.get(fn, 0)))
        print("wrote", a.out)


if __name__ == "__main__":
    main()
