using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// What Cult of the Lamb's scene shaders do to a texel beside tinting it, read from their programs: the room's light,
    /// the fade of things near the ground into the woods' colour and of far things into fog, the dithered fade of scenery
    /// between the camera and the player, the cut by alpha (at _Cutoff, or against a 4x4 Bayer pattern). Worked out once a
    /// material (again when it changes) as the 32 values the console's scene program takes (u360_scene.vert, slots 52 on
    /// of a draw); what a view shares (the light, the fog, the player's place) goes with it (ConsoleHost3D.Env).
    /// </summary>
    public sealed class SceneLook
    {
        public const int Size = 32;
        /// <summary>A draw's flags (u360_draw3d.inc): drawn by the scene program; its long form (any fade).</summary>
        public const int Scene = 131072, Long = 262144;
        public readonly float[] V = new float[Size];
        /// <summary>The draw's flags: Scene, Long, 4 blended, 512 blended and writing depth, 16384 opaque without.</summary>
        public int Flags;
        public bool Lit, Opaque;

        // A letter a feature, by shader:
        //   L lit; normals: M the mesh's turned round ((0,0,-1) with _IGNORESPRITEFACING), S (0,-.5,-.5), K (0,0,-1) and
        //     its light without the others' factor of 1.5
        //   W woods by _FADEINTOWOODS_ON, w by _USEITEMSINWOODSCOLOR_ON, X by _USEITEMINWOODSCOLOR_ON
        //   F fog by _FADEINTOFOG_ON, f by _FADEINTOWOODS_ON
        //   O the woods' colour from _FadeInWoodsColorOverride unless _USEFADEINWOODSCOLOR
        //   D, R the two shapes of the fade round the player; C and near the camera; G only while _GlobablOcclusionEnabled;
        //   U only with _USEOCCLUSION, V only with _USEDITHERFADE_
        //   T cut at _Cutoff
        static readonly Dictionary<string, string> traits = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["UberShader"] = "LMWFT", ["UberShader-NoDepth"] = "LMWFT", ["UberShader-NoDepth-WindMap"] = "LMWFT", ["UberShader_WindMap"] = "LMWFT",
            ["UberShader//InWater"] = "LMWFT", ["UberShader_AlphaBlend"] = "LMWFT", ["UberShader_VertexLit_RotReveal"] = "LMWFT", ["HighlightObject"] = "LMWFT",
            ["UberShader_NoShadow"] = "LMWT",
            ["UberShader_DitherBlend"] = "LMWFTD", ["UberShader_DitherBlend_DitherShadowFade"] = "LMWFDC",
            ["UberShader_DitherBlend_DitherShadowFade_Wobble"] = "LMWFRCG", ["UberShader_RadialOcclusion"] = "LMWFTRCG",
            ["Custom/UberShader-3D"] = "LMWFRCG", ["Custom/UberShaderHouse-3D"] = "LMWFRCG",
            ["Skeleton_ASE_v1_SoftAlphaTest"] = "LSWOT", ["Skeleton_ASE_v1_SoftAlphaTest_Ghost"] = "LSWOT", ["Skeleton_ASE_v1_SoftAlphaTest_Sparkle"] = "LST",
            ["Skeleton_ASE_v1_SoftAlphaTest_RadialOcclusion"] = "LMWFRCG", ["Skeleton_FX_Depth"] = "LMWF",
            ["Skeleton_ASE_v1_SoftAlphaTest_Reflection"] = "WFOT", ["Skeleton_ASE_v1_Stencil"] = "WOT",
            ["FleshRockSprite"] = "LSWOT", ["NeonGlow"] = "LSWOT",
            ["Spriteshape"] = "LKwT", ["Spriteshape-Masked"] = "LKT", ["Spriteshape_DepthWrite"] = "LKT", ["GrungeDirty"] = "LKT", ["Path"] = "LK", ["PathTileSet_Water"] = "LKT",
            ["FX_SpaceGoop"] = "WFOT", ["Watercolor_Sprite_Stencil"] = "WFOT", ["Rope"] = "WT", ["DoodleUV"] = "X", ["DoodleUVAnimless"] = "X",
            ["COTL/Sprites_Lit_FlagDeformer"] = "WfTRCGU", ["Shadero Customs/Resource"] = "DCGV",
        };
        static readonly Dictionary<Shader, string> byShader = new Dictionary<Shader, string>(ReferenceEqualityComparer.Instance as IEqualityComparer<Shader>);

        static readonly int cutoffId = ShaderProps.Id("_Cutoff"), thresholdId = ShaderProps.Id("_DepthThreshold"), smoothnessId = ShaderProps.Id("_DepthSmoothness"),
            cameraFadeId = ShaderProps.Id("_CameraFadeDistance"), radialId = ShaderProps.Id("_RadialDistanceOffset"), overrideId = ShaderProps.Id("_FadeInWoodsColorOverride"),
            desaturationId = ShaderProps.Id("_Desaturation"), colorId = ShaderProps.Id("_Color");

        /// <summary>U360_LOOK=0: the scene without them (to compare).</summary>
        public static readonly bool Off = Environment.GetEnvironmentVariable("U360_LOOK") == "0";

        /// <summary>The material's look; null: its shader has none (or isn't read yet).</summary>
        public static SceneLook Of(MaterialState ms)
        {
            if (ms == null || Off) return null;
            var sh = ms.Shader;
            if (sh == null) return null;
            if (ms.LookVersion == ms.Version && ms.LookProps == ms.Props) return ms.Look;
            if (!byShader.TryGetValue(sh, out var t))
            {
                traits.TryGetValue(Objects.Of(sh)?.Name ?? "", out t);
                byShader[sh] = t;
            }
            ms.LookVersion = ms.Version; ms.LookProps = ms.Props;
            if (t == null) return ms.Look = null;
            var l = ms.Look ?? new SceneLook();
            return ms.Look = l.Make(ms, t) ? l : null;
        }

        static float F(MaterialState ms, int id, float def) => ms.Floats.TryGetValue(id, out float v) ? v : def;

        bool Make(MaterialState ms, string t)
        {
            var facts = ShaderFacts.Of(ms.Shader);
            int src = facts != null ? facts.SrcBlend(ms) : 1, dst = facts != null ? facts.DstBlend(ms) : 0;
            if (src < 0 || dst < 0) { src = 1; dst = 0; }   // the property's default
            Opaque = src == 1 && dst == 0;
            if (!Opaque && dst != 10) return false;         // adding, multiplying: as before
            bool writes = facts == null || facts.ZWrite(ms) != 0;
            var k = ms.Keywords;
            bool Has(char c) => t.IndexOf(c) >= 0;
            Array.Clear(V);
            Lit = Has('L');
            V[0] = Lit ? 1f : 0f;
            V[1] = Has('K') ? 1f : 1.5f;
            V[2] = Opaque || src == 1 ? 1f : 0f;            // the colour as it is, else times its alpha
            V[3] = Has('T') ? F(ms, cutoffId, 0.5f) : 0f;
            if (Has('K') || (Has('M') && k.Contains("_IGNORESPRITEFACING"))) { V[6] = -1f; V[7] = 1f; }
            else if (Has('S')) { V[5] = V[6] = -0.70710678f; V[7] = 1f; }
            bool into = k.Contains("_FADEINTOWOODS_ON");
            bool woods = (Has('W') && into) || (Has('w') && k.Contains("_USEITEMSINWOODSCOLOR_ON")) || (Has('X') && k.Contains("_USEITEMINWOODSCOLOR_ON"));
            bool fog = (Has('F') && k.Contains("_FADEINTOFOG_ON")) || (Has('f') && into);
            bool ground = k.Contains("_CLIPBELOWGROUND") && (Has('M') || Has('S') || Has('O'));
            float desaturate = F(ms, desaturationId, 0f);
            V[12] = woods ? 1f : 0f; V[13] = fog ? 1f : 0f; V[14] = ground ? 1f : 0f; V[15] = desaturate;
            if (Has('O') && !k.Contains("_USEFADEINWOODSCOLOR") && ms.Vectors.TryGetValue(overrideId, out var ov)) { V[16] = ov.x; V[17] = ov.y; V[18] = ov.z; V[19] = 1f; }
            bool d = Has('D'), r = Has('R');
            bool dither = (d || r) && (!Has('U') || k.Contains("_USEOCCLUSION")) && (!Has('V') || k.Contains("_USEDITHERFADE_"));
            if (dither)
            {
                V[20] = 1f; V[21] = r ? 1f : 0f;
                V[22] = F(ms, thresholdId, 0.3f); V[23] = Math.Max(0.01f, F(ms, smoothnessId, 0.2f));
                float cf = Has('C') ? F(ms, cameraFadeId, 5f) : 0f;
                V[24] = cf > 1e-3f ? 1f / cf : 0f;
                V[25] = F(ms, radialId, 0.5f);
                V[26] = Has('G') ? 1f : 0f;
                V[27] = d ? 1f : 0f;
            }
            Flags = Scene | (woods || fog || ground || dither || desaturate > 0f ? Long : 0) | (Opaque ? (writes ? 0 : 16384) : writes ? 4 | 512 : 4);
            return true;
        }

        /// <summary>A sprite's tint beside its renderer's: the material's _Color, which these shaders multiply in (a block's over it).</summary>
        public static Color Tint(MaterialState ms, MaterialState block)
        {
            if (block != null && block.Vectors.TryGetValue(colorId, out var b)) return (Color)b;
            return ms != null && ms.Vectors.TryGetValue(colorId, out var c) ? (Color)c : Color.white;
        }

        // ---- what a view's draws share (ConsoleHost3D.Env) ----
        static readonly int woodsId = ShaderProps.Id("_ItemInWoodsColor"), spreadId = ShaderProps.Id("_VerticalFog_GradientSpread"), zOffId = ShaderProps.Id("_VerticalFog_ZOffset"),
            fogDistId = ShaderProps.Id("_GlobalFogDist"), playerId = ShaderProps.Id("_PlayerPosition"), ditherId = ShaderProps.Id("_GlobalDitherIntensity"),
            occlusionId = ShaderProps.Id("_GlobablOcclusionEnabled"), hId = ShaderProps.Id("_GlobalHCol"), sId = ShaderProps.Id("_GlobalSCol");
        static float G(int id, float def) => ShaderProps.Globals.Floats.TryGetValue(id, out float v) ? v : def;
        static Vector4 Gv(int id, Vector4 def) => ShaderProps.Globals.Vectors.TryGetValue(id, out var v) ? v : def;

        /// <summary>The light on a surface facing the camera (the characters' normal), for draws that carry none (particles).</summary>
        public static Color Facing = Color.white;

        /// <summary>
        /// 32 values: the woods' colour, 1 / the height fade's spread | its offset, the two waves' phases, the fog's start |
        /// 1 / the fog's range, whether the fade round the player is off, its strength, 1 / the width in pixels | the
        /// player's place | the player on the screen in widths (rows as the target has them) | the light's constant part |
        /// its part by the angle | its direction.
        /// </summary>
        public static unsafe void Env(Scene3D.View v, float* e, bool rowsFromTop)
        {
            var woods = Gv(woodsId, new Vector4(0f, 0f, 0f, 1f));
            float spread = G(spreadId, 1f);
            e[0] = woods.x; e[1] = woods.y; e[2] = woods.z; e[3] = 1f / Math.Max(1e-3f, spread);
            double t = Clock.Time;
            e[4] = G(zOffId, 0f); e[5] = (float)Turn(t * 1.5); e[6] = (float)Turn(t);
            var fd = Gv(fogDistId, new Vector4(5f, 15f, 0f, 0f));
            e[7] = fd.x; e[8] = 1f / Math.Max(1e-3f, fd.y - fd.x);
            e[9] = G(occlusionId, 0f) > 0.5f ? 0f : 1f; e[10] = G(ditherId, 1f);
            float w = Math.Max(1f, v.Pixel.width), h = Math.Max(1f, v.Pixel.height);
            e[11] = 1f / w;
            var p = Gv(playerId, default);
            e[12] = p.x; e[13] = p.y; e[14] = p.z; e[15] = 0f;
            var c = v.VP * new Vector4(p.x, p.y, p.z, 1f);
            float iw = Math.Abs(c.w) > 1e-6f ? 1f / c.w : 0f;
            float px = (c.x * iw * 0.5f + 0.5f) * w + v.Pixel.x, py = (c.y * iw * 0.5f + 0.5f) * h + v.Pixel.y;
            float th = v.Target != null ? v.Target.height : Icalls.ScreenHeight;
            e[16] = px / w; e[17] = (rowsFromTop ? th - py : py) / w; e[18] = e[19] = 0f;
            // the directional light Unity makes the main one: the brightest
            NLight sun = null; float best = 0f;
            foreach (var l in v.Lights)
            {
                if (l.Type != LightType.Directional) continue;
                float b = l.Intensity * (l.Color.r * 0.3f + l.Color.g * 0.59f + l.Color.b * 0.11f);
                if (sun == null || b > best) { sun = l; best = b; }
            }
            Vector3 dir = new Vector3(0f, 0f, -1f), lc = default;
            if (sun != null)
            {
                dir = -(sun.GameObject.Transform.Rotation * Vector3.forward);
                lc = new Vector3(sun.Color.r, sun.Color.g, sun.Color.b) * sun.Intensity;
            }
            var amb = Scene3D.Ambient;
            Vector4 hc = Gv(hId, Vector4.one), sc = Gv(sId, default);
            for (int i = 0; i < 3; i++)
            {
                float lo = hc[i] + (sc[i] - hc[i]) * sc.w;
                e[20 + i] = lc[i] * lo + 2f * amb[i];
                e[24 + i] = lc[i] * (hc[i] - lo);
                e[28 + i] = dir[i];
            }
            e[23] = e[27] = e[31] = 0f;
            float k = Math.Max(0f, 0.5f + 0.5f * -0.70710678f * (dir.y + dir.z)) * 1.5f;
            Facing = new Color(e[20] + e[24] * k, e[21] + e[25] * k, e[22] + e[26] * k, 1f);
        }

        static double Turn(double radians) { double x = radians / (2.0 * Math.PI); return x - Math.Floor(x); }
    }
}
