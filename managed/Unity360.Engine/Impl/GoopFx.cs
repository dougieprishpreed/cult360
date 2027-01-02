using System;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Cult of the Lamb's Watercolor/Watercolor-Sprite (the goop under the title's Lamb, over the dungeons' doors): the values
    /// console/xsdk/shaders/goop.frag takes, in the particle shader's slots (ParticleFx.Slots). Drawn as a plain sprite it
    /// showed the picture it stands on, a headstone.
    /// </summary>
    public static unsafe class GoopFx
    {
        static readonly int mainTexId = ShaderProps.Id("_MainTex"), cloudsId = ShaderProps.Id("_Texture0"), rampId = ShaderProps.Id("_Texture1"),
            tilingId = ShaderProps.Id("_TilingUV"), directionId = ShaderProps.Id("_MovementDirection"), speedId = ShaderProps.Id("_MovementSpeed"),
            densityId = ShaderProps.Id("_CloudDensity"), subtractId = ShaderProps.Id("_BlotchSubtract"), multiplyId = ShaderProps.Id("_BlotchMultiply"),
            posXId = ShaderProps.Id("_PosX"), posYId = ShaderProps.Id("_PosY"), rotationId = ShaderProps.Id("_Rotation"), tintId = ShaderProps.Id("_TintCOlor"),
            mostId = ShaderProps.Id("_MaxAlpha"), maskId = ShaderProps.Id("_MaskMainTex"), fadeId = ShaderProps.Id("_PlayerDistanceFade"),
            clampId = ShaderProps.Id("_PlayerDistanceClamp"), playerId = ShaderProps.Id("_PlayerPosition"), globalUnscaledId = ShaderProps.Id("_GlobalTimeUnscaled");

        static float F(MaterialState ms, int id, float def) => ms.Floats.TryGetValue(id, out float v) ? v : def;
        static Vector4 V(MaterialState ms, int id, Vector4 def) => ms.Vectors.TryGetValue(id, out var v) ? v : def;

        public static bool Is(Shader sh) => sh != null && Objects.Of(sh)?.Name == "Watercolor/Watercolor-Sprite";

        /// <summary>The material's values into a; at: where the draw stands (the fade by the player's distance is the whole
        /// draw's here, the program's a pixel's). False: no material.</summary>
        public static bool Fill(MaterialState ms, int* a, Func<Texture, int> id, Vector3 at)
        {
            if (ms == null) return false;
            var f = (float*)a;
            a[0] = ms.Textures.TryGetValue(rampId, out var ramp) && ramp != null ? id(ramp) : -1;
            a[1] = ms.Textures.TryGetValue(cloudsId, out var clouds) && clouds != null ? id(clouds) : -1;
            a[2] = -1;
            var p = f + 3;
            for (int i = 0; i < 28; i++) p[i] = 0f;
            float t = (ShaderProps.Globals.Floats.TryGetValue(globalUnscaledId, out var g) ? g : Clock.UnscaledTime) * F(ms, speedId, 1f);
            var tiling = V(ms, tilingId, Vector4.one); var way = V(ms, directionId, default);
            p[0] = tiling.x; p[1] = tiling.y; p[2] = t * way.x; p[3] = t * way.y;
            p[4] = F(ms, densityId, 1f); p[5] = F(ms, subtractId, 0f); p[6] = F(ms, multiplyId, 1f);
            var player = ShaderProps.Globals.Vectors.TryGetValue(playerId, out var pp) ? pp : default;
            float far = MathF.Sqrt((at.x - player.x) * (at.x - player.x) + (at.y - player.y) * (at.y - player.y) + (at.z - player.z) * (at.z - player.z) + player.w * player.w);
            p[7] = Math.Min(Math.Max(F(ms, fadeId, 1f) / Math.Max(1e-3f, far), F(ms, clampId, 0f)), 1f);
            float turn = F(ms, rotationId, 0f) * (MathF.PI / 180f);
            p[8] = F(ms, posXId, 0f); p[9] = F(ms, posYId, 0f); p[10] = MathF.Cos(turn); p[11] = MathF.Sin(turn);
            var tint = V(ms, tintId, default);
            p[12] = tint.x; p[13] = tint.y; p[14] = tint.z; p[15] = F(ms, mostId, 1f);
            var st = ms.TexST.TryGetValue(mainTexId, out var s) ? s : new Vector4(1f, 1f, 0f, 0f);
            p[16] = st.x; p[17] = st.y; p[18] = st.z; p[19] = st.w;
            p[20] = F(ms, maskId, 0f) != 0f ? 1f : 0f;
            p[24] = -1f;   // goop.frag, not particle.frag
            f[31] = f[32] = f[33] = f[34] = 1f;
            a[35] = 2;     // the vertices' colours as they are
            return true;
        }
    }
}
