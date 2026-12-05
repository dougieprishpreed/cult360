#!/usr/bin/env python3
"""Convert the game's VideoClips (the logo intros) into frames and sound the engine plays.
    convert_video.py --game <game folder> --out <GameData dir> [--width 640] [--height 360] [--fps 30]
For every VideoClip, its WebM (the .resource file's bytes at m_ExternalResources), and every video file under StreamingAssets
(played by URL; key url_<file name>), is re-encoded by ffmpeg (on PATH):
    <out>/video/<key>.m360  "M360", u32 width, height, frames, fps x 1000, the stream's offset (24), then an MPEG-1 video
                            elementary stream (640x360, 30 fps): the console decodes it natively (console/u360_video.c,
                            pl_mpeg), the PC's engine through ffmpeg. The first format, RGBA frames LZ4-packed (.v360),
                            took 2.8 GB for Cult of the Lamb's videos.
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

import UnityPy


def key_for(objects_rel, path_id):
    rel = objects_rel.replace("\\", "/")
    if rel.endswith(".chob"):
        rel = rel[:-5]
    return rel.replace("/", "_") + "_%d" % path_id


def convert(data, rel, path_id, clip, out, w, h, fps, stats, quality):
    """A VideoClip's WebM (bytes inside the .resource file) under its object's key."""
    res = clip.m_ExternalResources
    src = res.m_Source
    with open(os.path.join(data, os.path.basename(src)), "rb") as f:
        f.seek(res.m_Offset)
        webm = f.read(res.m_Size)
    with tempfile.TemporaryDirectory() as tmp:
        vin = os.path.join(tmp, "in.webm")
        open(vin, "wb").write(webm)
        encode(vin, key_for(rel, path_id), clip.m_Name, out, w, h, fps, stats, quality)


def encode(vin, key, label, out, w, h, fps, stats, quality):
    """A video file's picture as MPEG-1 and its soundtrack under key."""
    os.makedirs(os.path.join(out, "video"), exist_ok=True)
    fn = os.path.join(out, "video", key + ".m360")
    es = fn + ".m1v"
    # constant quality (qscale), a key frame every 2 s, B frames: pl_mpeg decodes them in display order
    r = subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-i", vin, "-an", "-vf",
                        "fps=%g,scale=%d:%d:flags=lanczos" % (fps, w, h), "-c:v", "mpeg1video", "-q:v", str(quality),
                        "-g", str(int(fps * 2)), "-bf", "2", "-f", "mpeg1video", es], capture_output=True)
    if r.returncode != 0:
        if os.path.exists(es):
            os.remove(es)
        raise RuntimeError(r.stderr.decode(errors="replace")[:300])
    with open(es, "rb") as f:
        body = f.read()
    frames = body.count(b"\x00\x00\x01\x00")   # picture start codes: one per frame
    with open(fn + ".tmp", "wb") as f:
        f.write(struct.pack("<4sIIIII", b"M360", w, h, frames, int(round(fps * 1000)), 24))
        f.write(body)
    os.remove(es)
    os.replace(fn + ".tmp", fn)
    old = os.path.join(out, "video", key + ".v360")
    if os.path.exists(old):
        os.remove(old)
    stats["videos"] += 1
    stats["bytes"] += os.path.getsize(fn)
    os.makedirs(os.path.join(out, "audio"), exist_ok=True)
    ogg = os.path.join(out, "audio", key + ".ogg")
    a = subprocess.run(["ffmpeg", "-hide_banner", "-loglevel", "error", "-y", "-i", vin, "-vn", "-ac", "2", "-ar", "48000",
                        "-c:a", "libvorbis", "-q:a", "5", ogg], capture_output=True)
    has_audio = a.returncode == 0 and os.path.exists(ogg)
    print("  %s (%s): %d frames %dx%d at %g fps, %.1f MB%s" % (label, key, frames, w, h, fps,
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
    ap.add_argument("--quality", type=int, default=4, help="MPEG-1 qscale, 2 (best) to 31")
    ap.add_argument("--only", help="only videos whose file name, clip name or key contains one of these (comma-separated)")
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
                clip = obj.read()
                key = key_for(os.path.basename(name) + ".chob", path_id)
                if a.only and not any(k in clip.m_Name or k in key for k in a.only.split(",")):
                    continue
                convert(data, os.path.basename(name) + ".chob", path_id, clip, a.out, a.width, a.height, a.fps, stats, a.quality)
    # videos played from a URL (VideoPlayer.url): StreamingAssets' video files (Cult of the Lamb's MMVideoPlayer/Videos)
    sa = os.path.join(data, "StreamingAssets")
    for root, _, fs in os.walk(sa):
        for f in sorted(fs):
            if f.lower().endswith((".mp4", ".webm", ".mov")) and (not a.only or any(k in f for k in a.only.split(","))):
                encode(os.path.join(root, f), url_key(f), f, a.out, a.width, a.height, a.fps, stats, a.quality)
    print("convert_video: %d videos, %.1f MB in %.1f s" % (stats["videos"], stats["bytes"] / 1048576, time.time() - t0))
    return 0


if __name__ == "__main__":
    sys.exit(main())
