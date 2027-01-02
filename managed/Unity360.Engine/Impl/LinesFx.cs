using System;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Cult of the Lamb's UI/UI_WorldPosTexture_Lines (the recommended controller's eye, upgrade lines): the values
    /// console/xsdk/shaders/uilines.frag takes, as the game's own program reads them from the material.
    /// </summary>
    public static unsafe class LinesFx
    {
        static readonly int noiseId = ShaderProps.Id("_Noise"), linesId = ShaderProps.Id("_Texture0"), maskId = ShaderProps.Id("_Texture1"),
            noiseSpeedId = ShaderProps.Id("_NoiseSpeed"), noiseScaleId = ShaderProps.Id("_NosieScale"), scaleId = ShaderProps.Id("_Scale"),
            sizeId = ShaderProps.Id("_Size1"), speedId = ShaderProps.Id("_Speed1"), unscaledId = ShaderProps.Id("_DoodleUV_UseUnscaledTime"),
            globalUnscaledId = ShaderProps.Id("_GlobalTimeUnscaled");

        static float F(MaterialState ms, int id, float def) => ms.Floats.TryGetValue(id, out float v) ? v : def;

        /// <summary>The material's values into a (ParticleFx.Slots, its layout). False: no material.</summary>
        public static bool Fill(MaterialState ms, int* a, Func<Texture, int> id)
        {
            if (ms == null) return false;
            var f = (float*)a;
            for (int i = 0; i < 3; i++)
                a[i] = ms.Textures.TryGetValue(i == 0 ? noiseId : i == 1 ? linesId : maskId, out var t) && t != null ? id(t) : -1;
            float time = Clock.Time - Clock.TimeSinceLevelLoadBase;
            float doodle = F(ms, unscaledId, 0f) != 0f ? (ShaderProps.Globals.Floats.TryGetValue(globalUnscaledId, out var g) ? g : Clock.UnscaledTime) : time;
            var p = f + 3;
            for (int i = 0; i < 28; i++) p[i] = 0f;
            p[0] = 1f / Icalls.ScreenWidth; p[1] = 1f / Icalls.ScreenHeight;
            p[2] = time * F(ms, noiseSpeedId, 0.01f); p[3] = F(ms, noiseScaleId, 0.01f);
            p[4] = F(ms, scaleId, 7.5f) * 0.5f;
            float size = F(ms, sizeId, 3f);
            p[5] = size * 0.0005f; p[6] = size;
            p[7] = MathF.Floor(doodle * F(ms, speedId, 3f)) % 1024f;
            f[31] = f[32] = f[33] = f[34] = 1f;
            a[35] = 2;   // the vertices' colours as they are
            return true;
        }
    }
}
