using System;
using System.Collections.Generic;
using System.IO;

namespace Unity360.Engine
{
    /// <summary>
    /// The converted files packed into objects/OBJECTS&lt;n&gt;.PAK (tools/stage_console.py: FILES.TXT lines
    /// "path\tpack\toffset\tlength"). On the console's USB drive each file opened cost 100-800 ms whatever its size
    /// (run 11: 118 opens of converted files over 100 ms, 26 s of the loads up to Game Biome Intro; the bundles folder
    /// holds 3,421 folders that FATX searches entry by entry). A packed file is a slice of one stream opened once per
    /// pack. Files not in a pack (the PC player's converted data) open as before.
    /// </summary>
    public static class PackFiles
    {
        static readonly Dictionary<string, (int pack, long at, long len)> slices =
            new Dictionary<string, (int, long, long)>(StringComparer.OrdinalIgnoreCase);
        static readonly List<string> packPaths = new List<string>();
        static FileStream[] packs = Array.Empty<FileStream>();
        /// <summary>Packed files opened, and the packs' own opens.</summary>
        public static int SliceOpens, PackOpens;

        static string Key(string path) => path.Replace('\\', '/');

        /// <summary>The pack (by its file name in folder) a FILES.TXT line names; its number.</summary>
        internal static int PackOf(string folder, string name)
        {
            string full = Key(Path.Combine(folder, name));
            int i = packPaths.IndexOf(full);
            if (i >= 0) return i;
            packPaths.Add(full);
            Array.Resize(ref packs, packPaths.Count);
            return packPaths.Count - 1;
        }

        internal static void Add(string path, int pack, long at, long len) => slices[Key(path)] = (pack, at, len);

        public static int Count => slices.Count;

        /// <summary>Whether the path is a packed file.</summary>
        public static bool Has(string path) => slices.ContainsKey(Key(path));

        /// <summary>The file for reading: a slice of its pack, or the file itself.</summary>
        public static Stream Open(string path)
        {
            if (slices.Count > 0 && slices.TryGetValue(Key(path), out var s))
            {
                var p = packs[s.pack];
                if (p == null)
                {
                    p = packs[s.pack] = new FileStream(packPaths[s.pack], FileMode.Open, FileAccess.Read, FileShare.Read, 1);
                    PackOpens++;
                }
                SliceOpens++;
                return new Slice(p, s.at, s.len);
            }
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        }

        /// <summary>The file's length in bytes.</summary>
        public static long Length(string path) =>
            slices.TryGetValue(Key(path), out var s) ? s.len : new FileInfo(path).Length;

        /// <summary>A packed file: reads place the shared pack stream each time, under its lock.</summary>
        sealed class Slice : Stream
        {
            readonly FileStream pack;
            readonly long at, len;
            long pos;

            public Slice(FileStream pack, long at, long len) { this.pack = pack; this.at = at; this.len = len; }

            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => len;
            public override long Position { get => pos; set => pos = value; }

            public override int Read(byte[] buffer, int offset, int count)
            {
                long left = len - pos;
                if (left <= 0 || count <= 0) return 0;
                if (count > left) count = (int)left;
                int n;
                lock (pack)   // one stream for every slice: a read from another thread must not move it mid-read
                {
                    pack.Seek(at + pos, SeekOrigin.Begin);
                    n = pack.Read(buffer, offset, count);
                }
                pos += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin)
            {
                pos = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? pos + offset : len + offset;
                return pos;
            }

            public override void Flush() { }
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
