using System;
using System.Diagnostics;
using MMTools;
using UnityEngine;
using UnityEngine.UI;

namespace Cult360.Fixes
{
    /// <summary>
    /// The loading icon turned by the clock. LoadingIcon.Update turns its two images by 2 and 4 degrees a frame, at 60
    /// frames a second on a PC: 120 and 240 degrees a second. A console's load draws few frames, seconds apart at its
    /// worst, and the ring stood still with them. The host now draws the loading screen on a thread of its own at the
    /// display's rate (console/u360_shot.h); for its ring and the game's to be one, both are where the clock has them.
    /// </summary>
    public static class LoadingClock
    {
        /// <summary>Degrees a second: LoadingIcon's -2 and +4 a frame at 60 a second.</summary>
        public const float IconRate = -120f, Icon2Rate = 240f;
        /// <summary>The clock (Stopwatch) when the icon's images were last set.</summary>
        public static long SetAt;

        [Replaces("LoadingIcon", "Update")]
        public static void Update(LoadingIcon self)
        {
            SetAt = Stopwatch.GetTimestamp();
            double s = SetAt / (double)Stopwatch.Frequency;   // (its own Rotation, Rotation2 and Timer: read nowhere else)
            self.Icon.rectTransform.eulerAngles = new Vector3(0f, 0f, (float)(s * IconRate % 360.0));
            self.Icon2.rectTransform.eulerAngles = new Vector3(0f, 0f, (float)(s * Icon2Rate % 360.0));
        }

        /// <summary>FadeOutRoutine waits 0.1 s with its black still whole, then fades: the engine's moment for a collection
        /// that would stop the game in its first seconds (AssetUnload.CoverLifting).</summary>
        [IlEdit("MMTools.MMTransition", "FadeOutRoutine", "ldc.r4; newobj *WaitForSecondsRealtime::.ctor", At = 1, Kind = "InsertBefore")]
        public static float CoverLifts(float wait)
        {
            Unity360.Engine.AssetUnload.CoverLifting = true;
            return wait;
        }

        /// <summary>
        /// The game's loading screen as it stands: its black image, whole, with the icon on it. False when it isn't up, or
        /// fading, or shows no icon (a room change's plain black).
        /// </summary>
        public static bool Shown(out Graphic cover, out Transform icon, out Transform icon2)
        {
            cover = null; icon = icon2 = null;
            var t = MMTransition.Instance;
            if (!MMTransition.IsPlaying || t == null || t.loadingIcon == null || !t.loadingIcon.isActiveAndEnabled) return false;
            foreach (var i in t.Images)
                if (i?.Image != null && i.Image.isActiveAndEnabled && i.Image.sprite == null && i.Image.color.a >= 0.999f) { cover = i.Image; break; }
            if (cover == null) return false;
            icon = t.loadingIcon.Icon != null ? t.loadingIcon.Icon.transform : null;
            icon2 = t.loadingIcon.Icon2 != null ? t.loadingIcon.Icon2.transform : null;
            return true;
        }
    }
}
