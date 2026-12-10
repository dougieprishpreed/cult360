using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Cult360.Player
{
    /// <summary>
    /// U360_HEAP_CENSUS_AT=frame (the PC player): what the managed heap holds, by the static field it is
    /// reached from first and by type. Walks the object graph from every static field of the engine's,
    /// the game's and Unity's types (reflection), each object counted once, sizes estimated from the
    /// field layout for the console's 32-bit heap (8-byte headers, 4-byte references). Objects held only
    /// by frames on the stack or by weak tables aren't reached. A diagnostic: slow and allocation-heavy.
    /// </summary>
    static class HeapCensus
    {
        sealed class RefEq : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
        }

        static readonly Dictionary<Type, FieldInfo[]> fields = new Dictionary<Type, FieldInfo[]>();
        static readonly Dictionary<Type, long> shallow = new Dictionary<Type, long>();

        static FieldInfo[] FieldsOf(Type t)
        {
            if (fields.TryGetValue(t, out var f)) return f;
            var list = new List<FieldInfo>();
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                list.AddRange(c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            f = list.ToArray();
            fields[t] = f;
            return f;
        }

        static long PrimSize(Type t)
        {
            if (!t.IsValueType) return 4;
            if (t.IsEnum) t = Enum.GetUnderlyingType(t);
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: case TypeCode.Byte: case TypeCode.SByte: return 1;
                case TypeCode.Char: case TypeCode.Int16: case TypeCode.UInt16: return 2;
                case TypeCode.Int32: case TypeCode.UInt32: case TypeCode.Single: return 4;
                case TypeCode.Int64: case TypeCode.UInt64: case TypeCode.Double: return 8;
                case TypeCode.Decimal: return 16;
            }
            if (t == typeof(IntPtr) || t == typeof(UIntPtr)) return 4;
            long s = 0;
            foreach (var f in FieldsOf(t)) s += PrimSize(f.FieldType);
            return Math.Max(1, s);
        }

        // The object's own bytes on a 32-bit heap.
        static long Size(object o)
        {
            var t = o.GetType();
            if (o is string s) return 12 + 2L * s.Length;
            if (o is Array a)
            {
                var et = t.GetElementType();
                return 12 + (long)a.Length * PrimSize(et);
            }
            if (shallow.TryGetValue(t, out var n)) return n;
            n = 8;
            foreach (var f in FieldsOf(t)) n += PrimSize(f.FieldType);
            n = Math.Max(12, (n + 3) & ~3L);
            shallow[t] = n;
            return n;
        }

        // Strings, byte arrays and the engine's object records by the field (declaring type.field) or array that first
        // reached them: what holds the heap's text and bytes.
        static readonly Dictionary<string, (long bytes, long n)> owners = new Dictionary<string, (long bytes, long n)>();
        static void Owned(string key, object v)
        {
            if (!(v is string || v is byte[] || v is Unity360.Engine.ChobObject || v is int[] || v is float[])) return;
            if (v is string str) Copy(key, str);
            key = v.GetType().Name + " <- " + key;
            owners.TryGetValue(key, out var x);
            owners[key] = (x.bytes + Size(v), x.n + 1);
        }

        // Strings by their text: how much a shared copy of each text would save, and which fields hold the copies.
        static readonly Dictionary<string, (long copies, long bytes)> byText = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
        static readonly Dictionary<string, (long bytes, long n)> copiesBy = new Dictionary<string, (long bytes, long n)>();
        static void Copy(string key, string s)
        {
            byText.TryGetValue(s, out var x);
            byText[s] = (x.copies + 1, x.bytes + Size(s));
            if (x.copies == 0) return;
            copiesBy.TryGetValue(key, out var c);
            copiesBy[key] = (c.bytes + Size(s), c.n + 1);
        }

        public static void Run(int frame)
        {
            var seen = new HashSet<object>(new RefEq());
            var byRoot = new Dictionary<string, (long bytes, long n)>();
            var typesByRoot = new Dictionary<string, Dictionary<Type, (long bytes, long n)>>();
            // Destroyed engine objects each root still reaches (what a destroyed scene leaves held), by type
            var deadByRoot = new Dictionary<string, Dictionary<string, long>>();
            var byType = new Dictionary<Type, (long bytes, long n)>();
            // Sprite assets each root reaches first (what keeps a scene's sprites after it was left)
            var spritesByRoot = new Dictionary<string, long>();
            var stack = new Stack<object>();
            long total = 0, objects = 0;
            var asms = AppDomain.CurrentDomain.GetAssemblies()
                .OrderBy(a => a.GetName().Name == "Unity360.Engine" ? 0 : a.GetName().Name.StartsWith("UnityEngine") ? 2 : 1).ToList();
            // The engine's tables of every object (the built assets, the object records) are walked last: they
            // reach everything, and what matters is what else holds an object (the unload pass lets go of what
            // only they hold).
            var roots = new List<(Type t, FieldInfo f)>();
            var late = new List<(Type t, FieldInfo f)>();
            foreach (var asm in asms)
            {
                string an = asm.GetName().Name;
                if (an.StartsWith("System") || an.StartsWith("Microsoft") || an == "netstandard" || an == "mscorlib") continue;
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.ContainsGenericParameters) continue;
                    // reading a static runs the type's initializer: Yoga's (UIElements) allocates natively, fails, and its
                    // half-made object's finalizer then ends the process
                    string ns;
                    try { ns = t.Namespace; } catch { continue; }   // (com.steamworks.net's OptionValue doesn't load on .NET)
                    if (ns != null && (ns.StartsWith("UnityEngine.Yoga") || ns.StartsWith("UnityEngine.UIElements"))) continue;
                    FieldInfo[] sf;
                    try { sf = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                    foreach (var f in sf)
                        ((t.FullName == "Unity360.Engine.AssetDb" && f.Name == "built") || (t.FullName == "Unity360.Engine.Objects" && (f.Name == "table" || f.Name == "generation")) ? late : roots).Add((t, f));
                }
            }
            roots.AddRange(late);
            // U360_CENSUS_FIRST=Type::field;...: those roots walked first, in that order (a subsystem's own share: what
            // it reaches before anything else does)
            if (Environment.GetEnvironmentVariable("U360_CENSUS_FIRST") is string firstList)
            {
                var first = new List<(Type t, FieldInfo f)>();
                foreach (var want in firstList.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    foreach (var r in roots.ToList())
                        if (((r.t.FullName ?? r.t.Name) + "::" + r.f.Name).Contains(want)) { first.Add(r); roots.Remove(r); }
                roots.InsertRange(0, first);
            }
            // U360_CENSUS_GOS=1: the GameObjects walked first, in three groups (prefab assets' own, inactive, active): what
            // each kind of object holds before the static fields reach it
            var walk = new List<(string key, Func<object> get)>();
            if (Environment.GetEnvironmentVariable("U360_CENSUS_GOS") == "1")
            {
                var assets = new List<object>(); var inactive = new List<object>(); var active = new List<object>();
                foreach (var go in Unity360.Engine.Typed.GameObjects)
                    if (go != null && !go.Destroyed) (go.IsAsset ? assets : go.ActiveInHierarchy ? active : inactive).Add(go);
                walk.Add(("<GameObjects of prefab assets>", () => assets));
                walk.Add(("<inactive GameObjects>", () => inactive));
                walk.Add(("<active GameObjects>", () => active));
            }
            foreach (var (t, f) in roots)
            {
                if (f.IsLiteral || f.FieldType.IsPrimitive) continue;
                var ff = f;
                walk.Add(((t.FullName ?? t.Name) + "::" + f.Name, () => ff.GetValue(null)));
            }
            {
                {
                    foreach (var (key, get) in walk)
                    {
                        object v;
                        try { v = get(); } catch { continue; }
                        if (v == null || seen.Contains(v)) continue;
                        long rb = 0, rn = 0, rs = 0;
                        Dictionary<string, long> dead = null;
                        var rootTypes = new Dictionary<Type, (long bytes, long n)>();
                        seen.Add(v); stack.Push(v);
                        while (stack.Count > 0)
                        {
                            var o = stack.Pop();
                            long sz = Size(o);
                            rb += sz; rn++;
                            var ot = o.GetType();
                            if (o is UnityEngine.Sprite) rs++;
                            if (o is Unity360.Engine.NObject no && no.Destroyed)
                            {
                                dead ??= new Dictionary<string, long>();
                                string dk = ot.Name + " " + (no is Unity360.Engine.NComponent nc ? nc.Managed?.GetType().Name : no.Name);
                                dead.TryGetValue(dk, out long dn); dead[dk] = dn + 1;
                            }
                            byType.TryGetValue(ot, out var bt);
                            byType[ot] = (bt.bytes + sz, bt.n + 1);
                            rootTypes.TryGetValue(ot, out var rt);
                            rootTypes[ot] = (rt.bytes + sz, rt.n + 1);
                            if (o is string) continue;
                            if (o is Array arr)
                            {
                                var et = ot.GetElementType();
                                if (et.IsPrimitive || et.IsEnum) continue;
                                if (!et.IsValueType)
                                {
                                    foreach (var x in arr) if (x != null && seen.Add(x)) { Owned(ot.Name, x); stack.Push(x); }
                                }
                                else if (FieldsOf(et).Any(ff => !ff.FieldType.IsPrimitive && !ff.FieldType.IsEnum))
                                {
                                    foreach (var x in arr) Children(x, seen, stack);
                                }
                                continue;
                            }
                            Children(o, seen, stack);
                        }
                        total += rb; objects += rn;
                        byRoot[key] = (rb, rn);
                        typesByRoot[key] = rootTypes;
                        if (rs > 0) spritesByRoot[key] = rs;
                        if (dead != null) deadByRoot[key] = dead;
                    }
                }
            }
            foreach (var line in Unity360.Engine.ChobObject.FileLines(Unity360.Engine.AssetDb.LoadedFiles))
                Console.WriteLine("HEAP file " + line);
            Console.WriteLine($"HEAP CENSUS frame {frame}: {objects} objects, ~{total >> 20} MB on a 32-bit heap reached from static fields; GC.GetTotalMemory {GC.GetTotalMemory(true) >> 20} MB (64-bit)");
            foreach (var kv in byRoot.OrderByDescending(k => k.Value.bytes).Take(40))
                Console.WriteLine($"HEAP root {kv.Value.bytes / 1048576.0,8:0.00} MB {kv.Value.n,9}  {kv.Key}");
            // the biggest roots' own types (each object counted under the root that reached it first)
            foreach (var kv in byRoot.OrderByDescending(k => k.Value.bytes).Take(8))
                foreach (var tv in typesByRoot[kv.Key].OrderByDescending(k => k.Value.bytes).Take(kv.Key.StartsWith("<") ? 45 : 10))
                    Console.WriteLine($"HEAP in {kv.Key}: {tv.Value.bytes / 1048576.0,7:0.00} MB {tv.Value.n,8}  {tv.Key.Name}");
            foreach (var kv in byType.OrderByDescending(k => k.Value.bytes).Take(50))
                Console.WriteLine($"HEAP type {kv.Value.bytes / 1048576.0,8:0.00} MB {kv.Value.n,9}  {kv.Key.FullName}");
            foreach (var kv in owners.OrderByDescending(k => k.Value.bytes).Take(60))
                Console.WriteLine($"HEAP owner {kv.Value.bytes / 1048576.0,7:0.00} MB {kv.Value.n,8}  {kv.Key}");
            {
                long all = byText.Values.Sum(v => v.bytes), copies = byText.Values.Sum(v => v.copies), once = 0;
                foreach (var kv in byText) once += Size(kv.Key);
                Console.WriteLine($"HEAP strings {copies} ({all / 1048576.0:0.00} MB), {byText.Count} texts ({once / 1048576.0:0.00} MB): "
                    + $"one copy of each would save {(all - once) / 1048576.0:0.00} MB");
                foreach (var kv in copiesBy.OrderByDescending(k => k.Value.bytes).Take(25))
                    Console.WriteLine($"HEAP copies {kv.Value.bytes / 1048576.0,7:0.00} MB {kv.Value.n,8}  held by {kv.Key}");
                foreach (var kv in byText.OrderByDescending(k => k.Value.bytes - Size(k.Key)).Take(15))
                    Console.WriteLine($"HEAP text {(kv.Value.bytes - Size(kv.Key)) / 1048576.0,7:0.00} MB {kv.Value.copies,8} copies  \"{(kv.Key.Length > 60 ? kv.Key.Substring(0, 60) + "..." : kv.Key)}\"");
            }
            // The live GameObjects by the name of their hierarchy's root: what the scene, the prefab assets loaded and
            // the objects the game made come to (asset: a prefab's own objects; active: active in the hierarchy)
            {
                var gos = new Dictionary<string, (int n, int active, int asset, int roots)>();
                foreach (var go in Unity360.Engine.Typed.GameObjects)
                {
                    if (go == null || go.Destroyed) continue;
                    var t = go.Transform;
                    while (t?.Parent != null) t = t.Parent;
                    string rn = (t?.GameObject?.Name ?? "?") + (go.IsAsset ? " [asset]" : go.DontDestroy ? " [kept]" : "");
                    gos.TryGetValue(rn, out var c);
                    gos[rn] = (c.n + 1, c.active + (go.ActiveInHierarchy ? 1 : 0), c.asset + (go.IsAsset ? 1 : 0), c.roots + (ReferenceEquals(t?.GameObject, go) ? 1 : 0));
                }
                Console.WriteLine($"HEAP gameobjects {gos.Values.Sum(v => v.n)} live: {gos.Values.Sum(v => v.active)} active, {gos.Values.Sum(v => v.asset)} in prefab assets");
                foreach (var kv in gos.OrderByDescending(k => k.Value.n).Take(40))
                    Console.WriteLine($"HEAP gos {kv.Value.n,7} ({kv.Value.active} active) in {kv.Value.roots} hierarchies named {kv.Key}");
                // the biggest non-asset roots' children by name: what a pool or the game's prefab holds
                var below = new Dictionary<string, Dictionary<string, (int copies, int gos)>>();
                foreach (var go in Unity360.Engine.Typed.GameObjects)
                {
                    if (go == null || go.Destroyed || go.IsAsset) continue;
                    var t = go.Transform;
                    if (t == null) continue;
                    var child = t; var top = t.Parent;
                    if (top == null) continue;
                    while (top.Parent != null) { child = top; top = top.Parent; }
                    string rn = top.GameObject?.Name ?? "?";
                    if (rn != "ObjectPool" && rn != "Game Prefab" && rn != "Death Scene") continue;
                    string cn = (child.GameObject?.Name ?? "?").Replace("(Clone)", "").Trim();
                    if (!below.TryGetValue(rn, out var m)) below[rn] = m = new Dictionary<string, (int, int)>();
                    m.TryGetValue(cn, out var c);
                    m[cn] = (c.copies + (ReferenceEquals(child, t) ? 1 : 0), c.gos + 1);
                }
                foreach (var kv in below)
                    foreach (var cv in kv.Value.OrderByDescending(x => x.Value.gos).Take(25))
                        Console.WriteLine($"HEAP under {kv.Key}: {cv.Value.gos,6} GameObjects in {cv.Value.copies,4} copies of {cv.Key}");
            }
            foreach (var kv in spritesByRoot.OrderByDescending(k => k.Value).Take(12))
                Console.WriteLine($"HEAP sprites {kv.Value,7} reached first from {kv.Key}");
            foreach (var kv in deadByRoot.OrderByDescending(k => k.Value.Values.Sum()).Take(20))
                Console.WriteLine($"HEAP dead {kv.Value.Values.Sum(),7} destroyed objects held by {kv.Key}: "
                    + string.Join(", ", kv.Value.OrderByDescending(x => x.Value).Take(8).Select(x => $"{x.Key} {x.Value}")));
        }

        /// <summary>
        /// U360_CENSUS_PATH=name[;name]: what holds each prefab asset of that root name, as AssetUnload's pass sees it: a
        /// breadth-first walk from the static fields but the tables the pass weakens (AssetDb.built and files, Objects'
        /// table, Typed's lists), loaded records' Managed left out (the pass drops it), up to 4 chains to the asset's
        /// managed objects (round 7: unload let go of nothing; main menu templates the game released stayed).
        /// </summary>
        public static void Paths(string names)
        {
            var want = names.Split(';', StringSplitOptions.RemoveEmptyEntries);
            var targets = new HashSet<object>(new RefEq());
            foreach (var r in Unity360.Engine.Objects.Live())
            {
                if (r.Managed == null) continue;
                var go = r as Unity360.Engine.NGameObject ?? (r as Unity360.Engine.NComponent)?.GameObject;
                if (go == null || !go.IsAsset) continue;
                var t = go.Transform;
                while (t?.Parent != null) t = t.Parent;
                string rn = t?.GameObject?.Name ?? "";
                if (want.Any(w => rn.Contains(w))) targets.Add(r.Managed);
            }
            Console.WriteLine($"PATH {targets.Count} managed objects of prefab assets named {names}");
            var parent = new Dictionary<object, (object from, string via)>(new RefEq());
            var queue = new Queue<object>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string an = asm.GetName().Name;
                if (an.StartsWith("System") || an.StartsWith("Microsoft") || an == "netstandard" || an == "mscorlib") continue;
                Type[] types;
                try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.ContainsGenericParameters) continue;
                    string ns; try { ns = t.Namespace; } catch { continue; }
                    if (ns != null && (ns.StartsWith("UnityEngine.Yoga") || ns.StartsWith("UnityEngine.UIElements"))) continue;
                    if (t.FullName == "Cult360.Player.HeapCensus") continue;
                    FieldInfo[] sf;
                    try { sf = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                    foreach (var f in sf)
                    {
                        if (f.IsLiteral || f.FieldType.IsPrimitive) continue;
                        if ((t.FullName == "Unity360.Engine.AssetDb" && (f.Name == "built" || f.Name == "files"))
                            || (t.FullName == "Unity360.Engine.Objects" && (f.Name == "table" || f.Name == "generation"))) continue;
                        object v; try { v = f.GetValue(null); } catch { continue; }
                        if (v == null || parent.ContainsKey(v)) continue;
                        parent[v] = (null, t.FullName + "::" + f.Name);
                        queue.Enqueue(v);
                    }
                }
            }
            int found = 0;
            var shown = new HashSet<string>();
            void Edge(object from, string via, object v)
            {
                if (v == null || parent.ContainsKey(v)) return;
                parent[v] = (from, via);
                if (targets.Contains(v) && found < 4)
                {
                    var chain = new List<string>();
                    for (object c = v; c != null; c = parent[c].from) chain.Add(parent[c].via + " (" + c.GetType().Name + (c is UnityEngine.Object uo && Unity360.Engine.Objects.Peek(uo) is Unity360.Engine.NObject nr ? " " + nr.Name : "") + ")");
                    chain.Reverse();
                    string text = string.Join(" -> ", chain);
                    if (shown.Add(text)) { found++; Console.WriteLine("PATH " + text); }
                }
                queue.Enqueue(v);
            }
            while (queue.Count > 0 && found < 4)
            {
                var o = queue.Dequeue();
                if (o is string) continue;
                var ot = o.GetType();
                if (o is Array arr)
                {
                    var et = ot.GetElementType();
                    if (et.IsPrimitive || et.IsEnum || et.IsPointer) continue;
                    int i = 0;
                    if (!et.IsValueType) { foreach (var x in arr) { Edge(o, "[" + i + "]", x); i++; } }
                    else foreach (var x in arr)
                    {
                        foreach (var f in FieldsOf(et))
                        {
                            if (f.FieldType == typeof(System.Runtime.DependentHandle))
                            {
                                object key = null, dep = null;
                                try { var dh = (System.Runtime.DependentHandle)f.GetValue(x); if (dh.IsAllocated) { key = dh.Target; dep = dh.Dependent; } } catch { }
                                if (key != null && dep != null) Edge(o, "[" + i + "] value (key " + key.GetType().Name + (key is UnityEngine.Object ko && Unity360.Engine.Objects.Peek(ko) is Unity360.Engine.NObject kr ? " " + kr.Name : "") + ")", dep);
                                continue;
                            }
                            if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum && !f.FieldType.IsValueType) { object v; try { v = f.GetValue(x); } catch { continue; } Edge(o, "[" + i + "]." + f.Name, v); }
                        }
                        i++;
                    }
                    continue;
                }
                bool loadedRecord = o is Unity360.Engine.NObject rec && rec.Persistent;
                foreach (var f in FieldsOf(ot))
                {
                    var ft = f.FieldType;
                    if (ft.IsPrimitive || ft.IsEnum || ft == typeof(IntPtr) || ft.IsPointer) continue;
                    if (loadedRecord && (f.Name == "Managed" || f.Name == "TargetAudio" || f.Name == "RootBone" || f.Name == "Bones" || f.Name == "WorldCamera")) continue;   // the pass drops these (LetGoForUnload)
                    object v; try { v = f.GetValue(o); } catch { continue; }
                    if (v == null) continue;
                    if (v is System.Runtime.DependentHandle dh)
                    {
                        // a ConditionalWeakTable's entry: its value lives while its key does
                        object key = null, dep = null;
                        try { key = dh.Target; dep = dh.Dependent; } catch { }
                        if (key != null && dep != null) Edge(o, f.Name + " value (key " + key.GetType().Name + (key is UnityEngine.Object ko && Unity360.Engine.Objects.Peek(ko) is Unity360.Engine.NObject kr ? " " + kr.Name : "") + ")", dep);
                        continue;
                    }
                    if (ft.IsValueType)
                    {
                        foreach (var g in FieldsOf(ft))
                            if (!g.FieldType.IsPrimitive && !g.FieldType.IsEnum && !g.FieldType.IsValueType && g.FieldType != typeof(IntPtr)) { object w; try { w = g.GetValue(v); } catch { continue; } Edge(o, f.Name + "." + g.Name, w); }
                        continue;
                    }
                    Edge(o, f.Name, v);
                }
            }
            if (found == 0) Console.WriteLine("PATH none found");
        }

        static void Children(object o, HashSet<object> seen, Stack<object> stack)
        {
            foreach (var f in FieldsOf(o.GetType()))
            {
                var ft = f.FieldType;
                if (ft.IsPrimitive || ft.IsEnum || ft == typeof(IntPtr) || ft.IsPointer) continue;
                object v;
                try { v = f.GetValue(o); } catch { continue; }
                if (v == null) continue;
                if (ft.IsValueType) { Children(v, seen, stack); continue; }   // a struct's references
                if (seen.Add(v)) { Owned(o.GetType().Name + "." + f.Name, v); stack.Push(v); }
            }
        }
    }
}
