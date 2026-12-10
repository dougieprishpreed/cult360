using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;

namespace Unity360.Engine
{
    /// <summary>
    /// Where a large byte value of the data (a TextAsset's m_Script, 64 KB and up) lies in its CHOB file, for code that
    /// reads it a part at a time later rather than holding the whole array (Cult360.Fixes' Spine reader keeps a
    /// skeleton's place and reads one skin's or one animation's bytes when it is first used).
    /// </summary>
    public static class Blobs
    {
        public const int NoteBytes = 64 << 10;

        sealed class Where { public string Path; public long Offset; }

        static readonly ConditionalWeakTable<byte[], Where> where = new ConditionalWeakTable<byte[], Where>();

        // a few files open for these reads (most recent first)
        static readonly List<(string Path, FileStream Stream)> open = new List<(string, FileStream)>();

        public static long ReadCount, ReadBytes;

        internal static void Note(byte[] bytes, string path, long offset)
        {
            if (bytes == null || path == null) return;
            where.AddOrUpdate(bytes, new Where { Path = path, Offset = offset });
        }

        /// <summary>The file and offset bytes[0] was read from, if it is a noted value of the data.</summary>
        public static bool Locate(byte[] bytes, out string path, out long offset)
        {
            if (bytes != null && where.TryGetValue(bytes, out var w)) { path = w.Path; offset = w.Offset; return true; }
            path = null; offset = 0;
            return false;
        }

        /// <summary>
        /// A TextAsset whose bytes were left in their file (1 MB or more: the CHIX hole, tools/console_trims.py): that
        /// file, the offset of the first byte and the count, without reading them. False for bytes held in memory.
        /// </summary>
        public static bool LocateText(UnityEngine.TextAsset text, out string path, out long offset, out int count)
        {
            if (text == null) { path = null; offset = 0; count = 0; return false; }
            return Icalls.TextAssetFile(text, out path, out offset, out count);
        }

        /// <summary>count bytes of the file at offset into dst at at.</summary>
        public static void ReadAt(string path, long offset, byte[] dst, int at, int count)
        {
            FileStream fs = null;
            for (int i = 0; i < open.Count; i++)
                if (open[i].Path == path)
                {
                    fs = open[i].Stream;
                    if (i > 0) { var e = open[i]; open.RemoveAt(i); open.Insert(0, e); }
                    break;
                }
            if (fs == null)
            {
                fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
                open.Insert(0, (path, fs));
                if (open.Count > 4) { open[open.Count - 1].Stream.Dispose(); open.RemoveAt(open.Count - 1); }
            }
            fs.Seek(offset, SeekOrigin.Begin);
            ChobFile.ReadFully(fs, dst, at, count);
            ReadCount++;
            ReadBytes += count;
        }
    }
}
