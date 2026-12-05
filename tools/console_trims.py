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
    print("console_trims: %d edits%s" % (total, " (dry run)" if a.dry_run else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
