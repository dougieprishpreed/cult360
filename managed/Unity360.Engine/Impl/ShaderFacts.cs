using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// What Unity reads from a shader to order and blend its materials' draws, from objects/SHADERS.TXT
    /// (tools/convert_shaders.py; the converted Shader objects keep only their names): the render queue of its first
    /// SubShader's Queue tag, its RenderType tag (TransparentCutout: its pixel program clips by alpha at _Cutoff), and
    /// the first normal pass's blend factors, depth write and cull, each fixed or named by a material property. Shaders
    /// are found by name (a bundle's copy of a shader has its name); a shader missing from the file has no facts, and
    /// the draws keep their name-based guesses.
    /// </summary>
    public sealed class ShaderFacts
    {
        public int Queue;
        public bool Cutout;
        int src, dst, zWrite, cull;
        int srcProp = -1, dstProp = -1, zWriteProp = -1, cullProp = -1;

        int propsAt = -1, propsSize;
        static string propsFile;
        /// <summary>A property the shader declares: 'f' a number, 'v' a vector or colour, 't' a texture; its default.</summary>
        public readonly struct Property
        {
            public readonly int Id; public readonly char Kind; public readonly Vector4 Value;
            public Property(int id, char kind, Vector4 value) { Id = id; Kind = kind; Value = value; }
        }
        Property[] declared;

        /// <summary>What the shader declares (SHPROPS.TXT, read when first asked).</summary>
        public Property[] Declared
        {
            get
            {
                if (declared != null) return declared;
                declared = Array.Empty<Property>();
                if (propsAt < 0 || propsSize <= 0 || propsFile == null || !System.IO.File.Exists(propsFile)) return declared;
                var line = new byte[propsSize];
                using (var f = System.IO.File.OpenRead(propsFile))
                {
                    f.Seek(propsAt, System.IO.SeekOrigin.Begin);
                    for (int got = 0, n; got < line.Length; got += n) if ((n = f.Read(line, got, line.Length - got)) <= 0) return declared;
                }
                var parts = System.Text.Encoding.UTF8.GetString(line).Split('\t');
                var list = new List<Property>(parts.Length);
                foreach (var part in parts)
                {
                    var w = part.Split(' ');
                    if (w.Length < 2 || w[1].Length != 1) continue;
                    var v = Vector4.zero;
                    for (int i = 0; i < 4 && i + 2 < w.Length; i++)
                        if (float.TryParse(w[i + 2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float x)) v[i] = x;
                    list.Add(new Property(ShaderProps.Id(w[0]), w[1][0], v));
                }
                return declared = list.ToArray();
            }
        }

        static Dictionary<string, ShaderFacts> byName;
        static readonly Dictionary<Shader, ShaderFacts> byShader = new Dictionary<Shader, ShaderFacts>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);

        public static void Load(string objects)
        {
            byName = new Dictionary<string, ShaderFacts>(StringComparer.Ordinal);
            string fn = System.IO.Path.Combine(objects, "SHADERS.TXT");
            propsFile = System.IO.Path.Combine(objects, "SHPROPS.TXT");
            if (!System.IO.File.Exists(fn)) { Log.Line("ShaderFacts: no SHADERS.TXT (tools/convert_shaders.py): queues and blending from shader names"); return; }
            foreach (var line in Platform.ReadLines(fn))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                var p = line.Split('\t');
                if (p.Length < 7 || !int.TryParse(p[1], out int q)) continue;
                var f = new ShaderFacts { Queue = q, Cutout = p[2] == "TransparentCutout" };
                Value(p[3], out f.src, out f.srcProp);
                Value(p[4], out f.dst, out f.dstProp);
                Value(p[5], out f.zWrite, out f.zWriteProp);
                Value(p[6], out f.cull, out f.cullProp);
                if (p.Length >= 9 && int.TryParse(p[7], out int at) && int.TryParse(p[8], out int size)) { f.propsAt = at; f.propsSize = size; }
                byName[p[0]] = f;
            }
            Log.Line($"ShaderFacts: {byName.Count} shaders' queues and blend states");
        }

        /// <summary>A state value: a number, "@" and the property setting it, or "?" (not known: -1).</summary>
        static void Value(string s, out int value, out int prop)
        {
            prop = -1; value = -1;
            if (s.StartsWith("@", StringComparison.Ordinal)) prop = ShaderProps.Id(s.Substring(1));
            else if (float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) value = (int)v;
        }

        public static ShaderFacts Of(Shader sh)
        {
            if (sh == null || byName == null || byName.Count == 0) return null;
            if (byShader.TryGetValue(sh, out var f)) return f;
            byName.TryGetValue(Objects.Of(sh)?.Name ?? "", out f);
            byShader[sh] = f;
            return f;
        }

        int Get(MaterialState ms, int value, int prop) =>
            prop < 0 ? value : ms != null && ms.Floats.TryGetValue(prop, out float v) ? (int)v : -1;

        /// <summary>UnityEngine.Rendering.BlendMode values (0 Zero, 1 One, 5 SrcAlpha, 10 OneMinusSrcAlpha ...); -1 not known.</summary>
        public int SrcBlend(MaterialState ms) => Get(ms, src, srcProp);
        public int DstBlend(MaterialState ms) => Get(ms, dst, dstProp);
        /// <summary>1 when the pass writes depth, 0 when not, -1 not known.</summary>
        public int ZWrite(MaterialState ms) => Get(ms, zWrite, zWriteProp);
        /// <summary>UnityEngine.Rendering.CullMode (0 off, 1 front, 2 back); -1 not known.</summary>
        public int Cull(MaterialState ms) => Get(ms, cull, cullProp);
    }
}
