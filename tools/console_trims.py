#!/usr/bin/env python3
"""Console trims of the converted objects: same-size edits of CHOB objects, so every offset and the index stay valid.

    console_trims.py --data work/GameData [--dry-run]

tools/convert_objects.py runs it on its output; it can run again on converted data (an edit already made is left).

- Rewired's ControllerDataFiles (two copies: sharedassets0 and an Addressables bundle): its hardwareJoystickMaps list
  keeps only the controller definition the console's pad gets. The engine presents each pad to Rewired's Unity input
  source as "Controller (XBOX 360 For Windows)", and Rewired takes the first definition that matches it,
  MicrosoftXbox360 (the PC player's U360_REWIRED_REPORT shows the choice). The other 165 entries become null PPtrs,
  which Rewired's lookups skip (ControllerDataFiles checks each entry for null). Each definition is a ScriptableObject
  decoded whole when the list is read, with sections for every platform and input API: 2 x 166 of them were 13 MB of
  the heap in the first gameplay scene.
- A script's serialized fields of 1 MB or more (the game's I2Languages, 12 MB: every translation) become the object's
  hole in the CHIX index, as a font's m_FontData of that size is (tools/convert_objects.py writes it so from now on):
  the engine's parse leaves the bytes in the file and FieldDecoder streams them, instead of two arrays of their size
  at the console's boot (the object's bytes, and the value copied out of them).
- A TextAsset's bytes (m_Script) of 1 MB or more, the same way: the game's Spine skeletons (Follower.skel 20 MB and
  player-main.skel 8 MB, two copies each; GhostLamb, Yngya Boss). Cult360.Fixes' Spine reader reads them through a
  window from the file (Blobs.LocateText); the console's ninth run asked for the 20 MB array with 14 MB free, twenty
  times, and ended in an OutOfMemoryException before the first gameplay scene.
"""
import argparse
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import chob  # noqa: E402

REWIRED_KEEP = {"MicrosoftXbox360"}


def trim_rewired(path, data, dry_run):
    """The ControllerDataFiles objects of one file: entries of hardwareJoystickMaps not named in REWIRED_KEEP nulled."""
    c = chob.load(path)
    edits = []
    for pid, (cid, tname, tree) in c.objects.items():
        if not (isinstance(tree, dict) and tree.get("m_Name") == "ControllerDataFiles" and "_raw" in tree):
            continue
        raw = tree["_raw"]
        if data.count(raw) != 1:
            print("console_trims: %s: ControllerDataFiles %d: its bytes are not unique in the file, left" % (path, pid))
            continue
        at = data.find(raw)
        # defaultHardwareJoystickMap (PPtr: int32 file, int64 path), then hardwareJoystickMaps (int32 count, PPtrs)
        n = struct.unpack_from("<i", raw, 12)[0]
        kept, nulled = [], 0
        for k in range(n):
            fid, mpid = struct.unpack_from("<iq", raw, 16 + 12 * k)
            if fid == 0 and mpid == 0:
                continue
            m = c.objects.get(mpid) if fid == 0 else None
            name = m[2].get("m_Name") if m and isinstance(m[2], dict) else None
            if name in REWIRED_KEEP:
                kept.append((k, name))
                continue
            if fid != 0:
                print("console_trims: %s: map %d is in another file (%d), left" % (path, k, fid))
                continue
            edits.append(at + 16 + 12 * k)
            nulled += 1
        if not kept:
            print("console_trims: %s: ControllerDataFiles %d: no map named %s: nothing nulled" % (path, pid, sorted(REWIRED_KEEP)))
            del edits[len(edits) - nulled:]
            continue
        print("console_trims: %s: Rewired ControllerDataFiles %d: %d of %d joystick maps kept %s, %d nulled"
              % (os.path.basename(path), pid, len(kept), n, kept, nulled))
    if edits and not dry_run:
        b = bytearray(data)
        for off in edits:
            b[off:off + 12] = bytes(12)
        with open(path, "r+b") as f:
            f.write(b)
    return len(edits)


HOLE_MIN = 1 << 20


# The byte values that become holes: a script's serialized fields (any class), a TextAsset's bytes (class 49)
HOLE_VALUES = ((b"_raw", None, "serialized fields"), (b"m_Script", 49, "TextAsset bytes"))


def hole_raw(path, data, dry_run):
    """Each object with a HOLE_VALUES byte value of 1 MB or more and no hole yet: its CHIX record's hole set to those
    bytes."""
    if len(data) < 16 or data[-8:-4] != b"CHIX":
        return 0
    ix_at, n = struct.unpack_from("<II", data, len(data) - 16)
    # the header's string table: the ids of the keys
    count = struct.unpack_from("<I", data, 8)[0]
    p, sids = 12, {}
    wanted = {k for k, _, _ in HOLE_VALUES}
    for i in range(count):
        ln = struct.unpack_from("<I", data, p)[0]
        name = data[p + 4:p + 4 + ln]
        if name in wanted:
            sids[name] = i
        p += 4 + ln
    keys = [(struct.pack("<I", sids[k]) + bytes([7]), cls, what)   # the key, then a byte value (tag 7)
            for k, cls, what in HOLE_VALUES if k in sids]
    if not keys:
        return 0
    edits = []
    for k in range(n):
        r = ix_at + 32 * k
        pid, cid, tid, off, ln, hole_at, hole_len = struct.unpack_from("<qiIIIII", data, r)
        if ln < HOLE_MIN or hole_len:
            continue
        done = False
        for key, cls, what in keys:
            if done or (cls is not None and cid != cls):
                continue
            at = data.find(key, off, off + ln)
            while at >= 0:
                m = struct.unpack_from("<I", data, at + 5)[0]
                if m >= HOLE_MIN and at + 9 + m <= off + ln:
                    edits.append((r, at + 9, m, pid, what))
                    done = True
                    break
                at = data.find(key, at + 1, off + ln)
    for r, at, m, pid, what in edits:
        print("console_trims: %s: object %d: its %d KB of %s are a hole (read from the file)"
              % (os.path.basename(path), pid, m >> 10, what))
    if edits and not dry_run:
        with open(path, "r+b") as f:
            for r, at, m, pid, what in edits:
                f.seek(r + 24)
                f.write(struct.pack("<II", at, m))
    return len(edits)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()
    total = 0
    for d, _, files in os.walk(os.path.join(a.data, "objects")):
        for fn in files:
            if not fn.endswith(".chob"):
                continue
            p = os.path.join(d, fn)
            with open(p, "rb") as f:
                data = f.read()
            if b"ControllerDataFiles" in data and b"MonoScript" not in data[:0]:
                total += trim_rewired(p, data, a.dry_run)
                with open(p, "rb") as f:
                    data = f.read()
            if len(data) >= HOLE_MIN:
                total += hole_raw(p, data, a.dry_run)
    print("console_trims: %d edits%s" % (total, " (dry run)" if a.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
