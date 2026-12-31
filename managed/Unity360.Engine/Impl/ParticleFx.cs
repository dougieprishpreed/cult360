using System;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Cult of the Lamb's COTL/FX_ParticleMaster_A and COTL/FX_ParticleMaster_A_UI (161 materials: the loading ring, the
    /// DLC logo's glow, fire, bullets and trails): the values console/xsdk/shaders/particle.frag and particlepolar.frag
    /// take, worked out from the material as the game's own programs read it. Drawn as plain pictures their shapes' black
    /// showed as squares. Left out: displacement (28 materials; the console's four texture sets are taken), banding,
    /// the doodle wobble, soft particles and the depth fades.
    /// </summary>
    public static unsafe class ParticleFx
    {
        /// <summary>The slots Fill writes (u360_imports.c's fx_read): three textures, 28 values, a colour, the data mode.</summary>
        public const int Slots = 36;

        const int MulA = 1, SubA = 2, MulB = 4, SubB = 8, PolarA = 16, PolarB = 32, Unscaled = 64, VColor = 128, Custom = 256;

        static readonly int mainTexId = ShaderProps.Id("_MainTex"), gradientId = ShaderProps.Id("_GradientMap"), noiseAId = ShaderProps.Id("_NoiseA"),
            noiseBId = ShaderProps.Id("_NoiseB"), spreadId = ShaderProps.Id("_GradSpread"), offsetId = ShaderProps.Id("_GradOffset"),
            colorId = ShaderProps.Id("_Color"), infAId = ShaderProps.Id("_NoiseAInf"), infBId = ShaderProps.Id("_NoiseBInf"),
            polarId = ShaderProps.Id("_PolarTransfrom"), cutoffId = ShaderProps.Id("_Cutoff"), smoothId = ShaderProps.Id("_CutoffSmooth"),
            unscaledTimeId = ShaderProps.Id("_GlobalTimeUnscaled");

        /// <summary>The keywords as bits, read again when the material's Version (keyword changes) moves.</summary>
        static int FlagsOf(MaterialState ms)
        {
            if (ms.FxVersion == ms.Version) return ms.FxFlags;
            int f = 0;
            foreach (var k in ms.Keywords)
                f |= k switch
                {
                    "_OPNOISEA_MULTIPLY" => MulA, "_OPNOISEA_SUBTRACT" => SubA, "_OPNOISEB_MULTIPLY" => MulB, "_OPNOISEB_SUBTRACT" => SubB,
                    "POLAR_A" => PolarA, "POLAR_B" => PolarB, "UNSCALED_TIME" => Unscaled, "_DATA_VCOLOR" => VColor, "_DATA_CUSTOM" => Custom, _ => 0,
                };
            ms.FxFlags = f; ms.FxVersion = ms.Version;
            return f;
        }

        static float F(MaterialState ms, int id, float def) => ms.Floats.TryGetValue(id, out float v) ? v : def;
        static Vector4 ST(MaterialState ms, int id) => ms.TexST.TryGetValue(id, out var v) ? v : new Vector4(1f, 1f, 0f, 0f);
        static float Frac(float x) => x - MathF.Floor(x);
        static float Frac(double x) => (float)(x - Math.Floor(x));

        /// <summary>
        /// At 0 or more: the noises stand where the wall clock has them at this many seconds, not the game's (the loading
        /// screen's items, which the host moves on between the game's frames: ConsoleHost.LoadingMotion).
        /// </summary>
        public static double ClockSeconds = -1.0;

        /// <summary>How far the material's two noises scroll a second (x and y of A, then of B).</summary>
        public static Vector4 Scroll(MaterialState ms)
        {
            var na = ST(ms, noiseAId); var nb = ST(ms, noiseBId);
            return new Vector4(na.z, na.w, nb.z, nb.w);
        }

        /// <summary>
        /// The material's values into a (Slots); the draw's own colour goes with its vertices. id: a texture's number on
        /// the host. False: no material.
        /// </summary>
        public static bool Fill(MaterialState ms, int* a, Func<Texture, int> id)
        {
            if (ms == null) return false;
            var f = (float*)a;
            int k = FlagsOf(ms);
            for (int i = 0; i < 3; i++)
            {
                int prop = i == 0 ? gradientId : i == 1 ? noiseAId : noiseBId;
                bool used = i == 0 || (i == 1 ? (k & (MulA | SubA)) != 0 : (k & (MulB | SubB)) != 0);
                a[i] = used && ms.Textures.TryGetValue(prop, out var t) && t != null ? id(t) : -1;   // none: white, as the shader's defaults
            }
            float time = 0f;
            if (ClockSeconds >= 0.0) { }   // below
            else time = (k & Unscaled) != 0 ? (ShaderProps.Globals.Floats.TryGetValue(unscaledTimeId, out var g) ? g : Clock.UnscaledTime)
                : Clock.Time - Clock.TimeSinceLevelLoadBase;   // _Time.y
            var p = f + 3;
            var m = ST(ms, mainTexId); var na = ST(ms, noiseAId); var nb = ST(ms, noiseBId);
            p[0] = m.x; p[1] = m.y; p[2] = m.z; p[3] = m.w;
            p[4] = na.x; p[5] = na.y; p[6] = Frac(na.z * time); p[7] = Frac(na.w * time);   // a noise's offset is its speed
            p[8] = nb.x; p[9] = nb.y; p[10] = Frac(nb.z * time); p[11] = Frac(nb.w * time);
            if (ClockSeconds >= 0.0) { p[6] = Frac(na.z * ClockSeconds); p[7] = Frac(na.w * ClockSeconds); p[10] = Frac(nb.z * ClockSeconds); p[11] = Frac(nb.w * ClockSeconds); }
            var pt = ms.Vectors.TryGetValue(polarId, out var pv) ? pv : new Vector4(0.5f, 0.5f, 1f, 1f);
            p[12] = pt.x; p[13] = pt.y; p[14] = 2f * pt.z; p[15] = 0.159236f * MathF.Truncate(pt.w);
            p[16] = F(ms, cutoffId, 0.1f); p[17] = F(ms, smoothId, 0.1f); p[18] = F(ms, spreadId, 1f); p[19] = F(ms, offsetId, 0f);
            float ia = F(ms, infAId, 1f), ib = F(ms, infBId, 1f);
            // above 0 multiplied, below subtracted (particle.frag doubles the noises for both)
            p[20] = (k & MulA) != 0 ? ia : (k & SubA) != 0 ? -ia : 0f;
            p[21] = (k & MulB) != 0 ? ib : (k & SubB) != 0 ? -ib : 0f;
            var c = ms.Vectors.TryGetValue(colorId, out var cv) ? cv : new Vector4(1f, 1f, 1f, 1f);
            float hdr = Math.Max(1f, Math.Max(c.x, Math.Max(c.y, c.z)));   // above 1: what the colour bytes can't hold
            p[22] = hdr; p[23] = 0f;
            p[24] = (k & PolarA) != 0 ? 1f : 0f; p[25] = (k & PolarB) != 0 ? 1f : 0f;
            var sf = ShaderFacts.Of(ms.Shader);
            int src = sf != null ? sf.SrcBlend(ms) : 5, dst = sf != null ? sf.DstBlend(ms) : 10;
            p[26] = src == 1 ? 1f : 0f;      // One: the alpha doesn't scale the colour
            p[27] = dst == 1 ? 0f : 1f;      // onto One: adds
            f[31] = c.x / hdr; f[32] = c.y / hdr; f[33] = c.z / hdr; f[34] = Mathf.Clamp01(c.w);
            a[35] = (k & VColor) != 0 ? 1 : (k & Custom) != 0 ? 2 : 0;
            return true;
        }

        /// <summary>A draw's colour without the material's _Color, which Fill hands over on its own.</summary>
        public static Color Without(MaterialState ms, Color d)
        {
            if (ms == null || !ms.Vectors.TryGetValue(colorId, out var c)) return d;
            static float D(float a, float b) => b > 1e-4f ? Mathf.Clamp01(a / b) : 1f;
            return new Color(D(d.r, c.x), D(d.g, c.y), D(d.b, c.z), D(d.a, c.w));
        }

        /// <summary>The material writes depth (its _ZWrite).</summary>
        public static bool WritesDepth(MaterialState ms) => ms != null && ShaderFacts.Of(ms.Shader)?.ZWrite(ms) == 1;
    }
}
