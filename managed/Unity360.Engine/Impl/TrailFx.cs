using System;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Cult of the Lamb's COTL/FX_Trail_A (the arc of the Lamb's weapons, enemies' too): the values
    /// console/xsdk/shaders/trail.frag takes, in the particle shader's slots (ParticleFx.Slots). Its pictures are _MaskTex and
    /// _NoiseTex: drawn as a plain mesh, which has neither, the whole arc's mesh showed white.
    /// </summary>
    public static unsafe class TrailFx
    {
        static readonly int maskId = ShaderProps.Id("_MaskTex"), noiseId = ShaderProps.Id("_NoiseTex"), colorId = ShaderProps.Id("_Color"),
            innerId = ShaderProps.Id("_InnerColor"), scrollId = ShaderProps.Id("_NoiseScroll"), offsetId = ShaderProps.Id("_VelocityOffset"),
            rangeId = ShaderProps.Id("_GlowRange"), influenceId = ShaderProps.Id("_NoiseInfluence"), cutoffId = ShaderProps.Id("_AlphaCutoff"),
            srcId = ShaderProps.Id("_SrcBlend"), dstId = ShaderProps.Id("_DstBlend"), testId = ShaderProps.Id("_ZTest"), exposureId = ShaderProps.Id("_GlobalExposure");

        static float F(MaterialState ms, int id, float def) => ms.Floats.TryGetValue(id, out float v) ? v : def;
        static Vector4 V(MaterialState ms, int id, Vector4 def) => ms.Vectors.TryGetValue(id, out var v) ? v : def;

        public static bool Is(Shader sh) => sh != null && Objects.Of(sh)?.Name == "COTL/FX_Trail_A";

        /// <summary>The material's values into a. False: no material, or no mask to cut the arc out with.</summary>
        public static bool Fill(MaterialState ms, int* a, Func<Texture, int> id)
        {
            if (ms == null || !ms.Textures.TryGetValue(maskId, out var mask) || mask == null) return false;
            var f = (float*)a;
            a[0] = id(mask);
            a[1] = ms.Textures.TryGetValue(noiseId, out var noise) && noise != null ? id(noise) : -1;
            a[2] = -1;
            var p = f + 3;
            for (int i = 0; i < 28; i++) p[i] = 0f;
            var st = ms.TexST.TryGetValue(maskId, out var s) ? s : new Vector4(1f, 1f, 0f, 0f);
            p[0] = st.x; p[1] = st.y; p[2] = st.z; p[3] = st.w;
            var n = V(ms, offsetId, new Vector4(1f, 1f, 0f, 0f)); var way = V(ms, scrollId, default);
            float t = Clock.Time - Clock.TimeSinceLevelLoadBase;
            // (the noise repeats: only the part of a whole picture counts, and the sum keeps its precision)
            p[4] = n.x; p[5] = n.y; p[6] = n.z + t * way.x; p[7] = n.w + t * way.y;
            p[6] -= MathF.Floor(p[6]); p[7] -= MathF.Floor(p[7]);
            p[8] = noise != null ? F(ms, influenceId, 0f) : 0f; p[9] = Math.Max(1e-3f, F(ms, rangeId, 1f)); p[10] = F(ms, cutoffId, 0f);
            p[11] = 2f - Math.Clamp(ShaderProps.Globals.Floats.TryGetValue(exposureId, out var e) ? e : 0f, 0f, 1f);
            var c = V(ms, colorId, Vector4.one); p[12] = c.x; p[13] = c.y; p[14] = c.z; p[15] = c.w;
            c = V(ms, innerId, default); p[16] = c.x; p[17] = c.y; p[18] = c.z; p[19] = c.w;
            // how the source is scaled (UnityEngine.Rendering.BlendMode): One, by its own colour, else by its alpha
            int src = (int)F(ms, srcId, 5f);
            p[20] = src == 1 ? 1f : 0f; p[21] = src == 3 ? 1f : 0f;
            p[22] = (int)F(ms, dstId, 10f) == 1 ? 0f : 1f;   // onto One: nothing behind it goes
            p[23] = ms.Keywords.Contains("_USEMASKALPHA") ? 1f : 0f;
            p[24] = -2f;   // trail.frag
            p[25] = F(ms, testId, 4f) == 8f ? 1f : 0f;   // drawn over whatever is nearer
            f[31] = f[32] = f[33] = f[34] = 1f;
            a[35] = 2;     // the vertices' colours as they are
            return true;
        }
    }
}
