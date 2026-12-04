#!/usr/bin/env python3
"""Convert the game's VideoClips (the logo intros) into frames and sound the engine plays.
    convert_video.py --game <game folder> --out <GameData dir> [--width 640] [--height 360] [--fps 30]
For every VideoClip, its WebM (the .resource file's bytes at m_ExternalResources), and every video file under StreamingAssets
(played by URL; key url_<file name>), is decoded by ffmpeg (on PATH), a frame at a time:
    <out>/video/<key>.v360  "V360", u32 width, height, frames, fps x 1000, then per frame u32 offset and size, then
                            the frames: RGBA top row first (the engine's runtime pixels), each LZ4-block compressed;
                            a size with bit 31 set: the frame XOR the one before it (a full frame every 30)
    <out>/audio/<key>.ogg   its soundtrack (Ogg Vorbis, 48 kHz stereo), packed with the game's clips by stage_console
<key> is the converted object file's path below objects/ plus "_" and the path id, the identity textures and clips use.
Reads the game folder only.
"""
import argparse
import os
import struct
import subprocess
import sys
import tempfile
import time

import lz4.block
import numpy
import UnityPy


def key_for(objects_rel, path_id):
    rel = objects_rel.replace("\\", "/")
    if rel.endswith(".chob"):
        rel = rel[:-5]
    return rel.replace("/", "_") + "_%d" % path_id


def convert(data, rel, path_id, clip, out, w, h, fps, stats, every=30):
    """A VideoClip's WebM (bytes inside the .resource file) under its object's key."""
    res = clip.m_ExternalResources
    src = res.m_Source
    with open(os.path.join(data, os.path.basename(src)), "rb") as f:
        f.seek(res.m_Offset)
        webm = f.read(res.m_Size)
    with tempfile.TemporaryDirectory() as tmp:
        vin = os.path.join(tmp, "in.webm")
        open(vin, "wb").write(webm)
        encode(vin, key_for(rel, path_id), clip.m_Name, out, w, h, fps, stats, every)


def encode(vin, key, label, out, w, h, fps, stats, every=30):
    """A video file's frames (streamed from ffmpeg, one at a time) and soundtrack under key."""
    p = subprocess.Popen(["ffmpeg", "-hide_banner", "-loglevel", "error", "-i", vin, "-vf",
                          "fps=%g,scale=%d:%d:flags=area" % (fps, w, h), "-f", "rawvideo", "-pix_fmt", "rgba", "pipe:1"],
                         stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    size = w * h * 4
    # logo animations change little from frame to frame: a frame XOR the last, LZ4-packed, is far smaller (the
    # 640x360 intros 54 -> 26 MB, read as they play from the USB)
    os.makedirs(os.path.join(out, "video"), exist_ok=True)
    fn = os.path.join(out, "video", key + ".v360")
    body = fn + ".body"
    lens, prev, i = [], None, 0
    with open(body, "wb") as bf:
        while True:
            fr = p.stdout.read(size)
            if len(fr) < size:
                break
            cur = numpy.frombuffer(fr, dtype=numpy.uint8)
            if prev is None or i % every == 0:
                b = lz4.block.compress(fr, store_size=False); dl = False
            else:
                b = lz4.block.compress((cur ^ prev).tobytes(), store_size=False); dl = True
            bf.write(b)
            lens.append((len(b), dl))
            prev = cur
            i += 1
    err = p.stderr.read()
    if p.wait() != 0:
        os.remove(body)
        raise RuntimeError(err.decode(errors="replace")[:300])
    head = struct.pack("<4sIIII", b"V360", w, h, len(lens), int(round(fps * 1000)))
    at = len(head) + 8 * len(lens)
    table = bytearray()
    for n, dl in lens:
        table += struct.pack("<II", at, n | (0x80000000 if dl else 0))
        at += n
    with open(fn + ".tmp", "wb") as f, open(body, "rb") as bf:
        f.write(head)
        f.write(table)
        while True:
            chunk = bf.read(1 << 22)
            if not chunk:
                break
            f.write(chunk)
    os.remove(body)
    os.replace(fn + ".tmp", fn)
    stats["videos"] += 1
    stats["bytes"] += os.path.getsize(fn)
    os.makedirs(os.path.join(out, "audio"), exist_ok=True)
    ogg = os.path.join(out, "audio", key + ".ogg")
    a = subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-i", vin, "-vn", "-ac", "2", "-ar", "48000",
                        "-c:a", "libvorbis", "-q:a", "5", ogg], capture_output=True)
    has_audio = a.returncode == 0 and os.path.exists(ogg)
    print("  %s (%s): %d frames %dx%d at %g fps, %.1f MB%s" % (label, key, len(lens), w, h, fps,
                                                                os.path.getsize(fn) / 1048576, ", sound" if has_audio else ""))


def url_key(name):
    """The engine's key of a URL video (NVideoPlayer.UrlKey): url_ and its file name, other characters as _."""
    n = os.path.splitext(os.path.basename(name))[0]
    return "url_" + "".join(c if c.isalnum() or c in "-_" else "_" for c in n)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--game", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--width", type=int, default=640)
    ap.add_argument("--height", type=int, default=360)
    ap.add_argument("--fps", type=float, default=30)
    ap.add_argument("--only", help="only URL videos whose file name contains one of these (comma-separated)")
    ap.add_argument("--no-clips", action="store_true", help="skip the VideoClip assets (URL videos only)")
    a = ap.parse_args()
    datas = [d for d in os.listdir(a.game) if d.endswith("_Data") and os.path.exists(os.path.join(a.game, d, "globalgamemanagers"))]
    if not datas:
        sys.exit("not a Unity game folder: " + a.game)
    data = os.path.join(a.game, datas[0])
    stats = {"videos": 0, "bytes": 0}
    t0 = time.time()
    for name in [] if a.no_clips else sorted(f for f in os.listdir(data) if f.startswith("level") or f.endswith(".assets")):
        env = UnityPy.load(os.path.join(data, name))
        for fname, sf in list(env.files.items()):
            if not hasattr(sf, "objects"):
                continue
            for path_id, obj in sf.objects.items():
                if obj.type is None or obj.type.name != "VideoClip":
                    continue
                convert(data, os.path.basename(name) + ".chob", path_id, obj.read(), a.out, a.width, a.height, a.fps, stats)
    # videos played from a URL (VideoPlayer.url): StreamingAssets' video files (Cult of the Lamb's MMVideoPlayer/Videos)
    sa = os.path.join(data, "StreamingAssets")
    for root, _, fs in os.walk(sa):
        for f in sorted(fs):
            if f.lower().endswith((".mp4", ".webm", ".mov")) and (not a.only or any(k in f for k in a.only.split(","))):
                encode(os.path.join(root, f), url_key(f), f, a.out, a.width, a.height, a.fps, stats)
    print("convert_video: %d videos, %.1f MB in %.1f s" % (stats["videos"], stats["bytes"] / 1048576, time.time() - t0))
    return 0


if __name__ == "__main__":
    sys.exit(main())
