using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>
    /// Decodes a script's serialized field bytes (Unity 6 binary format,
    /// no type tree) by walking the real managed type with Unity's
    /// serialization rules. Every object must consume its bytes exactly; a
    /// mismatch is reported once per type and the object keeps its defaults
    /// from that field on.
    /// </summary>
    public static class FieldDecoder
    {
        public static int Decoded, Mismatched;
        // U360_MEM_TRACE=1: the heap around each decode of 1 MB or more (=2: live, after a full collection each side)
        const int BigRaw = 1 << 20;
        static readonly bool MemTrace = Environment.GetEnvironmentVariable("U360_MEM_TRACE") is string mt && mt != "0";
        static readonly bool MemLive = Environment.GetEnvironmentVariable("U360_MEM_TRACE") == "2";
        static readonly HashSet<Type> reported = new HashSet<Type>();

        /// <summary>
        /// The serialized bytes being read: the whole value (D from 0), or a window onto a value of 1 MB or more kept in
        /// its file (a ChobBlob: the object's parse leaves it there). The game's I2Languages is 12 MB: read whole it was
        /// two arrays of its size (the object's bytes and the value copied out of them), large objects that stayed
        /// until a full collection, and the console's boot ran out of memory there. Through the window it costs
        /// WindowBytes, and a string or byte list longer than the window grows it for that read.
        /// </summary>
        sealed class Bin
        {
            public byte[] D; public int P;
            public readonly ChobFile File; public readonly SceneBuild Scene;
            readonly ChobBlob blob;   // null: D is the whole value
            long done;                // bytes of the value before D[0] (a multiple of 4: alignment is the value's)
            int len;                  // bytes of D in use
            public const int WindowBytes = 64 << 10;
            public Bin(byte[] d, ChobFile f, SceneBuild s) { D = d; len = d.Length; File = f; Scene = s; }
            public Bin(ChobBlob b, ChobFile f, SceneBuild s) { blob = b; D = new byte[Math.Min(WindowBytes, b.Count)]; File = f; Scene = s; }
            /// <summary>Bytes of the value read so far, and in all.</summary>
            public long Pos => done + P;
            public long Total => blob != null ? blob.Count : len;
            public long Left => Total - Pos;
            public void Need(int n)
            {
                if (P + n <= len) return;
                if (blob == null || n < 0 || Pos + n > blob.Count)
                    throw new FormatException("read past end at " + Pos + "+" + n + " of " + Total);
                // keep from P (rounded down to 4) on, then fill the window from the file
                int from = P & ~3, keep = Math.Max(0, len - from);   // (P past len: alignment padding not read yet)
                int size = Math.Max(D.Length, (P - from) + n);
                var dst = size > D.Length ? new byte[size] : D;
                if (keep > 0) Buffer.BlockCopy(D, from, dst, 0, keep);
                D = dst;
                done += from;
                P -= from;
                len = keep;
                int want = (int)Math.Min(D.Length - len, blob.Count - (done + len));
                Blobs.ReadAt(blob.Path, blob.Offset + done + len, D, len, want);
                len += want;
            }
            public int I32() { Need(4); int v = D[P] | D[P + 1] << 8 | D[P + 2] << 16 | D[P + 3] << 24; P += 4; return v; }
            public long I64() { long lo = (uint)I32(), hi = (uint)I32(); return lo | hi << 32; }
            public float F32() => BitConverter.Int32BitsToSingle(I32());
            public double F64() => BitConverter.Int64BitsToDouble(I64());
            public byte U8() { Need(1); return D[P++]; }
            public short I16() { Need(2); short v = (short)(D[P] | D[P + 1] << 8); P += 2; return v; }
            public void Align() { P = (P + 3) & ~3; }
        }

        // ---- Columns of a big table left unread

        /// <summary>The last size of each class read from values of 1 MB or more (ColumnsNotRead's check).</summary>
        public static readonly Dictionary<string, long> BigSizes = new Dictionary<string, long>();
        /// <summary>This run left columns of a table null (LeaveUnread).</summary>
        public static bool ColumnsLeft { get; private set; }
        static string skipOwner, skipField;
        static bool[] skip;

        static string UnreadPath(string type) => System.IO.Path.Combine(Application.temporaryCachePath, "Unread_" + type + ".txt");

        /// <summary>
        /// From the next start on, the string columns i with unread[i] of field (a string[] of class owner, in the asset
        /// class type) stay null as its asset is read: the game holds them on disk and let them go as soon as it had them
        /// (I2's sixteen translations, 180,000 strings of the boot made to be dropped). For this game version and this
        /// asset's size alone. Null: read all again.
        /// </summary>
        public static void LeaveUnread(string type, string owner, string field, bool[] unread)
        {
            string fn = UnreadPath(type);
            if (unread == null) { System.IO.File.Delete(fn); return; }
            if (!BigSizes.TryGetValue(type, out long size)) return;
            var sb = new System.Text.StringBuilder();
            foreach (bool b in unread) sb.Append(b ? '1' : '0');
            System.IO.File.WriteAllText(fn, Application.version + "\t" + size + "\t" + owner + "\t" + field + "\t" + sb);
        }

        static void FindUnread(string type, long size)
        {
            string fn = UnreadPath(type);
            if (!System.IO.File.Exists(fn)) return;
            var p = System.IO.File.ReadAllText(fn).Split('\t');
            if (p.Length != 5 || p[0] != Application.version || p[1] != size.ToString()) return;
            skipOwner = p[2]; skipField = p[3];
            skip = Array.ConvertAll(p[4].ToCharArray(), c => c == '1');
            ColumnsLeft = true;
        }

        static string[] StringsExcept(Bin b)
        {
            var a = new string[Count(b)];
            for (int i = 0; i < a.Length; i++)
            {
                if (i >= skip.Length || !skip[i]) { a[i] = Str(b); continue; }
                int n = b.I32();
                b.Need(n); b.P += n; b.Align();
            }
            b.Align();
            return a;
        }

        public static void Apply(object target, ChobObject co, SceneBuild scene)
        {
            var value = Tree.Get(co.Tree, "_raw");
            Bin b;
            if (value is byte[] raw) b = new Bin(raw, co.File, scene);
            else if (value is ChobBlob blob && blob.Raw) b = new Bin(blob, co.File, scene);
            else return;
            var t = target.GetType();
            long heapAt = b.Total >= BigRaw && MemTrace ? GC.GetTotalMemory(MemLive) : 0;
            if (b.Total >= BigRaw)
            {
                BigSizes[t.Name] = b.Total;
                try { FindUnread(t.Name, b.Total); } catch (Exception e) { Log.Line("FieldDecoder: " + e.Message); }
            }
            try
            {
                ReadFields(b, target, t, 0);
                if (b.Pos != b.Total) Mismatch(t, $"consumed {b.Pos} of {b.Total} bytes");
                else Decoded++;
            }
            catch (Exception e) { Mismatch(t, e.GetType().Name + " at byte " + b.Pos + " of " + b.Total + ": " + e.Message); }
            finally { skip = null; }
            if (heapAt != 0)
                Console.WriteLine($"MEM decode {t.Name} {co.File?.Name}:{co.PathId} {b.Total >> 10} KB{(value is ChobBlob ? " from the file" : "")}: heap {heapAt >> 20} -> {GC.GetTotalMemory(MemLive) >> 20} MB{(MemLive ? " live" : "")}");
        }

        static string Show(object v)
        {
            if (v == null) return "null";
            if (v is string s) return "\"" + (s.Length > 40 ? s.Substring(0, 40) + "..." : s) + "\"";
            if (v is Array a) return v.GetType().GetElementType().Name + "[" + a.Length + "]";
            if (v is IList l) return "List[" + l.Count + "]";
            return v.ToString();
        }

        static void Mismatch(Type t, string what)
        {
            Mismatched++;
            if (reported.Add(t)) AssetDb.Problem("serialized fields of " + t.FullName + ": " + what);
        }

        static void ReadFields(Bin b, object obj, Type t, int depth)
        {
            var plan = PlanOf(t);
            var fields = plan.Fields ??= Serialization.Fields(t);
            var fplans = plan.FieldPlans ??= Array.ConvertAll(fields, f => PlanOf(f.FieldType));
            for (int i = 0; i < fields.Length; i++)
            {
                var f = fields[i];
                if (depth > 7 && !Serialization.DepthAllows(f.FieldType, depth)) continue;
                long at = b.Pos;
                object v = skip != null && f.Name == skipField && t.Name == skipOwner && f.FieldType == typeof(string[])
                    ? StringsExcept(b) : Read(b, fplans[i], depth, true);
                Trace?.Invoke(new string(' ', depth * 2) + at + " " + f.DeclaringType.Name + "." + f.Name + " : " + f.FieldType.Name + " = " + Show(v));
                f.SetValue(obj, v);
            }
        }

        // What a type is to the decoder, worked out once: the decoder asked the type system for each value read
        // (IsEnum, GetTypeCode, IsAssignableFrom, IsArray, Namespace, Name), and NativeAOT decodes its metadata at
        // each such question: the loading scene's controller maps, fonts and languages took the console 5 s.
        enum Kind : byte { Composite, Enum, Bool, U8, I8, I16, U16, Char, I32, U32, I64, U64, F32, F64, String, Object, Array, List, Unity }

        sealed class Plan
        {
            public Kind Kind;
            public Type Type, Elem;
            public Plan Under, ElemPlan;     // an enum's underlying type; an array's or list's elements
            public string Unity;             // a UnityEngine struct or native class read by UnityStruct
            public FieldInfo[] Fields;
            public Plan[] FieldPlans;
            public ConstructorInfo Ctor;     // a class's parameterless constructor (null: made uninitialised)
            public bool CtorKnown;
        }

        static readonly Dictionary<Type, Plan> plans = new Dictionary<Type, Plan>();

        static Plan PlanOf(Type t)
        {
            if (plans.TryGetValue(t, out var p)) return p;
            p = new Plan { Type = t };
            plans[t] = p;
            if (t.IsEnum) { p.Kind = Kind.Enum; p.Under = PlanOf(Enum.GetUnderlyingType(t)); return p; }
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: p.Kind = Kind.Bool; return p;
                case TypeCode.Byte: p.Kind = Kind.U8; return p;
                case TypeCode.SByte: p.Kind = Kind.I8; return p;
                case TypeCode.Int16: p.Kind = Kind.I16; return p;
                case TypeCode.UInt16: p.Kind = Kind.U16; return p;
                case TypeCode.Char: p.Kind = Kind.Char; return p;
                case TypeCode.Int32: p.Kind = Kind.I32; return p;
                case TypeCode.UInt32: p.Kind = Kind.U32; return p;
                case TypeCode.Int64: p.Kind = Kind.I64; return p;
                case TypeCode.UInt64: p.Kind = Kind.U64; return p;
                case TypeCode.Single: p.Kind = Kind.F32; return p;
                case TypeCode.Double: p.Kind = Kind.F64; return p;
                case TypeCode.String: p.Kind = Kind.String; return p;
            }
            if (typeof(UObject).IsAssignableFrom(t)) { p.Kind = Kind.Object; return p; }
            if (t.IsArray) { p.Kind = Kind.Array; p.Elem = t.GetElementType(); return p; }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) { p.Kind = Kind.List; p.Elem = t.GetGenericArguments()[0]; return p; }
            if (t.Namespace == "UnityEngine" && UnityNames.Contains(t.Name)) { p.Kind = Kind.Unity; p.Unity = t.Name; return p; }
            p.Kind = Kind.Composite;
            return p;
        }

        static readonly HashSet<string> UnityNames = new HashSet<string>
        {
            "Vector2", "Vector3", "Vector4", "Quaternion", "Color", "Color32", "Rect", "Bounds", "LayerMask", "Vector2Int", "Vector3Int",
            "Matrix4x4", "AnimationCurve", "Gradient", "RectOffset",
        };

        static object Read(Bin b, Type t, int depth, bool aligned) => Read(b, PlanOf(t), depth, aligned);

        static object Read(Bin b, Plan p, int depth, bool aligned)
        {
            switch (p.Kind)
            {
                case Kind.Enum: return Enum.ToObject(p.Type, Read(b, p.Under, depth, aligned));
                case Kind.Bool: { var v = b.U8() != 0; if (aligned) b.Align(); return v ? True : False; }
                case Kind.U8: { var v = b.U8(); if (aligned) b.Align(); return v; }
                case Kind.I8: { var v = (sbyte)b.U8(); if (aligned) b.Align(); return v; }
                case Kind.I16: { var v = b.I16(); if (aligned) b.Align(); return v; }
                case Kind.U16: { var v = (ushort)b.I16(); if (aligned) b.Align(); return v; }
                case Kind.Char: { var v = (char)b.I16(); if (aligned) b.Align(); return v; }
                case Kind.I32: { int v = b.I32(); return v >= -128 && v < 1024 ? SmallInts[v + 128] : v; }
                case Kind.U32: return (uint)b.I32();
                case Kind.I64: return b.I64();
                case Kind.U64: return (ulong)b.I64();
                case Kind.F32:
                    {
                        float v = b.F32();
                        return BitConverter.SingleToInt32Bits(v) switch { 0 => FloatZero, 0x3F800000 => FloatOne, _ => v };
                    }
                case Kind.F64: return b.F64();
                case Kind.String: return Str(b);
                case Kind.Object:
                    {
                        var ptr = new PPtr(b.I32(), b.I64());
                        if (ptr.IsNull) return null;
                        var o = AssetDb.Resolve(b.File, ptr, b.Scene);
                        return o != null && p.Type.IsInstanceOfType(o) ? o : null;
                    }
                case Kind.Array:
                    {
                        int n = Count(b);
                        var arr = Array.CreateInstance(p.Elem, n);
                        if (!FillPrimitives(b, arr, n))
                        {
                            var ep = p.ElemPlan ??= PlanOf(p.Elem);
                            for (int i = 0; i < n; i++) arr.SetValue(Read(b, ep, depth + 1, false), i);
                        }
                        b.Align();
                        return arr;
                    }
                case Kind.List:
                    {
                        int n = Count(b);
                        var list = (IList)Activator.CreateInstance(p.Type);
                        var ep = p.ElemPlan ??= PlanOf(p.Elem);
                        for (int i = 0; i < n; i++) list.Add(Read(b, ep, depth + 1, false));
                        b.Align();
                        return list;
                    }
                case Kind.Unity:
                    UnityStruct(b, p.Unity, out var us);
                    return us;
            }
            // [Serializable] class or struct, inline. Unity runs a parameterless
            // constructor when the class has one, else makes it uninitialised.
            var inst = New(p);
            ReadFields(b, inst, p.Type, depth + 1);
            return inst;
        }

        // Shared boxes for the values decoded most (boxes can't change; SetValue unboxes them): every field's value
        // was boxed anew, 15 MB of the boot's and the room's garbage in ints, floats and flags.
        static readonly object True = true, False = false, FloatZero = 0f, FloatOne = 1f;
        static readonly object[] SmallInts = MakeSmallInts();
        static object[] MakeSmallInts() { var a = new object[1152]; for (int i = 0; i < a.Length; i++) a[i] = i - 128; return a; }

        static string Str(Bin b)
        {
            int n = b.I32();
            b.Need(n);
            var s = System.Text.Encoding.UTF8.GetString(b.D, b.P, n);
            b.P += n; b.Align();
            return s;
        }

        /// <summary>An array of numbers, flags or strings read straight into its elements (no box per element).</summary>
        static bool FillPrimitives(Bin b, Array arr, int n)
        {
            switch (arr)
            {
                case int[] a: for (int i = 0; i < n; i++) a[i] = b.I32(); return true;
                case float[] a: for (int i = 0; i < n; i++) a[i] = b.F32(); return true;
                case byte[] a: b.Need(n); Buffer.BlockCopy(b.D, b.P, a, 0, n); b.P += n; return true;
                case bool[] a: for (int i = 0; i < n; i++) a[i] = b.U8() != 0; return true;
                case uint[] a: for (int i = 0; i < n; i++) a[i] = (uint)b.I32(); return true;
                case short[] a: for (int i = 0; i < n; i++) a[i] = b.I16(); return true;
                case ushort[] a: for (int i = 0; i < n; i++) a[i] = (ushort)b.I16(); return true;
                case long[] a: for (int i = 0; i < n; i++) a[i] = b.I64(); return true;
                case string[] a: for (int i = 0; i < n; i++) a[i] = Str(b); return true;
                case Vector2[] a: for (int i = 0; i < n; i++) a[i] = new Vector2(b.F32(), b.F32()); return true;
                case Vector3[] a: for (int i = 0; i < n; i++) a[i] = new Vector3(b.F32(), b.F32(), b.F32()); return true;
                case Color[] a: for (int i = 0; i < n; i++) a[i] = new Color(b.F32(), b.F32(), b.F32(), b.F32()); return true;
            }
            return false;
        }

        public static object New(Type t) => New(PlanOf(t));

        static object New(Plan p)
        {
            var t = p.Type;
            if (t.IsValueType) return Activator.CreateInstance(t);
            if (!p.CtorKnown)
            {
                p.Ctor = t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                p.CtorKnown = true;
            }
            return p.Ctor != null ? p.Ctor.Invoke(null) : System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
        }

        /// <summary>When set, every decoded field is reported (offset, name, type, value).</summary>
        public static Action<string> Trace;

        static int Count(Bin b)
        {
            int n = b.I32();
            if (n < 0 || n > b.Left + 1 && n > 1 << 20) throw new FormatException("bad element count " + n);
            return n;
        }

        static bool UnityStruct(Bin b, string name, out object v)
        {
            v = null;
            switch (name)
            {
                case "Vector2": v = new Vector2(b.F32(), b.F32()); return true;
                case "Vector3": v = new Vector3(b.F32(), b.F32(), b.F32()); return true;
                case "Vector4": v = new Vector4(b.F32(), b.F32(), b.F32(), b.F32()); return true;
                case "Quaternion": v = new Quaternion(b.F32(), b.F32(), b.F32(), b.F32()); return true;
                case "Color": v = new Color(b.F32(), b.F32(), b.F32(), b.F32()); return true;
                case "Color32": v = new Color32(b.U8(), b.U8(), b.U8(), b.U8()); return true;
                case "Rect": v = new Rect(b.F32(), b.F32(), b.F32(), b.F32()); return true;
                case "Bounds":
                    {
                        var c = new Vector3(b.F32(), b.F32(), b.F32());
                        var e = new Vector3(b.F32(), b.F32(), b.F32());
                        v = new Bounds(c, e * 2f); return true;
                    }
                case "LayerMask": { LayerMask m = b.I32(); v = m; return true; }
                case "Vector2Int": v = new Vector2Int(b.I32(), b.I32()); return true;
                case "Vector3Int": v = new Vector3Int(b.I32(), b.I32(), b.I32()); return true;
                case "Matrix4x4":
                    {
                        var m = new Matrix4x4();
                        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = b.F32();
                        v = m; return true;
                    }
                case "AnimationCurve":
                    {
                        int n = Count(b);
                        var keys = new Keyframe[n];
                        // Unity 2018+: time, value, inSlope, outSlope, weightedMode, inWeight, outWeight
                        for (int i = 0; i < n; i++)
                        {
                            float kt = b.F32(), kv = b.F32(), ki = b.F32(), ko = b.F32();
                            int wm = b.I32(); float wi = b.F32(), wo = b.F32();
                            keys[i] = new Keyframe(kt, kv, ki, ko, wi, wo) { weightedMode = (WeightedMode)wm };
                        }
                        int pre = b.I32(), post = b.I32(); b.I32();   // rotation order
                        var curve = new AnimationCurve(keys);
                        curve.preWrapMode = Icalls.CurveWrapFromInternal(pre);
                        curve.postWrapMode = Icalls.CurveWrapFromInternal(post);
                        v = curve; return true;
                    }
                case "Gradient":
                    {
                        var cols = new Color[8];
                        for (int i = 0; i < 8; i++) cols[i] = new Color(b.F32(), b.F32(), b.F32(), b.F32());
                        var ct = new ushort[8]; var at = new ushort[8];
                        for (int i = 0; i < 8; i++) ct[i] = (ushort)b.I16();
                        for (int i = 0; i < 8; i++) at[i] = (ushort)b.I16();
                        // 2022.3: m_Mode, m_ColorSpace, m_NumColorKeys and m_NumAlphaKeys, a byte each (its type tree)
                        int mode = b.U8();
                        b.U8();
                        int nc = b.U8(), na = b.U8(); b.Align();
                        var g = new Gradient();
                        var ck = new GradientColorKey[nc];
                        for (int i = 0; i < nc; i++) ck[i] = new GradientColorKey(cols[i], ct[i] / 65535f);
                        var ak = new GradientAlphaKey[na];
                        for (int i = 0; i < na; i++) ak[i] = new GradientAlphaKey(cols[i].a, at[i] / 65535f);
                        g.SetKeys(ck, ak);
                        g.mode = (GradientMode)mode;
                        v = g; return true;
                    }
                case "RectOffset": v = new RectOffset(b.I32(), b.I32(), b.I32(), b.I32()); return true;
            }
            return false;
        }
    }
}
