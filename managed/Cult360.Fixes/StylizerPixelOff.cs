using System;
using System.Reflection;
using Beffio.Dithering;
using UnityEngine;

namespace Cult360.Fixes
{
    /// <summary>
    /// The dithering Stylizer on the main camera, with Pixelate off (the game's setting), builds its pixelation rig every
    /// frame and throws it away in the same Update: SetUpPixelator looks up "Pixelator" with GameObject.Find, makes a new
    /// GameObject with a Camera and a quad primitive (its collider destroyed), sizes the quad, and Update's end disables
    /// that camera and destroys the GameObject. Nothing of it is ever drawn. On the console that churn was the menu's
    /// biggest cost (host sample, build 43 code): the Find missed and scanned all ~48k objects, each new renderer and
    /// reparent made every animator re-walk its renderers (26% of the frame) and every active-in-hierarchy cache
    /// start over, and each destroy had the next frame clean the 48k-entry object list.
    /// Kept here, with Pixelate off: what the frame leaves behind (the camera found, no Pixelator, the camera drawing
    /// to the screen). With Pixelate on, the game's own Update runs.
    /// U360_STYLIZER_ORIGINAL=1: the game's own Update always.
    /// </summary>
    public static class StylizerPixelOff
    {
        static readonly bool originalAlways = Environment.GetEnvironmentVariable("U360_STYLIZER_ORIGINAL") == "1";
        static Action<Stylizer> original;
        static bool logged;

        [Replaces("Beffio.Dithering.Stylizer", "Update", KeepOriginal = true)]
        public static void Update(Stylizer self)
        {
            if (self.Pixelate || originalAlways)
            {
                original ??= (Action<Stylizer>)Delegate.CreateDelegate(typeof(Action<Stylizer>),
                    typeof(Stylizer).GetMethod("Update__u360_original", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null));
                original(self);
                return;
            }
            if (!logged) { logged = true; Unity360.Engine.Log.Line("stylizer: pixelation off; its throwaway Pixelator camera and quad are no longer built each frame (U360_STYLIZER_ORIGINAL=1: built)"); }
            if (self.cam == null) self.cam = self.GetComponent<Camera>();
            // The rig Start's EnablePixel made (or a frame that pixelated left), gone as the game's Update ends.
            if (self.pixelator != null) UnityEngine.Object.DestroyImmediate(self.pixelator);
            if (self.cam != null && self.cam.targetTexture != null) self.cam.targetTexture = null;
        }
    }
}
