#!/usr/bin/env python3
"""Addressables' catalog with its four big tables as files of their own.

    split_catalog.py <StreamingAssets/aa folder> [...]

catalog.json holds them as base64 (8.6 of Cult of the Lamb's 10 MB); each becomes a file beside it and its field
"@<name>", which Cult360.Fixes' CatalogLocator reads as it is. A catalog split already is left alone.
"""
import base64
import json
import os
import sys

TABLES = {"m_KeyDataString": "CATKEYS.BIN", "m_BucketDataString": "CATBUCK.BIN",
          "m_EntryDataString": "CATENTRY.BIN", "m_ExtraDataString": "CATEXTRA.BIN"}


def split(aa):
    path = os.path.join(aa, "catalog.json")
    if not os.path.exists(path):
        return False
    with open(path, encoding="utf-8-sig") as f:
        d = json.load(f)
    before = os.path.getsize(path)
    done = 0
    for field, name in TABLES.items():
        s = d.get(field)
        if not s or s.startswith("@"):
            continue
        with open(os.path.join(aa, name), "wb") as f:
            f.write(base64.b64decode(s))
        d[field] = "@" + name
        done += 1
    if done:
        with open(path, "w", encoding="utf-8", newline="") as f:
            json.dump(d, f, ensure_ascii=False, separators=(",", ":"))
        print("split_catalog: catalog.json %d -> %d KB, %d tables beside it" % (before >> 10, os.path.getsize(path) >> 10, done))
    return done > 0


if __name__ == "__main__":
    for folder in sys.argv[1:]:
        split(folder)
