using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Unity360.Engine
{
    /// <summary>A PPtr as stored: file index (0 = same file, n = externals[n-1]) and path id.</summary>
    public readonly struct PPtr
    {
        public readonly int FileId;
        public readonly long PathId;
        public PPtr(int f, long p) { FileId = f; PathId = p; }
        public bool IsNull => PathId == 0;
        public override string ToString() => "PPtr(" + FileId + "," + PathId + ")";
    }

    public sealed class ChobObject
    {
        // PathId, ClassId and Type are read from File's index by Rec: the object held copies of them (16 bytes each of
        // 146,000 objects made by the PC's census run to the first gameplay scene, 2026-12-10)
        public long PathId => File.IdOf(Rec);
        public int ClassId => File.ClassOf(Rec);
        public string Type => File.TypeOf(Rec);
        public ChobFile File;
        // The value tree is parsed when first read: a file's objects are
        // indexed at load, and most of them are never looked at (memory).
        /// <summary>U360_TRACE_MEM=1: trees parsed per type (count, raw bytes).</summary>
        public static readonly Dictionary<string, (int n, long bytes)> ParseStats =
            Environment.GetEnvironmentVariable("U360_TRACE_MEM") == "1" ? new Dictionary<string, (int, long)>() : null;
        // Its record in File's index: the offset, length and hole below are read from there. The object held its own
        // copies of them and of the file's bytes, path and strings (~88 bytes each on the console's 32-bit heap, 146,000
        // made by the PC's intro, 2026-12-09); now ~40.
        internal int Rec;
        byte[] Data => File?.data;                        // the file's bytes (small files), or null: read from the file
        string[] Strings => unparsed ? File?.strings : null;   // non-null until parsed
        internal int Offset => File.OffsetOf(Rec);
        internal int Length => File.LengthOf(Rec);
        // A font's m_FontData (or another hole value) of 1 MB or more inside the object, found when a large file is
        // indexed: reads of the object leave it out (it becomes a ChobBlob), so a font costs its few other bytes until
        // it's drawn.
        internal long HoleAt => File.HoleOf(Rec, out _);   // file offset of its first byte
        internal int HoleLen { get { File.HoleOf(Rec, out int n); return n; } }
        object tree;
        // unparsed: not parsed yet, or its tree let go (parsed again when asked for). kept: parsed from its file under
        // the tree budget, so its tree can be let go (the parsed-tree cache: over TreeBudget (estimated bytes), the trees
        // used longest ago are let go; trees set at run time are kept).
        bool unparsed = true, kept;
        // A small object read from the drive keeps its bytes for the next parse (SmallAgainBytes, up to
        // SmallAgainBudget in all, the first read first: the boot's, title's and slot select's objects, the ones read again
        // most): the slot select's choice read fifteen audio mixer snapshots of under 100 bytes again, a block
        // read each from the USB, a 238 ms frame, once the console held no file whole.
        byte[] again;
        static long againBytes;
        /// <summary>
        /// The bytes kept for small objects, at most (U360_SMALL_AGAIN_KB, default 2 MB: the boot's, title's and slot
        /// select's come to 1.9 MB; 4 MB took the first map's too, the heap 4 MB higher after every load).
        /// </summary>
        static readonly string traceStackType = Environment.GetEnvironmentVariable("U360_TRACE_READS_STACK")?.Split(':')[0];
        static int traceStackLeft = Environment.GetEnvironmentVariable("U360_TRACE_READS_STACK")?.Split(':') is string[] tsp && tsp.Length > 1 && int.TryParse(tsp[1], out int tsn) ? tsn : 3;
        public static long SmallAgainBudget = long.TryParse(Environment.GetEnvironmentVariable("U360_SMALL_AGAIN_KB"), out var sa) ? sa << 10 : 2L << 20;
        const int SmallAgainBytes = 4096;
        long lastUse;
        int cost;
        static long clock, treeBytes;
        static readonly List<ChobObject> cached = new List<ChobObject>();
        /// <summary>Estimated bytes of parsed trees kept before the oldest are dropped (the console host sets it).</summary>
        public static long TreeBudget = long.TryParse(Environment.GetEnvironmentVariable("U360_TREE_BUDGET_MB"), out var mb) ? mb << 20 : long.MaxValue;
        public static int TreesDropped, TreesReparsed;
        /// <summary>Bytes the parses allocated (the trees themselves; the SCENE costs line).</summary>
        public static long ParseAllocated;

        // Objects read from the drive for one parse land here (up to 256 KB; larger ones get their own array).
        static byte[] scratch = new byte[64 << 10];
        static byte[] Scratch(int n)
        {
            if (n > 256 << 10) return new byte[n];
            if (scratch.Length < n) scratch = new byte[Math.Max(n, scratch.Length * 2)];
            return scratch;
        }
        /// <summary>
        /// While a scene is built or activated (SceneLoad sets it): every DropCollectBytes of parsed trees let go by the
        /// budget, a full collection. A tree kept in the cache lives through the young collections into the oldest
        /// generation, and let go it stays until a full one: a load let 20-30 MB of them pile up (the map's activation
        /// 53 -> 81 MB on the PC, its unload pass back to 48; Map_UI's Awake allocated 11.7 MB and kept 1.8, most of it
        /// clip and sprite trees), and the console's player memory steps up 16 MB for good at such a peak.
        /// Every 32 MB since the console takes the collector's unused pages back (console/u360_imports.c, "the
        /// collector's memory"): a peak's pages return to the textures after the load, and at 16 MB Glumstone's first
        /// load spent 14 of its ~50 s in 20 of these collections (the forty-third run). U360_DROP_COLLECT_MB (0: never).
        /// </summary>
        public static bool LoadPhase;
        public static long DropCollectBytes = (long.TryParse(Environment.GetEnvironmentVariable("U360_DROP_COLLECT_MB"), out var dc) ? dc : 32) << 20;
        public static int DropCollects;
        public static long DropCollectTicks;
        static long droppedSince;

        /// <summary>
        /// The object's bytes at buf[at..]: its file's, the batch's read ahead, or read from the drive (the shared scratch
        /// buffer: good until the next read). holeAt: where its font data was left out, or -1.
        /// </summary>
        void Fetch(out byte[] buf, out int at, out int holeAt, bool once = false)
        {
            buf = Data;
            at = Offset; holeAt = -1;
            if (buf == null && again != null) { buf = again; at = 0; }
            else if (buf == null && InBatch(out var bb, out var bat)) { buf = bb; at = bat; }
            else if (buf == null)
            {
                // From the drive, through the block cache: the object's bytes, less its font data. Into the
                // shared scratch buffer unless they are kept for the next parse (the parse copies out what it
                // keeps: a buffer per object was a third of a scene build's garbage).
                int pre = HoleLen > 0 ? (int)(HoleAt - Offset) : Length, post = HoleLen > 0 ? Length - pre - HoleLen : 0;
                int len = pre + post;
                bool keep = !once && HoleLen == 0 && len <= SmallAgainBytes && againBytes + len <= SmallAgainBudget && File?.SourcePath != null
                    && !ChobFile.LowMemory;   // (low on memory: none kept)
                buf = keep ? new byte[len] : Scratch(len);
                int blocks0 = ChobFile.BlockReads;
                File.ReadAt(Offset, buf, 0, pre);
                if (post > 0) File.ReadAt(HoleAt + HoleLen, buf, pre, post);
                ChobFile.ObjectReads++;
                ChobFile.ObjectBytes += len;
                if (ChobFile.TraceReads)
                {
                    Console.WriteLine($"READ {File?.Name} {Offset} {Length} {HoleLen} {Type} {PathId} frame {Clock.FrameCount}{(kept ? " again" : "")} blocks {ChobFile.BlockReads - blocks0}");
                    // U360_TRACE_READS_STACK=Type[:n]: the first n reads of that type with their stacks (who parses them)
                    if (traceStackType != null && Type == traceStackType && traceStackLeft-- > 0) Console.WriteLine("READSTACK " + Environment.StackTrace);
                }
                at = 0;
                if (HoleLen > 0) holeAt = pre;
                else if (keep)
                {
                    again = buf;
                    againBytes += len;
                }
            }
        }

        /// <summary>
        /// The object's encoded value for a reader that builds no tree (Sprites.FromBytes): false when it has a tree (one
        /// set at run time may differ from the file) or a part left out. The bytes are good until the next read; once: they
        /// are not kept for another (small objects' are, SmallAgainBudget).
        /// </summary>
        internal static readonly bool CheckEncoded = Environment.GetEnvironmentVariable("U360_SPRITE_CHECK") == "1";
        internal bool Encoded(out ChobCursor c, bool once = false)
        {
            c = default;
            if (!unparsed || HoleLen > 0) return false;
            lastUse = ++clock;
            Fetch(out var buf, out int at, out _, once);
            c = new ChobCursor(buf, at, Strings);
            return true;
        }

        public object Tree
        {
            get
            {
                lastUse = ++clock;
                if (unparsed)
                {
                    if (kept) TreesReparsed++;
                    Fetch(out var buf, out int at, out int holeAt);
                    var rd = ChobFile.Reader.For(buf, at, Strings, File?.SourcePath, Offset - at, holeAt, HoleLen, HoleAt, File?.Shapes);
                    long a0 = GC.GetAllocatedBytesForCurrentThread();
                    try { tree = rd.Value(); }
                    finally { rd.Done(); }
                    ParseAllocated += GC.GetAllocatedBytesForCurrentThread() - a0;
                    if (ParseStats != null)
                    {
                        ParseStats.TryGetValue(Type, out var st);
                        ParseStats[Type] = (st.n + 1, st.bytes + Length);
                    }
                    bool budgeted = File?.SourcePath != null && TreeBudget != long.MaxValue;
                    if (budgeted)
                    {
                        kept = true;
                        cost = (int)Math.Min(int.MaxValue, 64 + Length * 6L);   // boxed trees run ~6x their encoded size
                        treeBytes += cost;
                        cached.Add(this);
                    }
                    unparsed = false;
                    if (budgeted && treeBytes > TreeBudget) Trim(this, TreeBudget);
                    else if (budgeted && treeBytes > TreeBudget / 4 && ChobFile.LowMemory) Trim(this, TreeBudget / 4);
                    if (LoadPhase && DropCollectBytes > 0 && droppedSince >= DropCollectBytes && (AssetUnload.Roomy(GC.GetTotalMemory(false)) ? droppedSince >= 3 * DropCollectBytes : true) && !ChobFile.Ample)
                    {
                        droppedSince = 0;
                        long c0 = System.Diagnostics.Stopwatch.GetTimestamp();
                        GC.Collect();
                        DropCollectTicks += System.Diagnostics.Stopwatch.GetTimestamp() - c0;
                        DropCollects++;
                    }
                }
                return tree;
            }
            set { tree = value; unparsed = false; kept = false; }
        }

        /// <summary>AssetUnload's pass, after the files no longer read went: the small objects' kept bytes still held.</summary>
        internal static void RecountAgain(IEnumerable<ChobFile> live)
        {
            long n = 0;
            foreach (var f in live) foreach (var o in f.Made) if (o.again != null) n += o.again.Length;
            againBytes = n;
        }

        /// <summary>AssetUnload's pass: every parsed tree read from a file is let go (they are parsed again when asked for).</summary>
        internal static void DropTrees()
        {
            foreach (var o in cached)
            {
                if (!o.kept || o.tree == null) continue;   // set at run time: kept
                o.tree = null;
                o.unparsed = true;
                TreesDropped++;
            }
            cached.Clear();
            treeBytes = 0;
        }

        /// <summary>
        /// Lets go of the least recently used parsed trees down to 3/4 of the budget, never the
        /// one being handed out: a tree over 3/4 of the budget let itself go, the getter returned
        /// null and cleared its strings for good (the localization table's elements came out null).
        /// </summary>
        static void Trim(ChobObject keep, long budget)
        {
            cached.Sort((a, b) => a.lastUse.CompareTo(b.lastUse));
            int i = 0;
            bool kept = false;
            for (; i < cached.Count && treeBytes > budget * 3 / 4; i++)
            {
                var o = cached[i];
                if (o == keep) { kept = true; continue; }
                if (!o.kept || o.tree == null) { treeBytes -= o.cost; continue; }
                o.tree = null;
                o.unparsed = true;
                treeBytes -= o.cost;
                droppedSince += o.cost;
                TreesDropped++;
            }
            cached.RemoveRange(0, i);
            if (kept) cached.Add(keep);
        }
        public object this[string key] => Unity360.Engine.Tree.Get(Tree, key);

        /// <summary>Fields read from an object's first bytes without parsing the rest (Head), and of those the ones read from the drive.</summary>
        public static int FirstReads, FirstDriveReads;
        static readonly byte[] firstBuf = new byte[256];

        /// <summary>
        /// The object's top-level field key when it lies in its first 256 bytes and holds a plain value (a named
        /// asset's m_Name, a component's m_GameObject or m_Enabled, a script's m_Script), read without parsing the
        /// rest; otherwise the parsed tree's. A scene load named every asset it built through a whole parse: the
        /// room's 534 meshes (19 MB) were each parsed for their name, let go by the tree budget and parsed again
        /// for their vertices; its components were parsed for m_Enabled and again for their fields.
        /// </summary>
        // ---- Batched reads (SceneBuild: a scene, a prefab's shell, a copy made from data)
        // The objects a build is about to parse, read from the drive in file order: sorted by offset, neighbours less
        // than BatchGap apart read as one run (at most BatchRun bytes) into the batch's arena, where Tree and Head take
        // any object lying wholly inside a run until the outermost build ends. Run 12 (build 45): Game Biome Intro's
        // rooms (BiomeGenerator.InstantiatePrefabs, 8,400 and 5,300 GameObjects) were walked parent to child, each
        // GameObject and Transform parsed twice (the walk, then the build; the trees between let go by the budget),
        // at offsets in no useful order: 25,000 32 KB block reads (~800 MB) for 7 MB of objects, the console's 1.3 GB
        // two-minute frame. In file order: ~1,500 reads, ~20 MB.
        // The runs read: per file, sorted by their first byte; an object wholly inside one is parsed from it (its
        // neighbours too, asked for or not: a prefab's hierarchy walked a level at a time reads its span once).
        internal sealed class Run { public long Start; public int Len; public byte[] Buf; public int At; }
        static Dictionary<ChobFile, List<Run>> batchRuns = new Dictionary<ChobFile, List<Run>>();
        static List<byte[]> batchArena = new List<byte[]>();
        static int batchArenaUsed, batchDepth;
        static long batchBytes;
        // Neighbours up to 128 KB apart are read as one run, up to 1 MB. Run 14 (build 47b) timed the console's reads at
        // offsets in the object pack: ~6 ms a request and ~24 MB/s (Splash frame 3: 3,400 reads and 120 MB in 25 s;
        // the Main Menu's load: 222 reads and 8 MB in 1.7 s), so a gap costs as much as a new request at ~140 KB.
        const int BatchGap = 128 << 10, BatchRun = 1 << 20;
        // The arena's 1 MB chunks kept for the next batch (large objects: run 14's Main Menu load made and dropped
        // ~0.5 MB of arena a frame, and the collector compacted the whole heap every 64 frames, 760 ms each time).
        static readonly Stack<byte[]> batchPool = new Stack<byte[]>();
        const int BatchPoolChunks = 4;
        /// <summary>The batch's runs at most (MB, U360_BATCH_MB; half when memory is low; 0: no batched reads).</summary>
        public static int BatchMB = int.TryParse(Environment.GetEnvironmentVariable("U360_BATCH_MB"), out var bmb) ? bmb : 16;
        public static long BatchRuns, BatchRunBytes, BatchObjects, BatchHits;
        static readonly List<ChobObject> batchWant = new List<ChobObject>();
        struct Want { public ChobFile File; public int Off, Len; public ChobObject Obj; }
        static Want[] batchSpan = new Want[256];

        /// <summary>A batch's runs carried from one slice of a build to its next (a scene load across frames).</summary>
        public sealed class BatchKept
        {
            internal Dictionary<ChobFile, List<Run>> Runs;
            internal List<byte[]> Arena;
            internal int Used;
            internal long Bytes;
        }

        /// <summary>A build begins (nested builds share the outermost one's batch).</summary>
        public static void BatchBegin()
        {
            if (batchDepth++ == 0) ChobFile.IndexPagesWide = true;
        }

        /// <summary>A build ends: the outermost one lets the batch's bytes go.</summary>
        public static void BatchEnd()
        {
            if (--batchDepth > 0) return;
            batchDepth = 0;
            BatchClear();
            ChobFile.IndexPagesWide = false;
            ChobFile.TrimIndexPages();
        }

        /// <summary>The batch's runs let go, its chunks kept for the next one (none when memory is low).</summary>
        static void BatchClear()
        {
            batchRuns.Clear();
            if (ChobFile.LowMemory) batchPool.Clear();
            foreach (var c in batchArena)
                if (c.Length == BatchRun && batchPool.Count < BatchPoolChunks && !ChobFile.LowMemory) batchPool.Push(c);
            batchArena.Clear();
            batchArenaUsed = 0;
            batchBytes = 0;
        }

        /// <summary>
        /// The outermost build's batch let go now (a scene load's next window of objects follows); nested builds keep it.
        /// </summary>
        public static void BatchDrop()
        {
            if (batchDepth == 1) BatchClear();
        }

        /// <summary>
        /// The outermost build's batch handed to its caller before BatchEnd, to be put back by BatchRestore at its next
        /// slice: a scene load is built a few milliseconds a frame, and run 14 (build 47b) read the same 1,024
        /// GameObjects and their components (~1,700 objects) again every frame of the Main Menu's load, made one of
        /// them and let the rest go: 1,000,000 objects (770 MB) in 1,000 frames of 110-220 ms. Null when memory is low
        /// or there is nothing to keep.
        /// </summary>
        public static BatchKept BatchSave()
        {
            if (batchDepth != 1 || batchRuns.Count == 0 || ChobFile.LowMemory) return null;
            var k = new BatchKept { Runs = batchRuns, Arena = batchArena, Used = batchArenaUsed, Bytes = batchBytes };
            batchRuns = new Dictionary<ChobFile, List<Run>>();
            batchArena = new List<byte[]>();
            batchArenaUsed = 0;
            batchBytes = 0;
            return k;
        }

        /// <summary>A batch kept by BatchSave put back (right after the outermost BatchBegin).</summary>
        public static void BatchRestore(BatchKept k)
        {
            if (k == null || batchDepth != 1 || batchRuns.Count != 0) return;
            batchRuns = k.Runs;
            batchArena = k.Arena;
            batchArenaUsed = k.Used;
            batchBytes = k.Bytes;
        }

        /// <summary>The run holding all of [off, off + len) of f, or null.</summary>
        static Run RunOf(ChobFile f, long off, int len)
        {
            if (f == null || !batchRuns.TryGetValue(f, out var list)) return null;
            int lo = 0, hi = list.Count - 1, best = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                if (list[mid].Start <= off) { best = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (best < 0) return null;
            var r = list[best];
            return off + len <= r.Start + r.Len ? r : null;
        }

        /// <summary>This object's bytes in a run of the batch (whole objects only, never one with a hole).</summary>
        bool InBatch(out byte[] buf, out int at)
        {
            buf = null; at = 0;
            if (batchRuns.Count == 0 || HoleLen != 0) return false;
            var r = RunOf(File, Offset, Length);
            if (r == null) return false;
            buf = r.Buf;
            at = r.At + (int)(Offset - r.Start);
            BatchHits++;
            return true;
        }

        /// <summary>Reads the objects of objs not yet in memory, in file order (inside BatchBegin/BatchEnd only).</summary>
        public static void Prefetch(List<ChobObject> objs)
        {
            if (batchDepth == 0 || BatchMB <= 0 || objs.Count == 0) return;
            long cap = (long)(ChobFile.LowMemory ? BatchMB / 2 : BatchMB) << 20;
            batchWant.Clear();
            foreach (var o in objs)
                if (o != null && o.unparsed && o.again == null && o.File != null && o.File.data == null && o.File.SourcePath != null
                    && !o.File.IsHot && o.HoleLen == 0)
                    batchWant.Add(o);
            if (batchWant.Count < 2) return;
            // the records in index order (each index page read once), then the objects in file order
            batchWant.Sort((a, b) => a.File != b.File ? RuntimeHelpersHash(a.File).CompareTo(RuntimeHelpersHash(b.File)) : a.Rec.CompareTo(b.Rec));
            int n = 0;
            if (batchSpan.Length < batchWant.Count) batchSpan = new Want[Math.Max(batchWant.Count, batchSpan.Length * 2)];
            foreach (var o in batchWant)
            {
                int off = o.Offset, len = o.Length;
                if (RunOf(o.File, off, len) != null) continue;   // read already (a neighbour's run)
                batchSpan[n++] = new Want { File = o.File, Off = off, Len = len, Obj = o };
            }
            Array.Sort(batchSpan, 0, n, WantOrder.It);
            int i = 0;
            while (i < n)
            {
                var f = batchSpan[i].File;
                long start = batchSpan[i].Off, end = start + batchSpan[i].Len;
                int j = i + 1;
                while (j < n && batchSpan[j].File == f)
                {
                    long o = batchSpan[j].Off, e = o + batchSpan[j].Len;
                    if (o - end > BatchGap || Math.Max(end, e) - start > BatchRun) break;
                    end = Math.Max(end, e);
                    j++;
                }
                int len = (int)(end - start);
                if (batchBytes + len > cap) break;   // full: the rest read as before
                byte[] chunk;
                int at;
                if (len > BatchRun) { chunk = new byte[len]; at = 0; batchArena.Add(chunk); }   // one object past 1 MB
                else
                {
                    if (batchArena.Count == 0 || batchArena[batchArena.Count - 1].Length != BatchRun || batchArenaUsed + len > BatchRun)
                    {
                        batchArena.Add(batchPool.Count > 0 ? batchPool.Pop() : new byte[BatchRun]);
                        batchArenaUsed = 0;
                    }
                    chunk = batchArena[batchArena.Count - 1];
                    at = batchArenaUsed;
                    batchArenaUsed += len;
                }
                f.ReadRaw(start, chunk, at, len);
                BatchRuns++;
                BatchRunBytes += len;
                batchBytes += len;
                BatchObjects += j - i;
                if (!batchRuns.TryGetValue(f, out var list)) batchRuns[f] = list = new List<Run>();
                var run = new Run { Start = start, Len = len, Buf = chunk, At = at };
                int pos = list.Count;
                while (pos > 0 && list[pos - 1].Start > start) pos--;
                list.Insert(pos, run);
                i = j;
            }
            for (int k = 0; k < n; k++) batchSpan[k] = default;
        }

        sealed class WantOrder : IComparer<Want>
        {
            public static readonly WantOrder It = new WantOrder();
            public int Compare(Want a, Want b) => a.File != b.File ? RuntimeHelpersHash(a.File).CompareTo(RuntimeHelpersHash(b.File)) : a.Off.CompareTo(b.Off);
        }

        static int RuntimeHelpersHash(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);

        public object Head(string key)
        {
            if (!unparsed) return Unity360.Engine.Tree.Get(tree, key);
            byte[] buf;
            int at, end;
            if (Data != null) { buf = Data; at = Offset; end = Offset + Length; }
            else if (again != null) { buf = again; at = 0; end = again.Length; }
            else if (InBatch(out var bb, out var bat)) { buf = bb; at = bat; end = bat + Length; }
            else
            {
                int n = Math.Min(Length, firstBuf.Length);
                if (HoleLen > 0 && HoleAt - Offset < n) n = (int)(HoleAt - Offset);
                if (n < 9 || File == null) return Unity360.Engine.Tree.Get(Tree, key);
                File.ReadAt(Offset, firstBuf, 0, n);
                FirstDriveReads++;
                buf = firstBuf; at = 0; end = n;
            }
            if (end - at >= 5 && buf[at] == 9)
            {
                uint count = ChobFile.U32At(buf, at + 1);
                int p = at + 5;
                uint i = 0;
                for (; i < count && p + 4 <= end; i++)
                {
                    uint k = ChobFile.U32At(buf, p);
                    p += 4;
                    if (k < (uint)Strings.Length && Strings[k] == key)
                    {
                        if (PlainAt(buf, p, end, out var v)) { FirstReads++; return v; }
                        break;
                    }
                    p = SkipTo(buf, p, end, 0);
                    if (p < 0) break;
                }
                if (i == count && p >= 0) { FirstReads++; return null; }   // the whole object read: no such field
            }
            return Unity360.Engine.Tree.Get(Tree, key);
        }

        /// <summary>A plain value (no list, map or bytes) at p, when it lies before end.</summary>
        static bool PlainAt(byte[] d, int p, int end, out object v)
        {
            v = null;
            if (p >= end) return false;
            switch (d[p++])
            {
                case 0: return true;
                case 1: v = false; return true;
                case 2: v = true; return true;
                case 3:
                    {
                        ulong z = 0; int shift = 0; byte b;
                        do { if (p >= end || shift > 63) return false; b = d[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
                        v = (long)(z >> 1) ^ -(long)(z & 1);
                        return true;
                    }
                case 4: if (p + 4 > end) return false; v = BitConverter.Int32BitsToSingle((int)ChobFile.U32At(d, p)); return true;
                case 5: if (p + 8 > end) return false; v = BitConverter.Int64BitsToDouble((long)(ChobFile.U32At(d, p) | (ulong)ChobFile.U32At(d, p + 4) << 32)); return true;
                case 6:
                    {
                        if (p + 4 > end) return false;
                        long len = ChobFile.U32At(d, p);
                        if (p + 4 + len > end) return false;
                        v = Encoding.UTF8.GetString(d, p + 4, (int)len);
                        return true;
                    }
                case 10:
                    if (p + 12 > end) return false;
                    v = new PPtr((int)ChobFile.U32At(d, p), (long)(ChobFile.U32At(d, p + 4) | (ulong)ChobFile.U32At(d, p + 8) << 32));
                    return true;
            }
            return false;
        }

        /// <summary>Where the value at p ends, or -1 when it runs past end.</summary>
        static int SkipTo(byte[] d, int p, int end, int depth)
        {
            if (p >= end || depth > 16) return -1;
            switch (d[p++])
            {
                case 0: case 1: case 2: return p;
                case 3: while (p < end && (d[p] & 0x80) != 0) p++; return p < end ? p + 1 : -1;
                case 4: return p + 4 <= end ? p + 4 : -1;
                case 5: return p + 8 <= end ? p + 8 : -1;
                case 6: case 7: { if (p + 4 > end) return -1; long q = p + 4L + ChobFile.U32At(d, p); return q <= end ? (int)q : -1; }
                case 8:
                    {
                        if (p + 4 > end) return -1;
                        uint n = ChobFile.U32At(d, p); p += 4;
                        for (uint j = 0; j < n; j++) { p = SkipTo(d, p, end, depth + 1); if (p < 0) return -1; }
                        return p;
                    }
                case 9:
                    {
                        if (p + 4 > end) return -1;
                        uint n = ChobFile.U32At(d, p); p += 4;
                        for (uint j = 0; j < n; j++) { if (p + 4 > end) return -1; p = SkipTo(d, p + 4, end, depth + 1); if (p < 0) return -1; }
                        return p;
                    }
                case 10: return p + 12 <= end ? p + 12 : -1;
            }
            return -1;
        }

        /// <summary>The parsed tree if there is one (nothing is parsed by asking).</summary>
        internal object Parsed => unparsed ? null : tree;

        /// <summary>
        /// U360_TRACE_MEM: what the parsed trees and still-held file bytes
        /// cost, by type (bytes estimated from the .NET object layout: a map
        /// entry ~40, a list slot 8 + a boxed number 24).
        /// </summary>
        /// <summary>The open files one a line (the census's): records, objects made, trees parsed, the types made.</summary>
        public static IEnumerable<string> FileLines(IEnumerable<ChobFile> files)
        {
            foreach (var f in files.OrderByDescending(x => x.Count))
            {
                int parsed = 0;
                var types = new Dictionary<string, int>();
                foreach (var o in f.Made)
                {
                    if (o.Parsed != null) parsed++;
                    types.TryGetValue(o.Type ?? "?", out int tn); types[o.Type ?? "?"] = tn + 1;
                }
                yield return $"{f.Path} records {f.Count} made {f.MadeCount} parsed {parsed}: "
                    + string.Join(", ", types.OrderByDescending(k => k.Value).Take(4).Select(k => k.Key + " " + k.Value));
            }
        }

        public static string Census(IEnumerable<ChobFile> files)
        {
            var by = new Dictionary<string, (int n, long bytes)>();
            long held = 0, indexed = 0, made = 0, tableChars = 0;
            int nfiles = 0;
            var tables = new HashSet<string[]>();
            foreach (var f in files)
            {
                nfiles++;
                indexed += f.Count;
                made += f.MadeCount;
                if (f.data != null) held += f.data.Length;
                if (f.strings != null && tables.Add(f.strings)) foreach (var x in f.strings) tableChars += x?.Length ?? 0;
                foreach (var o in f.Made)
                {
                    var t = o.Parsed;
                    if (t == null) continue;
                    by.TryGetValue(o.Type, out var st);
                    by[o.Type] = (st.n + 1, st.bytes + Size(t));
                }
            }
            // An object's index entry is ~15 bytes and its slot for a made object 4 (a map's ~28 while few are made); a made ChobObject ~40 more on the console's 32-bit heap.
            var sb = new StringBuilder($"TREES file bytes held {held >> 20} MB, small objects' bytes kept {againBytes >> 10} KB; {nfiles} files index {indexed} objects (~{indexed * 19 >> 20} MB), {made} made (~{made * 40 >> 20} MB), "
                + $"string tables {tables.Count} (~{(tableChars * 2 + tables.Count * 0L) >> 20} MB of characters);");
            long total = 0;
            foreach (var kv in by) total += kv.Value.bytes;
            sb.Append($" trees {total >> 20} MB:");
            var list = new List<KeyValuePair<string, (int n, long bytes)>>(by);
            list.Sort((a, b) => b.Value.bytes.CompareTo(a.Value.bytes));
            for (int i = 0; i < list.Count && i < 12; i++) sb.Append($" {list[i].Key} {list[i].Value.n}/{list[i].Value.bytes >> 20} MB");
            return sb.ToString();
        }

        static long Size(object v)
        {
            switch (v)
            {
                case Dictionary<string, object> m:
                    { long s = 80 + m.Count * 40L; foreach (var x in m.Values) s += Size(x); return s; }
                case ChobMap cm:
                    { long s = 40 + cm.Count * 8L; foreach (var x in cm.Values) s += Size(x); return s; }
                case List<object> l:
                    { long s = 40 + l.Capacity * 8L; foreach (var x in l) s += Size(x); return s; }
                case byte[] b: return 24 + b.Length;
                case float[] f: return 24 + 4L * f.Length;
                case long[] a: return 24 + 8L * a.Length;
                case string str: return 0;   // shared with the file's string table mostly
                case null: return 0;
                default: return 24;          // a boxed number or bool, a PPtr
            }
        }
    }

    /// <summary>One converted Unity serialized file (tools/convert_objects.py, CHOB v1).</summary>
    public sealed class ChobFile
    {
        public string Name;
        /// <summary>The classes of its MonoScripts asked for so far (AssetDb.ScriptType).</summary>
        internal Dictionary<long, Type> ScriptTypes;
        /// <summary>Path below GameData/objects without the extension's effect on lookups (e.g. bundles/atlas_x/CAB-y.chob).</summary>
        public string Path = "";
        public string[] Externals;
        /// <summary>The .chob file on disk (large files' objects are read from it when first parsed).</summary>
        public string SourcePath;
        // The objects' index in file order, from the converter's 32-byte CHIX records (PathId, ClassId, type string,
        // offset, length, a hole's at/length) kept as arrays: 18 bytes an object (the class and type as one of the file's
        // few kinds, the rare holes aside). The PC's intro (2026-12-09) held 174 files' 535,000 records, 17 MB as the
        // records themselves. A ChobObject is made when the object is first looked up and kept in its record's slot: the
        // menu's 136 files index 324k objects and 41 of them are parsed, and a ChobObject per object with its map entry
        // and list slot was ~45 MB of the console's heap (~112 B each).
        // (2026-12-10: the lengths as ushort (the rare longer ones in bigLens), the kinds as bytes when the file has 256
        // or fewer, and the made objects in a map while they are few: the census run's 561,000 records in 172 files,
        // 76 of them opened for their AssetBundle object alone, and 98,851 records of one file for 4 objects)
        long[] ids;
        int[] offs;
        ushort[] lens;
        Dictionary<int, int> bigLens;  // lengths of 65,535 bytes or more
        byte[] kinds8;                 // each record's (class, type) pair: kindClass, kindType (kinds8 with 256 kinds or fewer)
        ushort[] kinds16;
        int[] kindClass, kindType;
        Dictionary<int, (long at, int len)> holes;   // the records with a hole
        int count;
        int[] byId;                    // record numbers in PathId order, when the records are not
        internal string[] strings;     // the file's string table
        internal byte[] data;          // the whole file's bytes (small files), or null: objects read from SourcePath
        ChobObject[] made;             // by record, made when first looked up (a slot each once over an eighth are made)
        Dictionary<int, ChobObject> madeFew;   // until then by record in a map
        int madeCount;

        /// <summary>The number of objects in the file.</summary>
        public int Count => count;
        /// <summary>The objects made so far (looked up or enumerated).</summary>
        internal IEnumerable<ChobObject> Made
        {
            get
            {
                if (made != null) { foreach (var o in made) if (o != null) yield return o; }
                else if (madeFew != null) foreach (var o in madeFew.Values) yield return o;
            }
        }
        internal int MadeCount => madeCount;

        // Large files read from the drive keep their index there (U360_LAZY_INDEX_RECORDS, default 2,048 records; 0: in
        // memory as before): every 256th record's PathId stays (Find's first step), a record's fields are read through the
        // blocks when asked (the last one decoded kept). Round 7: the 174 open files' index arrays were ~9 MB of the
        // heap at Game Biome Intro, one file's 98,851 records indexed for 4 objects.
        public static readonly int LazyIndexRecords =
            int.TryParse(Environment.GetEnvironmentVariable("U360_LAZY_INDEX_RECORDS"), out var lir) ? lir : 2048;
        const int FenceShift = 8;
        long lazyAt = -1;               // the CHIX records' offset in the file, when the index stays on the drive
        long[] fence;                   // record (k << FenceShift)'s PathId
        Dictionary<ulong, ushort> kindOf;   // (class, type) -> kind, to decode a record read from the drive
        int lastRec = -1, lastKind, lastOff, lastLen;
        long lastId;
        /// <summary>Index records read from the drive (lazy files), and the index pages read for them.</summary>
        public static long LazyRecordReads, IndexPageReads;

        // The index pages (four fences' 1,024 records, 32 KB) read straight from the file, kept in their own LRU
        // (U360_INDEX_PAGES_KB, 2 MB; half when memory is low). Run 12 (build 45): a lookup's eight 32-byte reads went
        // through the object blocks, and with those cut for low memory the pools' first fill after GenerateRoom read
        // 1.3 GB in two minutes, one frame. hn69's 8 KB pages, a quarter of 1 MB when low: 96,772 page reads by Game
        // Biome Intro (lookups hop between neighbouring fences).
        const int PageShift = FenceShift + 2, PageBytes = 32 << PageShift;
        static readonly int indexPagesBudget =
            (int.TryParse(Environment.GetEnvironmentVariable("U360_INDEX_PAGES_KB"), out var ipk) && ipk > 0 ? ipk : 2048) / (PageBytes >> 10);
        static readonly Dictionary<(ChobFile, int), LinkedListNode<IndexPage>> indexPages = new Dictionary<(ChobFile, int), LinkedListNode<IndexPage>>();
        static readonly LinkedList<IndexPage> indexLru = new LinkedList<IndexPage>();
        sealed class IndexPage { public ChobFile File; public int Page; public readonly byte[] Data = new byte[PageBytes]; }
        /// <summary>
        /// While a build runs (ChobObject.BatchBegin) the index pages may grow to U360_BATCH_INDEX_KB (8 MB): hn74's room
        /// builds looked up 5.3 million records, 47,919 page reads of 32 KB (1.5 GB) through the 1 MB kept when memory is
        /// low. Trimmed back as the build ends.
        /// </summary>
        internal static bool IndexPagesWide;
        static readonly int BatchIndexPages =
            (int.TryParse(Environment.GetEnvironmentVariable("U360_BATCH_INDEX_KB"), out var bik) && bik > 0 ? bik : 8192) / (PageBytes >> 10);

        internal static void TrimIndexPages()
        {
            int budget = LowMemory ? Math.Max(4, indexPagesBudget / 2) : RoomyCaches ? Math.Max(indexPagesBudget, BatchIndexPages) : indexPagesBudget;
            while (indexLru.Count > budget && indexLru.Last != null)
            {
                var old = indexLru.Last;
                indexLru.RemoveLast();
                indexPages.Remove((old.Value.File, old.Value.Page));
                if (old.Value.File.pageNo == old.Value.Page) { old.Value.File.pageNo = -1; old.Value.File.pageData = null; }
            }
        }
        byte[] pageData;
        int pageNo = -1;

        byte[] PageOf(int i, out int at)
        {
            int page = i >> PageShift;
            at = (i & ((1 << PageShift) - 1)) * 32;
            if (page == pageNo && pageData != null) return pageData;
            if (indexPages.TryGetValue((this, page), out var node))
            {
                if (node != indexLru.First) { indexLru.Remove(node); indexLru.AddFirst(node); }
            }
            else
            {
                int budget = IndexPagesWide ? Math.Max(indexPagesBudget, BatchIndexPages) : LowMemory ? Math.Max(4, indexPagesBudget / 2)
                    : RoomyCaches ? Math.Max(indexPagesBudget, BatchIndexPages) : indexPagesBudget;
                while (indexLru.Count >= budget && indexLru.Last != null)
                {
                    var old = indexLru.Last;
                    indexLru.RemoveLast();
                    indexPages.Remove((old.Value.File, old.Value.Page));
                    if (old.Value.File.pageNo == old.Value.Page) { old.Value.File.pageNo = -1; old.Value.File.pageData = null; }
                    node = old;   // its array is used again
                }
                node ??= new LinkedListNode<IndexPage>(new IndexPage());
                node.Value.File = this; node.Value.Page = page;
                int first = page << PageShift, n = Math.Min(1 << PageShift, count - first);
                if (hot == this) Buffer.BlockCopy(hotBytes, (int)(lazyAt + (long)first * 32), node.Value.Data, 0, n * 32);
                else
                {
                    var fs = Stream();
                    fs.Seek(lazyAt + (long)first * 32, SeekOrigin.Begin);
                    ReadFully(fs, node.Value.Data, 0, n * 32);
                }
                IndexPageReads++;
                indexLru.AddFirst(node);
                indexPages[(this, page)] = node;
            }
            pageNo = page;
            pageData = node.Value.Data;
            return pageData;
        }

        void Rec(int i)
        {
            if (i == lastRec) return;
            var recBuf = PageOf(i, out int a);
            LazyRecordReads++;
            lastId = (long)(U32At(recBuf, a) | (ulong)U32At(recBuf, a + 4) << 32);
            ulong key = U32At(recBuf, a + 8) | (ulong)U32At(recBuf, a + 12) << 32;
            lastKind = kindOf[key];
            lastOff = (int)U32At(recBuf, a + 16);
            lastLen = (int)U32At(recBuf, a + 20);
            lastRec = i;
        }

        long IdAt(int i) { if (ids != null) return ids[i]; Rec(i); return lastId; }
        internal long IdOf(int i) => IdAt(i);
        int KindAt(int i) { if (kinds8 != null) return kinds8[i]; if (kinds16 != null) return kinds16[i]; Rec(i); return lastKind; }
        internal int ClassOf(int i) => kindClass[KindAt(i)];
        internal string TypeOf(int i) => strings[kindType[KindAt(i)]];
        internal int OffsetOf(int i) { if (offs != null) return offs[i]; Rec(i); return lastOff; }
        internal int LengthOf(int i)
        {
            if (lens == null) { Rec(i); return lastLen; }
            int n = lens[i];
            return n != ushort.MaxValue ? n : bigLens[i];
        }
        internal long HoleOf(int i, out int len)
        {
            if (holes != null && holes.TryGetValue(i, out var h)) { len = h.len; return h.at; }
            len = 0;
            return 0;
        }

        int Find(long id)
        {
            int lo = 0, hi = count - 1;
            if (fence != null)
            {
                // the last fence at or below id, then its 256 records
                int flo = 0, fhi = fence.Length - 1, at = -1;
                while (flo <= fhi)
                {
                    int mid = (int)((uint)(flo + fhi) >> 1);
                    if (fence[mid] <= id) { at = mid; flo = mid + 1; } else fhi = mid - 1;
                }
                if (at < 0) return -1;
                lo = at << FenceShift;
                hi = Math.Min(count - 1, lo + (1 << FenceShift) - 1);
            }
            while (lo <= hi)
            {
                int mid = (int)((uint)(lo + hi) >> 1), r = byId == null ? mid : byId[mid];
                long v = IdAt(r);
                if (v == id) return r;
                if (v < id) lo = mid + 1; else hi = mid - 1;
            }
            return -1;
        }

        ChobObject At(int i)
        {
            if (made != null) return made[i] ?? Make(i);
            return madeFew != null && madeFew.TryGetValue(i, out var o) ? o : Make(i);
        }

        ChobObject Make(int i)
        {
            var o = new ChobObject { File = this, Rec = i };
            if (made == null && (madeCount + 1) * 8 > count)
            {
                made = new ChobObject[count];
                if (madeFew != null) { foreach (var kv in madeFew) made[kv.Key] = kv.Value; madeFew = null; }
            }
            if (made != null) made[i] = o;
            else (madeFew ??= new Dictionary<int, ChobObject>())[i] = o;
            madeCount++;
            return o;
        }

        /// <summary>The object with this PathId, or null.</summary>
        public ChobObject Get(long pathId) => TryGet(pathId, out var o) ? o : null;

        public bool TryGet(long pathId, out ChobObject o)
        {
            int i = Find(pathId);
            if (i < 0) { o = null; return false; }
            o = At(i);
            return true;
        }

        /// <summary>Every object in file order (each one made: for small files).</summary>
        public IEnumerable<ChobObject> All()
        {
            for (int i = 0; i < count; i++) yield return At(i);
        }

        /// <summary>The objects of one type in file order; only those are made.</summary>
        public IEnumerable<ChobObject> OfType(string type)
        {
            var match = new bool[kindType.Length];
            bool any = false;
            for (int k = 0; k < match.Length; k++) any |= match[k] = strings[kindType[k]] == type;
            if (!any) yield break;
            for (int i = 0; i < count; i++)
                if (match[KindAt(i)]) yield return At(i);
        }

        /// <summary>Every object's PathId in file order (none made).</summary>
        public IEnumerable<long> PathIds()
        {
            for (int i = 0; i < count; i++) yield return IdAt(i);
        }

        /// <summary>Takes the index records (n of them from at) and orders lookups by PathId.</summary>
        void SetIndex(byte[] records, int at, int n, string[] table, byte[] whole, long recordsAt = -1)
        {
            count = n; strings = table; data = whole;
            bigLens = null; kinds8 = null; kinds16 = null;
            ids = new long[n];
            offs = new int[n];
            lens = new ushort[n];
            var kinds = new ushort[n];
            var kindOf = new Dictionary<ulong, ushort>();
            var kc = new List<int>();
            var kt = new List<int>();
            for (int i = 0; i < n; i++)
            {
                int p = at + i * 32;
                ids[i] = (long)(U32At(records, p) | (ulong)U32At(records, p + 4) << 32);
                uint cls = U32At(records, p + 8), type = U32At(records, p + 12);
                ulong key = cls | (ulong)type << 32;
                if (!kindOf.TryGetValue(key, out ushort k))
                {
                    if (kc.Count > ushort.MaxValue) throw new InvalidDataException(Name + ": over 65,536 kinds of object");
                    k = (ushort)kc.Count;
                    kindOf[key] = k;
                    kc.Add((int)cls);
                    kt.Add((int)type);
                }
                kinds[i] = k;
                offs[i] = (int)U32At(records, p + 16);
                uint len = U32At(records, p + 20);
                if (len < ushort.MaxValue) lens[i] = (ushort)len;
                else { lens[i] = ushort.MaxValue; (bigLens ??= new Dictionary<int, int>())[i] = (int)len; }
                uint holeLen = whole == null ? U32At(records, p + 28) : 0;   // (a file held whole is read whole)
                if (holeLen > 0) (holes ??= new Dictionary<int, (long, int)>())[i] = (U32At(records, p + 24), (int)holeLen);
            }
            kindClass = kc.ToArray();
            kindType = kt.ToArray();
            if (kc.Count <= 256)
            {
                kinds8 = new byte[n];
                for (int i = 0; i < n; i++) kinds8[i] = (byte)kinds[i];
            }
            else kinds16 = kinds;
            bool sorted = true;
            for (int i = 1; i < n && sorted; i++) sorted = IdAt(i - 1) < IdAt(i);
            if (sorted && recordsAt >= 0 && whole == null && LazyIndexRecords > 0 && n >= LazyIndexRecords)
            {
                fence = new long[(n + (1 << FenceShift) - 1) >> FenceShift];
                for (int k = 0; k < fence.Length; k++) fence[k] = ids[k << FenceShift];
                this.kindOf = kindOf;
                lazyAt = recordsAt;
                ids = null; offs = null; lens = null; bigLens = null; kinds8 = null; kinds16 = null;
                LazyFiles++; LazyRecords += n;
                return;
            }
            if (sorted) return;
            var keys = new long[n];
            byId = new int[n];
            for (int i = 0; i < n; i++) { keys[i] = IdAt(i); byId[i] = i; }
            Array.Sort(keys, byId);
        }

        /// <summary>Files whose index stays on the drive, and their records.</summary>
        public static int LazyFiles; public static long LazyRecords;

        /// <summary>A hole SkipValue found (Load's index of a file without CHIX records).</summary>
        internal sealed class HoleNote { public long HoleAt; public int HoleLen; }

        static void Put32(byte[] b, int p, uint v) { b[p] = (byte)v; b[p + 1] = (byte)(v >> 8); b[p + 2] = (byte)(v >> 16); b[p + 3] = (byte)(v >> 24); }

        static void PutRecord(byte[] b, int p, long pathId, uint classId, uint type, int offset, int length, long holeAt, int holeLen)
        {
            Put32(b, p, (uint)pathId); Put32(b, p + 4, (uint)((ulong)pathId >> 32));
            Put32(b, p + 8, classId); Put32(b, p + 12, type);
            Put32(b, p + 16, (uint)offset); Put32(b, p + 20, (uint)length);
            Put32(b, p + 24, (uint)holeAt); Put32(b, p + 28, (uint)holeLen);
        }
        /// <summary>The key lists of the maps parsed from this file, by the hash of their key indices (ChobMap's shared keys).</summary>
        internal readonly Dictionary<ulong, (uint[] idx, string[] keys)> Shapes = new Dictionary<ulong, (uint[], string[])>();

        public static long LoadedBytes; public static int LoadedFiles;
        /// <summary>Objects read from the drive one at a time, and their bytes.</summary>
        public static long ObjectBytes; public static int ObjectReads;
        /// <summary>Files above this many bytes are read per object rather than kept in memory (U360_WHOLE_FILE_KB).</summary>
        public static int DiskThreshold = int.TryParse(Environment.GetEnvironmentVariable("U360_WHOLE_FILE_KB"), out var wf) ? wf << 10 : 2 << 20;
        /// <summary>When set, files that take over 100 ms to read and index are reported (the console host sets it).</summary>
        public static Action<string> Trace;

        // Large files' objects are read through 32 KB blocks, the least
        // recently used let go over BlockBudget, and a few of the files kept
        // open: a scene load parses thousands of their objects in no useful
        // order, each an open and a read of the drive before (6,000 for the
        // world map, half its 14 s load on the console). The bot's run reads
        // 15,872 objects: ~2,000 block reads with 8 MB of blocks; reading the
        // files whole instead needs ~18 MB at once and re-reads them.
        public const int BlockBytes = 32 << 10;
        /// <summary>Bytes of blocks kept (the console host sets a smaller budget).</summary>
        public static long BlockBudget = long.TryParse(Environment.GetEnvironmentVariable("U360_BLOCK_BUDGET_MB"), out var bb) ? bb << 20 : 16L << 20;
        public static int BlockReads;
        // U360_TRACE_THRASH=n: the managed stack when one file misses the blocks n times in a frame (once per file).
        static readonly int TraceThrash = int.TryParse(Environment.GetEnvironmentVariable("U360_TRACE_THRASH"), out var tt) ? tt : 0;
        static int thrashFrame = -1;
        static readonly Dictionary<ChobFile, int> thrashMisses = new Dictionary<ChobFile, int>();
        static readonly HashSet<string> thrashTraced = new HashSet<string>();
        internal static readonly bool TraceReads = Environment.GetEnvironmentVariable("U360_TRACE_READS") == "1";

        sealed class Block { public ChobFile File; public int Index, Count; public byte[] Data; }
        static readonly Dictionary<(ChobFile, int), LinkedListNode<Block>> blocks = new Dictionary<(ChobFile, int), LinkedListNode<Block>>();
        static readonly LinkedList<Block> lru = new LinkedList<Block>();   // most recently used first
        static readonly List<ChobFile> open = new List<ChobFile>();        // most recently used first
        System.IO.Stream stream;   // the file, or its slice of a pack (PackFiles)
        long length;

        System.IO.Stream Stream()
        {
            if (stream != null)
            {
                if (open[0] != this) { open.Remove(this); open.Insert(0, this); }
                return stream;
            }
            Adopt(PackFiles.Open(SourcePath));
            return stream;
        }

        /// <summary>
        /// Files kept open at once (the most recently read). Each open of a file on the console's USB drive takes
        /// ~110 ms: with four kept, the boot and the room's load opened the converted files 30 times.
        /// </summary>
        const int MaxOpen = 12;

        void Adopt(System.IO.Stream s)
        {
            stream = s;
            length = s.Length;
            open.Insert(0, this);
            if (open.Count > MaxOpen)
            {
                var f = open[MaxOpen];
                open.RemoveAt(MaxOpen);
                f.stream.Dispose();
                f.stream = null;
            }
        }

        // AssetUnload's pass: the open streams set aside by file while the files are held weakly (a stream doesn't
        // hold its file), and given back to the files that stayed.
        static readonly Dictionary<string, System.IO.Stream> parked = new Dictionary<string, System.IO.Stream>();

        /// <summary>After AssetUnload's collection: the streams of the files still loaded go back to them, the rest close.</summary>
        internal static void Reattach(IEnumerable<ChobFile> live)
        {
            foreach (var f in live)
                if (f != null && f.SourcePath != null && f.stream == null && open.Count < MaxOpen && parked.Remove(f.SourcePath, out var st))
                {
                    f.stream = st;
                    f.length = st.Length;
                    open.Add(f);
                }
            foreach (var st in parked.Values) st.Dispose();
            parked.Clear();
        }

        // A file read at random through the blocks is read whole once its block reads come to half its size, while the
        // host has room (FreeMemoryMB): the forty-second run's Splash read the title's UI bundle (14.7 MB, 19,000
        // objects, a prefab's in no useful order) as 5,640 blocks for 5 MB of its objects, 176 MB from the USB drive and
        // ~29 s of a 54 s frame; whole, it is one ~15 MB read in 256 KB pieces (~1 s). One file at a time, let go
        // HotFrames frames after its last read, when free memory falls under HotRoomMB / 2, and at AssetUnload's pass.
        // HotMinBlocks: small files' few blocks aren't thrashing, and a file read in the last HotKeepFrames frames keeps
        // its place: with neither, host_native's New Game read files whole 148 times, the UI bundle 7 of them, the
        // small files and five 5-17 MB bundles taking the place from each other.
        /// <summary>The host's free memory in MB (the console host sets it; null: no file is read whole).</summary>
        public static Func<int> FreeMemoryMB;

        /// <summary>
        /// Free memory under LowFreeMB (FreeMemoryMB, asked once a frame and every 512th time between): the parsed-tree
        /// cache keeps a quarter of ChobObject.TreeBudget and the block cache half of BlockBudget, until it is
        /// LowFreeMB + 16 again. Run 10 (build 42) ran out of memory activating the first gameplay scene with 8 MB free,
        /// the console's caches at their full 24 MB of trees and 8 MB of blocks.
        /// </summary>
        public static int LowFreeMB = 48;
        static int lowFrame = -1, lowAsks;
        static bool lowNow;
        static int freeSeen;
        /// <summary>The block cache's size (MB) while RoomyFreeMB or more is free (U360_ROOMY_CACHE_MB; 0: BlockBudget always).</summary>
        static readonly int RoomyCacheMB = int.TryParse(Environment.GetEnvironmentVariable("U360_ROOMY_CACHE_MB"), out var rc) ? rc : 24;
        const int RoomyFreeMB = 100;
        /// <summary>Asked after LowMemory, which looks at the free memory.</summary>
        static bool RoomyCaches => FreeMemoryMB != null && freeSeen >= RoomyFreeMB;

        /// <summary>
        /// The console has U360_AMPLE_MB (72; 0: never) free: a load's own full collections wait. The seven of Game Biome
        /// Intro's build and activation stopped it 1.6 s each and let go 2 to 8 of 118-148 MB (run 17); what a load drops
        /// is mostly young, and the collector takes that itself. Below it they come as before, and the pass after the
        /// activation always does.
        /// </summary>
        static readonly int AmpleMB = int.TryParse(Environment.GetEnvironmentVariable("U360_AMPLE_MB"), out var am) ? am : 72;
        public static bool Ample => AmpleMB > 0 && FreeMemoryMB != null && FreeMemoryMB() >= AmpleMB;
        public static int LowMemoryTimes;
        public static bool LowMemory
        {
            get
            {
                if (FreeMemoryMB == null) return false;
                if (lowFrame != Clock.FrameCount || ++lowAsks >= 512)
                {
                    lowFrame = Clock.FrameCount; lowAsks = 0;
                    int free = FreeMemoryMB();
                    freeSeen = free;
                    bool low = lowNow ? free < LowFreeMB + 16 : free < LowFreeMB;
                    if (low != lowNow)
                    {
                        lowNow = low;
                        if (low) LowMemoryTimes++;
                        Trace?.Invoke($"chob: {free} MB free at frame {Clock.FrameCount}: the tree and block caches {(low ? "cut to a quarter and a half" : "back to their budgets")}");
                    }
                }
                return lowNow;
            }
        }
        /// <summary>The largest file read whole (MB), and the free memory it must leave (MB).</summary>
        /// (U360_HOT_ROOM_MB: the room. On the console free memory is what the textures leave above their 24 MB floor,
        /// rarely 64 MB once a scene's textures are in; a file held whole there takes textures not drawn lately, which
        /// the renderer lets go when the player's memory grows.)
        public static int HotMaxMB = 24,
            HotRoomMB = int.TryParse(Environment.GetEnvironmentVariable("U360_HOT_ROOM_MB"), out var hr) && hr > 0 ? hr : 64;
        const int HotFrames = 120, HotKeepFrames = 30, HotMinBlocks = 64;
        static ChobFile hot;
        static byte[] hotBytes;
        static int hotFrame;
        /// <summary>Files read whole so far, and their bytes.</summary>
        public static int HotReads; public static long HotBytes;
        int blockMisses;
        static int missFrame, frameMisses; static ChobFile missFile;

        void TryHold()
        {
            blockMisses = 0;   // asked again after as many misses more
            if (hot != null && Clock.FrameCount - hotFrame < HotKeepFrames) return;
            int free = FreeMemoryMB();
            if (free < (int)(length >> 20) + HotRoomMB) return;
            byte[] b;
            try { b = new byte[length]; }
            catch (OutOfMemoryException) { return; }
            var fs = Stream();
            fs.Seek(0, SeekOrigin.Begin);
            for (int at = 0; at < b.Length;)
            {
                int n = Math.Min(256 << 10, b.Length - at);   // pieces: one long read holds the drive from the audio's refills
                ReadFully(fs, b, at, n);
                at += n;
            }
            DropHot();
            hot = this;
            hotBytes = b;
            hotFrame = Clock.FrameCount;
            HotReads++;
            HotBytes += b.Length;
            Trace?.Invoke($"CHOB {Name}: read whole ({b.Length >> 10} KB; {free} MB free)");
        }

        static void DropHot() { hot = null; hotBytes = null; }

        /// <summary>Each frame (PlayerLoop): the file read whole is let go once unread a while, or when memory runs low.</summary>
        public static void Tick()
        {
            if (hot != null && (Clock.FrameCount - hotFrame > HotFrames || FreeMemoryMB == null || FreeMemoryMB() < HotRoomMB / 2)) DropHot();
        }

        internal bool IsHot => hot == this;

        /// <summary>count bytes of the file from off into dst, straight from the drive (ChobObject.Prefetch's runs).</summary>
        internal void ReadRaw(long off, byte[] dst, int at, int count)
        {
            var fs = Stream();
            fs.Seek(off, SeekOrigin.Begin);
            ReadFully(fs, dst, at, count);
        }

        /// <summary>count bytes of the file from off into dst at at (through the blocks; long runs straight).</summary>
        internal void ReadAt(long off, byte[] dst, int at, int count)
        {
            if (count <= 0) return;
            if (hot == this)
            {
                Buffer.BlockCopy(hotBytes, (int)off, dst, at, count);
                hotFrame = Clock.FrameCount;
                return;
            }
            if (count > 4 * BlockBytes || BlockBudget < BlockBytes)
            {
                var fs = Stream();
                fs.Seek(off, SeekOrigin.Begin);
                ReadFully(fs, dst, at, count);
                return;
            }
            // (in play only when this frame alone asks for half of it: the first attack of run 19 waited ~150 ms for 2.9 MB,
            // for five particle systems of it)
            if (FreeMemoryMB != null && blockMisses >= HotMinBlocks && (SceneLoader.Loading || (missFile == this && missFrame == Clock.FrameCount && (long)frameMisses * BlockBytes * 2 >= length)) && (long)blockMisses * BlockBytes * 2 >= length && length <= (long)HotMaxMB << 20)
            {
                TryHold();
                if (hot == this)
                {
                    Buffer.BlockCopy(hotBytes, (int)off, dst, at, count);
                    return;
                }
            }
            while (count > 0)
            {
                var b = BlockAt((int)(off / BlockBytes));
                int within = (int)(off % BlockBytes), n = Math.Min(count, b.Count - within);
                if (n <= 0) throw new EndOfStreamException("short CHOB read");
                Buffer.BlockCopy(b.Data, within, dst, at, n);
                off += n; at += n; count -= n;
            }
        }

        /// <summary>AssetUnload's pass: the read blocks and open streams go (they would keep every file they came from).</summary>
        internal static void DropBlocks()
        {
            DropHot();
            foreach (var pg in indexLru) { pg.File.pageNo = -1; pg.File.pageData = null; }
            indexLru.Clear();
            indexPages.Clear();
            blocks.Clear();
            lru.Clear();
            foreach (var f in open)
            {
                if (f.stream == null) continue;
                if (f.SourcePath != null && !parked.ContainsKey(f.SourcePath)) parked[f.SourcePath] = f.stream;
                else f.stream.Dispose();
                f.stream = null;
            }
            open.Clear();
        }

        Block BlockAt(int index)
        {
            if (blocks.TryGetValue((this, index), out var node))
            {
                if (node != lru.First) { lru.Remove(node); lru.AddFirst(node); }
                return node.Value;
            }
            // low on memory: half the blocks; plenty free (loads before Game Biome Intro): RoomyCacheMB. A request costs
            // the console ~6 ms, and 3,450 of the ~6,500 to Game Biome Intro were these blocks read again (run 15).
            long budget = LowMemory ? BlockBudget / 2 : RoomyCaches ? Math.Max(BlockBudget, (long)RoomyCacheMB << 20) : BlockBudget;
            while ((long)lru.Count * BlockBytes > budget && lru.Count > 1)
            {
                var d = lru.Last;   // over a budget that shrank: the arrays let go
                lru.RemoveLast();
                blocks.Remove((d.Value.File, d.Value.Index));
            }
            if ((long)(lru.Count + 1) * BlockBytes > budget && lru.Last != null)
            {
                node = lru.Last;   // its array is used again
                lru.RemoveLast();
                blocks.Remove((node.Value.File, node.Value.Index));
            }
            else node = new LinkedListNode<Block>(new Block { Data = new byte[BlockBytes] });
            var b = node.Value;
            b.File = this; b.Index = index;
            var fs = Stream();
            long pos = (long)index * BlockBytes;
            fs.Seek(pos, SeekOrigin.Begin);
            int want = (int)Math.Min(BlockBytes, length - pos), got = 0, r;
            while (got < want && (r = fs.Read(b.Data, got, want - got)) > 0) got += r;
            b.Count = got;
            BlockReads++;
            blockMisses++;
            if (missFile != this || missFrame != Clock.FrameCount) { missFile = this; missFrame = Clock.FrameCount; frameMisses = 0; }
            frameMisses++;
            if (TraceThrash > 0)
            {
                if (thrashFrame != Clock.FrameCount) { thrashFrame = Clock.FrameCount; thrashMisses.Clear(); }
                thrashMisses.TryGetValue(this, out int tm);
                thrashMisses[this] = ++tm;
                if (tm == TraceThrash && thrashTraced.Add(Name ?? "?"))
                    Console.WriteLine($"THRASH {Name} frame {Clock.FrameCount}: {tm} block misses this frame ({length >> 10} KB file); stack:\n{Environment.StackTrace}");
            }
            lru.AddFirst(node);
            blocks[(this, index)] = node;
            return b;
        }

        internal static void ReadFully(Stream fs, byte[] buf, int at, int count)
        {
            int got = 0, n;
            while (got < count && (n = fs.Read(buf, at + got, count - got)) > 0) got += n;
            if (got != count) throw new EndOfStreamException("short CHOB read");
        }

        /// <summary>
        /// Indexes a converted file. Small files are read whole; large ones
        /// (scenes' shared assets, font and atlas bundles) are indexed from the
        /// drive, seeking over byte blobs (a font bundle's megabytes of font
        /// data), and their objects read when first parsed.
        /// </summary>
        public static ChobFile Load(string path, string name)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), t1;
            var f = new ChobFile { Name = name, SourcePath = path };
            string[] strings;
            uint n;
            long size, read;
            byte[] data = null;
            int start;
            using (var sc = new Scan(path))
            {
                size = sc.Length;
                if (sc.U32() != 0x424F4843) throw new InvalidDataException(path + ": not a CHOB file");
                if (sc.U32() != 1) throw new InvalidDataException(path + ": unsupported CHOB version");
                strings = new string[sc.U32()];
                for (int i = 0; i < strings.Length; i++) strings[i] = sc.Str();
                f.Externals = new string[sc.U32()];
                for (int i = 0; i < f.Externals.Length; i++) f.Externals[i] = strings[sc.U32()];
                n = sc.U32();
                start = (int)sc.Pos;
                if (size <= DiskThreshold)
                {
                    data = sc.ReadAll();
                    t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                else if (sc.Index(n, out long recordsAt) is byte[] index)
                {
                    t1 = t0;
                    f.SetIndex(index, 0, (int)n, strings, null, recordsAt);
                    f.Adopt(sc.Take());   // its objects are read from this file: the open stays (an open is ~110 ms on the console)
                }
                else
                {
                    t1 = t0;
                    var records = new byte[n * 32];
                    var probe = new HoleNote();   // SkipValue notes a font's hole in it
                    for (int i = 0; i < n; i++)
                    {
                        long id = sc.I64();
                        uint cls = sc.U32(), type = sc.U32();
                        int at = (int)sc.Pos;
                        probe.HoleAt = 0; probe.HoleLen = 0;
                        sc.SkipValue(strings, probe, false);
                        PutRecord(records, i * 32, id, cls, type, at, (int)(sc.Pos - at), probe.HoleAt, probe.HoleLen);
                    }
                    f.SetIndex(records, 0, (int)n, strings, null);
                }
                read = sc.BytesRead;
            }
            LoadedBytes += read; LoadedFiles++;
            if (data != null && Trailer(data, data.Length - 16, data.Length, n, out long indexAt))
                f.SetIndex(data, (int)indexAt, (int)n, strings, data);
            else if (data != null)
            {
                var records = new byte[n * 32];
                var r = new Reader(data, start, strings);
                for (int i = 0; i < n; i++)
                {
                    long id = r.I64();
                    uint cls = (uint)r.I32(), type = r.U32();
                    int at = r.Pos;
                    r.Skip();
                    PutRecord(records, i * 32, id, cls, type, at, r.Pos - at, 0, 0);
                }
                f.SetIndex(records, 0, (int)n, strings, data);
            }
            if (Trace != null)
            {
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp(), hz = System.Diagnostics.Stopwatch.Frequency;
                if ((t2 - t0) * 10 > hz)
                    Trace($"CHOB {name}: {size >> 10} KB, {n} objects, {read >> 10} KB read; read {(t1 - t0) * 1000 / hz} ms, indexed {(t2 - t1) * 1000 / hz} ms");
            }
            return f;
        }

        internal static uint U32At(byte[] b, int p) => (uint)(b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24);

        /// <summary>
        /// The converter's object index ('CHIX' at the end: tools/convert_objects.py): true and its
        /// offset when the trailer at t[at..at+16) belongs to a file of length bytes with n objects.
        /// </summary>
        static bool Trailer(byte[] t, int at, long length, uint n, out long indexAt)
        {
            indexAt = 0;
            if (at < 0 || length < 16) return false;
            uint off = U32At(t, at), count = U32At(t, at + 4);
            if (U32At(t, at + 8) != 0x58494843u || U32At(t, at + 12) != 1 || count != n || off + (long)count * 32 > length - 16) return false;
            indexAt = off;
            return true;
        }

        /// <summary>A converted file read through a 64 KB buffer, seeking over what is skipped.</summary>
        sealed class Scan : IDisposable
        {
            readonly System.IO.Stream fs;
            bool taken;
            /// <summary>The open file, kept by the caller (Dispose leaves it open).</summary>
            public System.IO.Stream Take() { taken = true; return fs; }
            readonly byte[] b = new byte[64 * 1024];
            int n, i;
            long at;   // file offset of b[0]
            public long BytesRead;
            public Scan(string path) { fs = PackFiles.Open(path); Length = fs.Length; }
            public readonly long Length;
            public long Pos => at + i;
            void Fill()
            {
                at += n; i = 0;
                n = fs.Read(b, 0, b.Length);
                if (n <= 0) throw new EndOfStreamException("short CHOB file");
                BytesRead += n;
            }
            public byte Byte() { if (i >= n) Fill(); return b[i++]; }
            public uint U32()
            {
                if (n - i >= 4) { uint v = (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24); i += 4; return v; }
                uint x = Byte(); x |= (uint)Byte() << 8; x |= (uint)Byte() << 16; x |= (uint)Byte() << 24;
                return x;
            }
            public long I64() { ulong lo = U32(), hi = U32(); return (long)(lo | (hi << 32)); }
            public void Skip(long k)
            {
                if (k <= n - i) { i += (int)k; return; }
                long to = Pos + k;
                fs.Seek(to, SeekOrigin.Begin);
                at = to; n = 0; i = 0;
            }
            public string Str()
            {
                int k = (int)U32();
                if (k <= n - i) { var s = Encoding.UTF8.GetString(b, i, k); i += k; return s; }
                var t = new byte[k];
                for (int j = 0; j < k; j++) t[j] = Byte();
                return Encoding.UTF8.GetString(t);
            }
            /// <summary>The whole file (what was read is kept; the rest read now).</summary>
            /// <summary>The file's object index (n entries), or null: the scan then goes on where it was.</summary>
            public byte[] Index(uint count, out long recordsAt)
            {
                recordsAt = -1;
                if (Length < 16) return null;
                var t = new byte[16];
                fs.Seek(Length - 16, SeekOrigin.Begin);
                ReadFully(fs, t, 0, 16);
                BytesRead += 16;
                byte[] idx = null;
                if (Trailer(t, 0, Length, count, out long indexAt))
                {
                    idx = new byte[count * 32];
                    recordsAt = indexAt;
                    fs.Seek(indexAt, SeekOrigin.Begin);
                    ReadFully(fs, idx, 0, idx.Length);
                    BytesRead += idx.Length;
                }
                fs.Seek(at + n, SeekOrigin.Begin);
                return idx;
            }

            public byte[] ReadAll()
            {
                var all = new byte[Length];
                long from = 0;
                if (at == 0) { Buffer.BlockCopy(b, 0, all, 0, n); from = n; }
                fs.Seek(from, SeekOrigin.Begin);
                ReadFully(fs, all, (int)from, (int)(Length - from));
                BytesRead += Length - from;
                return all;
            }
            /// <summary>Steps over one value, noting where a large m_FontData lies in o.</summary>
            /// <summary>A value kept in the file when it is 1 MB or more (a hole in the object's parse, read when used):
            /// a font's m_FontData, and a script's serialized fields (I2Languages: 12 MB, read twice into arrays of
            /// its size at the console's boot; FieldDecoder streams it from the file).</summary>
            internal static bool IsHoleKey(string key) => key == "m_FontData" || key == "_raw" || key == "m_Script";

            public void SkipValue(string[] strings, HoleNote o, bool fontKey)
            {
                byte tag = Byte();
                switch (tag)
                {
                    case 0: case 1: case 2: return;
                    case 3: while ((Byte() & 0x80) != 0) { } return;
                    case 4: Skip(4); return;
                    case 5: Skip(8); return;
                    case 6: Skip(U32()); return;
                    case 7:
                        {
                            uint k = U32();
                            if (fontKey && k >= 1 << 20 && o.HoleLen == 0) { o.HoleAt = Pos; o.HoleLen = (int)k; }
                            Skip(k);
                            return;
                        }
                    case 8: { uint k = U32(); for (uint j = 0; j < k; j++) SkipValue(strings, o, false); return; }
                    case 9: { uint k = U32(); for (uint j = 0; j < k; j++) SkipValue(strings, o, IsHoleKey(strings[U32()])); return; }
                    case 10: Skip(12); return;
                }
                throw new InvalidDataException("bad CHOB value tag " + tag + " at " + (Pos - 1));
            }
            public void Dispose() { if (!taken) fs.Dispose(); }
        }

        internal sealed class Reader
        {
            byte[] d; int p;
            public string[] Strings;
            public Reader(byte[] data) { d = data; }
            public Reader(byte[] data, int pos, string[] strings) { d = data; p = pos; Strings = strings; }
            /// <summary>Where this buffer sits in the file (byte blobs of 1 MB and more become ChobBlobs read from there).</summary>
            public string BlobPath; public long BlobBase;
            /// <summary>Where the object's font data was left out of the buffer (-1: nothing was), and where it is in the file.</summary>
            public int HoleAt = -1, HoleLen; public long HoleFile;
            long FileAt(int pos) => BlobBase + pos + (HoleAt >= 0 && pos >= HoleAt ? HoleLen : 0);
            bool lazyKey;   // the value being read is a font's m_FontData
            public int Pos => p;
            /// <summary>The file's map shapes (null: every map gets its own key list).</summary>
            public Dictionary<ulong, (uint[] idx, string[] keys)> Shapes;
            // The keys of the maps being read (a map's values may be maps): its key indices, then its key list. Shared by
            // every parse (parses don't nest; a stack all the same).
            static uint[] keyIdx = new uint[256];
            static int keyTop;

            // The parses' reader, set up again for each (a reader and its key stack per parse were 12 MB of a run's garbage).
            static Reader shared;
            bool busy;

            /// <summary>A reader of the object at pos in data, the shared one when it isn't in use (Done gives it back).</summary>
            public static Reader For(byte[] data, int pos, string[] strings, string blobPath, long blobBase, int holeAt, int holeLen, long holeFile,
                Dictionary<ulong, (uint[] idx, string[] keys)> shapes)
            {
                var r = shared != null && !shared.busy ? shared : new Reader(data, pos, strings);
                if (shared == null) shared = r;
                if (r == shared) keyTop = 0;   // a parse that threw left its keys behind
                r.d = data; r.p = pos; r.Strings = strings; r.BlobPath = blobPath; r.BlobBase = blobBase;
                r.HoleAt = holeAt; r.HoleLen = holeLen; r.HoleFile = holeFile; r.Shapes = shapes; r.lazyKey = false;
                r.busy = true;
                return r;
            }

            /// <summary>The parse is over: the reader lets go of its buffer and can be used again.</summary>
            public void Done() { busy = false; d = null; Shapes = null; Strings = null; }

            static readonly object False = false, True = true;

            /// <summary>The key list of the map whose key indices are keyIdx[at, at + n): shared with the file's earlier maps of that shape.</summary>
            string[] ShapeOf(int at, int n, ulong h)
            {
                if (n == 0) return ChobMap.NoKeys;
                if (Shapes != null && Shapes.TryGetValue(h, out var sh) && sh.idx.Length == n)
                {
                    int i = 0;
                    while (i < n && sh.idx[i] == keyIdx[at + i]) i++;
                    if (i == n) return sh.keys;
                }
                var keys = new string[n];
                var idx = new uint[n];
                // interned: the code's literal keys find them by reference
                for (int i = 0; i < n; i++) { idx[i] = keyIdx[at + i]; keys[i] = string.Intern(Strings[idx[i]]); }
                if (Shapes != null && !Shapes.ContainsKey(h)) Shapes[h] = (idx, keys);
                return keys;
            }

            /// <summary>Step over one value without building it.</summary>
            public void Skip()
            {
                byte tag = d[p++];
                switch (tag)
                {
                    case 0: case 1: case 2: return;
                    case 3: while ((d[p++] & 0x80) != 0) { } return;
                    case 4: p += 4; return;
                    case 5: p += 8; return;
                    case 6: case 7: { int n = (int)U32(); p += n; return; }
                    case 8: { int n = (int)U32(); for (int i = 0; i < n; i++) Skip(); return; }
                    case 9: { int n = (int)U32(); for (int i = 0; i < n; i++) { p += 4; Skip(); } return; }
                    case 10: p += 12; return;
                }
                throw new InvalidDataException("bad CHOB value tag " + tag + " at " + (p - 1));
            }
            public uint U32() { uint v = BitConverter.ToUInt32(d, p); p += 4; if (!BitConverter.IsLittleEndian) v = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(v); return v; }
            public int I32() => (int)U32();
            public long I64() { ulong lo = U32(), hi = U32(); return (long)(lo | (hi << 32)); }
            public string Str() { int n = (int)U32(); var s = Encoding.UTF8.GetString(d, p, n); p += n; return s; }
            // Shared boxes for the values parsed most (boxes can't change): the trees' boxed numbers were ~6 MB of the
            // 72 MB an activation's instantiations allocated on the PC (dotnet-trace's allocation ticks).
            static readonly object[] SmallLongs = MakeSmallLongs();
            static object[] MakeSmallLongs() { var a = new object[1152]; for (int i = 0; i < a.Length; i++) a[i] = (long)(i - 128); return a; }
            static readonly object FloatZero = 0f, FloatOne = 1f, FloatMinusOne = -1f, FloatHalf = 0.5f;

            /// <summary>
            /// A particle system's module nobody reads (PConfig.Read), stepped over rather than made: those the port doesn't
            /// run, and of the rest the ones that are off and no script switches on. They are 60% of a system's 19 KB, each
            /// curve and gradient a tree of its own: the first hit of a fight made 3.2 MB of them in one frame (run 19).
            /// </summary>
            bool ModuleToSkip(string key)
            {
                int n = key.Length;
                if (n < 9 || key[n - 1] != 'e' || key[n - 6] != 'M' || key[0] == 'm' || !key.EndsWith("Module", StringComparison.Ordinal)) return false;
                switch (key)
                {
                    case "CustomDataModule": case "TrailModule": case "ColorBySpeedModule": case "NoiseModule": case "SizeBySpeedModule": case "CollisionModule":
                    case "ClampVelocityModule": case "RotationBySpeedModule": case "LightsModule": case "LifetimeByEmitterSpeedModule": case "TriggerModule": case "ExternalForcesModule":
                        return true;
                    case "UVModule": case "RotationModule": case "ForceModule": case "InheritVelocityModule": case "SubModule":
                        // a map: its count, then its first key and value ("enabled", false)
                        return p + 10 <= d.Length && ChobFile.U32At(d, p + 1) > 0 && ChobFile.U32At(d, p + 5) < Strings.Length && Strings[ChobFile.U32At(d, p + 5)] == "enabled" && d[p + 9] == 1;
                }
                return false;
            }

            public object Value()
            {
                byte tag = d[p++];
                switch (tag)
                {
                    case 0: return null;
                    case 1: return False;
                    case 2: return True;
                    case 3:
                        {
                            ulong z = 0; int shift = 0; byte b;
                            do { b = d[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
                            long v = (long)(z >> 1) ^ -(long)(z & 1);
                            return v >= -128 && v < 1024 ? SmallLongs[v + 128] : v;
                        }
                    case 4:
                        {
                            int bits = I32();
                            switch (bits)
                            {
                                case 0: return FloatZero;
                                case 0x3F800000: return FloatOne;
                                case unchecked((int)0xBF800000): return FloatMinusOne;
                                case 0x3F000000: return FloatHalf;
                            }
                            return BitConverter.Int32BitsToSingle(bits);
                        }
                    case 5: { double v = BitConverter.Int64BitsToDouble(I64()); return v; }
                    case 6: return Str();
                    case 7:
                        {
                            int n = (int)U32();
                            if (p == HoleAt && n == HoleLen) return new ChobBlob { Path = BlobPath, Offset = HoleFile, Count = n, Raw = true };
                            // A font's data stays in the file until the font is drawn, a script's serialized
                            // fields of 1 MB or more until FieldDecoder streams them, and a TextAsset's bytes of
                            // 1 MB or more (Spine skeletons) until asked for (Scan.IsHoleKey); other byte values
                            // are read as bytes.
                            if (n >= 1 << 20 && BlobPath != null && lazyKey)
                            {
                                var blob = new ChobBlob { Path = BlobPath, Offset = FileAt(p), Count = n, Raw = true };
                                p += n;
                                return blob;
                            }
                            var b = new byte[n]; Buffer.BlockCopy(d, p, b, 0, n);
                            if (n >= Blobs.NoteBytes && BlobPath != null) Blobs.Note(b, BlobPath, FileAt(p));
                            p += n; return b;
                        }
                    case 8:
                        {
                            int n = (int)U32();
                            // Byte blobs the converter wrote as integer lists (a font's
                            // m_FontData, index buffers): a byte[] rather than a boxed
                            // value per byte (2 GB of boxes for the game's fonts).
                            if (n >= 1 << 20 && d[p] == 3 && BlobPath != null)
                            {
                                var blob = new ChobBlob { Path = BlobPath, Offset = FileAt(p), Count = n };
                                for (int i = 0; i < n; i++) Skip();
                                return blob;
                            }
                            if (n >= 16 && d[p] == 3)
                            {
                                int save = p;
                                var bytes = new byte[n];
                                int i = 0;
                                for (; i < n && d[p] == 3; i++)
                                {
                                    p++;
                                    ulong z = 0; int shift = 0; byte b;
                                    do { b = d[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
                                    long v = (long)(z >> 1) ^ -(long)(z & 1);
                                    if (v < 0 || v > 255) break;
                                    bytes[i] = (byte)v;
                                }
                                if (i == n) return bytes;
                                p = save;
                            }
                            // Long runs of numbers (an animation clip's curve words and samples): a float[] or a
                            // long[] rather than a box per value (parsing the player's clips at its first spawn
                            // was mostly the collections those boxes set off). Tree.List boxes them for callers
                            // that want a list.
                            if (n >= 64 && d[p] == 4)
                            {
                                int save = p;
                                var fl = new float[n];
                                int i = 0;
                                for (; i < n && d[p] == 4; i++) { p++; fl[i] = BitConverter.Int32BitsToSingle(I32()); }
                                if (i == n) return fl;
                                p = save;
                            }
                            if (n >= 64 && d[p] == 3)
                            {
                                int save = p;
                                var lg = new long[n];
                                int i = 0;
                                for (; i < n && d[p] == 3; i++)
                                {
                                    p++;
                                    ulong z = 0; int shift = 0; byte b;
                                    do { b = d[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
                                    lg[i] = (long)(z >> 1) ^ -(long)(z & 1);
                                }
                                if (i == n) return lg;
                                p = save;
                            }
                            var l = new List<object>(n);
                            for (int i = 0; i < n; i++) l.Add(Value());
                            return l;
                        }
                    case 9:
                        {
                            // A ChobMap: its values, and its keys shared with the file's maps of the same shape (a
                            // Dictionary per map was half of a scene build's allocations: buckets, entries, hashing).
                            int n = (int)U32();
                            var vals = n == 0 ? ChobMap.NoValues : new object[n];
                            if (keyTop + n > keyIdx.Length) Array.Resize(ref keyIdx, Math.Max(keyIdx.Length * 2, keyTop + n));
                            int at = keyTop;
                            keyTop += n;
                            ulong h = 14695981039346656037UL ^ (ulong)n;
                            for (int i = 0; i < n; i++)
                            {
                                uint ki = U32();
                                keyIdx[at + i] = ki;
                                h = (h ^ ki) * 1099511628211UL;
                                string key = Strings[ki];
                                if (d[p] == 9 && ModuleToSkip(key)) { Skip(); continue; }
                                lazyKey = Scan.IsHoleKey(key);
                                vals[i] = Value();
                                lazyKey = false;
                            }
                            var keys = ShapeOf(at, n, h);
                            keyTop = at;
                            return new ChobMap(keys, vals);
                        }
                    case 10: { int f = I32(); long pid = I64(); return new PPtr(f, pid); }
                }
                throw new InvalidDataException("bad CHOB value tag " + tag + " at " + (p - 1));
            }
        }
    }

    /// <summary>
    /// A parsed map (CHOB tag 9): its keys, shared by the maps of the same shape a file's parses made, and its values.
    /// Read through Tree.Get/TryGet; a key looked up twice in a map finds its last value, as the Dictionary it replaced.
    /// </summary>
    public sealed class ChobMap
    {
        public static readonly string[] NoKeys = new string[0];
        public static readonly object[] NoValues = new object[0];
        public readonly string[] Keys;
        public readonly object[] Values;
        public ChobMap(string[] keys, object[] values) { Keys = keys; Values = values; }
        public int Count => Keys.Length;

        public bool TryGetValue(string key, out object value)
        {
            var k = Keys;
            for (int i = k.Length - 1; i >= 0; i--)
                if (string.Equals(k[i], key)) { value = Values[i]; return true; }
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Reads an object's encoded value in place, nothing allocated: the values a tree (ChobFile.Reader.Value, Tree.Float
    /// and the rest) would give. For the classes a load reads by the hundred, whose trees were used once.
    /// </summary>
    internal struct ChobCursor
    {
        public readonly byte[] D;
        public int P;
        readonly string[] strings;
        public ChobCursor(byte[] d, int p, string[] s) { D = d; P = p; strings = s; }

        uint U32() { uint v = ChobFile.U32At(D, P); P += 4; return v; }
        public byte Tag => D[P];
        /// <summary>Into a map: its entries (each a Key, then a value), or 0 when the value is something else (stepped over).</summary>
        public int Map() { if (D[P] != 9) { Skip(); return 0; } P++; return (int)U32(); }
        /// <summary>Into a list: its values, or 0 when the value is something else (stepped over).</summary>
        public int List() { if (D[P] != 8) { Skip(); return 0; } P++; return (int)U32(); }
        public string Key() => strings[U32()];
        /// <summary>Into a byte value: its length, P at its first byte; or -1 (nothing read).</summary>
        public int Bytes() { if (D[P] != 7) return -1; P++; return (int)U32(); }

        long Varint()
        {
            ulong z = 0; int shift = 0; byte b;
            do { b = D[P++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
            return (long)(z >> 1) ^ -(long)(z & 1);
        }
        public long Int(long def = 0)
        {
            switch (D[P])
            {
                case 1: P++; return 0;
                case 2: P++; return 1;
                case 3: P++; return Varint();
            }
            Skip();
            return def;
        }
        public float Float(float def = 0)
        {
            switch (D[P])
            {
                case 3: P++; return Varint();
                case 4: P++; return BitConverter.Int32BitsToSingle((int)U32());
                case 5: { P++; ulong lo = U32(); return (float)BitConverter.Int64BitsToDouble((long)(lo | (ulong)U32() << 32)); }
            }
            Skip();
            return def;
        }
        /// <summary>The string, or null for another value.</summary>
        public string Str()
        {
            if (D[P] != 6) { Skip(); return null; }
            P++;
            int n = (int)U32();
            var s = Encoding.UTF8.GetString(D, P, n);
            P += n;
            return s;
        }
        public PPtr Ptr()
        {
            if (D[P] != 10) { Skip(); return default; }
            P++;
            int f = (int)U32();
            ulong lo = U32();
            return new PPtr(f, (long)(lo | (ulong)U32() << 32));
        }
        /// <summary>A map of x, y, z (width) and w (height).</summary>
        public UnityEngine.Vector4 Vec()
        {
            var v = new UnityEngine.Vector4();
            for (int n = Map(); n > 0; n--)
                switch (Key())
                {
                    case "x": v.x = Float(); break;
                    case "y": v.y = Float(); break;
                    case "z": case "width": v.z = Float(); break;
                    case "w": case "height": v.w = Float(); break;
                    default: Skip(); break;
                }
            return v;
        }

        public void Skip()
        {
            switch (D[P++])
            {
                case 0: case 1: case 2: return;
                case 3: while ((D[P++] & 0x80) != 0) { } return;
                case 4: P += 4; return;
                case 5: P += 8; return;
                case 6: case 7: { int n = (int)U32(); P += n; return; }
                case 8: { int n = (int)U32(); for (int i = 0; i < n; i++) Skip(); return; }
                case 9: { int n = (int)U32(); for (int i = 0; i < n; i++) { P += 4; Skip(); } return; }
                case 10: P += 12; return;
            }
            throw new InvalidDataException("bad CHOB value tag " + D[P - 1] + " at " + (P - 1));
        }
    }

    /// <summary>
    /// A large byte blob (a font's m_FontData) left in the converted file:
    /// Read() decodes it from disk when the bytes are needed, so the parsed
    /// tree doesn't hold megabytes nobody may use.
    /// </summary>
    public sealed class ChobBlob
    {
        public string Path;
        public long Offset;   // the first byte (Raw) or the first element's tag
        public int Count;
        public bool Raw;      // stored as bytes (tag 7), not an integer list

        public byte[] Read()
        {
            if (Raw)
            {
                var whole = new byte[Count];
                using (var fs = PackFiles.Open(Path))
                {
                    fs.Seek(Offset, SeekOrigin.Begin);
                    int got = 0, n;
                    while (got < Count && (n = fs.Read(whole, got, Count - got)) > 0) got += n;
                }
                return whole;
            }
            var raw = new byte[Math.Min((long)Count * 11, PackFiles.Length(Path) - Offset)];
            using (var fs = PackFiles.Open(Path))
            {
                fs.Seek(Offset, SeekOrigin.Begin);
                int got = 0, n;
                while (got < raw.Length && (n = fs.Read(raw, got, raw.Length - got)) > 0) got += n;
            }
            var bytes = new byte[Count];
            int p = 0;
            for (int i = 0; i < Count; i++)
            {
                p++;   // tag 3
                ulong z = 0; int shift = 0; byte b;
                do { b = raw[p++]; z |= (ulong)(b & 0x7F) << shift; shift += 7; } while ((b & 0x80) != 0);
                bytes[i] = (byte)((long)(z >> 1) ^ -(long)(z & 1));
            }
            return bytes;
        }
    }

    /// <summary>Helpers for reading value trees.</summary>
    public static class Tree
    {
        public static object Get(object t, string key) => TryGet(t, key, out var v) ? v : null;

        /// <summary>Whether map t has key (a parsed ChobMap, or a Dictionary set at run time), and its value.</summary>
        public static bool TryGet(object t, string key, out object v)
        {
            if (t is ChobMap cm) return cm.TryGetValue(key, out v);
            if (t is Dictionary<string, object> m) return m.TryGetValue(key, out v);
            v = null;
            return false;
        }
        public static long Int(object t, string key, long def = 0) => Get(t, key) is long l ? l : Get(t, key) is bool b ? (b ? 1 : 0) : def;
        public static float Float(object t, string key, float def = 0) => Get(t, key) switch { float f => f, double d => (float)d, long l => l, _ => def };
        public static bool Bool(object t, string key, bool def = false) => Get(t, key) switch { bool b => b, long l => l != 0, _ => def };
        public static string Str(object t, string key) => Get(t, key) as string ?? "";
        public static List<object> List(object t, string key) => Get(t, key) switch
        {
            List<object> l => l,
            byte[] b => b.Select(x => (object)(long)x).ToList(),   // a byte blob read back as a list
            long[] a => a.Select(x => (object)x).ToList(),         // number runs (the reader keeps them unboxed)
            float[] f => f.Select(x => (object)x).ToList(),
            _ => new List<object>(),
        };
        /// <summary>A list of numbers as floats, unboxed when the reader kept it as a run.</summary>
        public static float[] Floats(object t, string key)
        {
            switch (Get(t, key))
            {
                case float[] f: return f;
                case long[] a: { var r = new float[a.Length]; for (int i = 0; i < r.Length; i++) r[i] = a[i]; return r; }
                case byte[] b: { var r = new float[b.Length]; for (int i = 0; i < r.Length; i++) r[i] = b[i]; return r; }
                case List<object> l:
                    {
                        var r = new float[l.Count];
                        for (int i = 0; i < r.Length; i++) r[i] = l[i] switch { float x => x, double x => (float)x, long x => x, _ => 0f };
                        return r;
                    }
                default: return new float[0];
            }
        }
        /// <summary>A list of whole numbers, unboxed when the reader kept it as a run.</summary>
        public static long[] Longs(object t, string key)
        {
            switch (Get(t, key))
            {
                case long[] a: return a;
                case byte[] b: { var r = new long[b.Length]; for (int i = 0; i < r.Length; i++) r[i] = b[i]; return r; }
                case List<object> l:
                    {
                        var r = new long[l.Count];
                        for (int i = 0; i < r.Length; i++) r[i] = l[i] is long x ? x : 0;
                        return r;
                    }
                default: return new long[0];
            }
        }
        public static PPtr Ptr(object t, string key) => Get(t, key) is PPtr p ? p : default;
        public static UnityEngine.Vector3 Vec3(object t, string key)
        {
            var v = Get(t, key);
            return new UnityEngine.Vector3(Float(v, "x"), Float(v, "y"), Float(v, "z"));
        }
        public static UnityEngine.Vector2 Vec2(object t, string key)
        {
            var v = Get(t, key);
            return new UnityEngine.Vector2(Float(v, "x"), Float(v, "y"));
        }
        public static UnityEngine.Quaternion Quat(object t, string key)
        {
            var v = Get(t, key);
            return new UnityEngine.Quaternion(Float(v, "x"), Float(v, "y"), Float(v, "z"), Float(v, "w", 1));
        }
        public static UnityEngine.Color Color(object t, string key)
        {
            var v = Get(t, key);
            return new UnityEngine.Color(Float(v, "r", 1), Float(v, "g", 1), Float(v, "b", 1), Float(v, "a", 1));
        }
    }
}
