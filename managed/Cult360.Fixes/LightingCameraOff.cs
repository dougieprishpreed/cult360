using System;
using System.Reflection;
using UnityEngine;

namespace Cult360.Fixes
{
    /// <summary>
    /// The lighting mask's camera (the main camera's first child) draws the lighting decals into a texture the colour grade
    /// reads. StencilLighting_MaskEffect.OnRenderImage switches it off as a camera of its own and renders it by hand; with
    /// post effects not run here that never happened, and it drew over the screen (Game Biome Intro's white discs, console
    /// run 15). Off from the effect's Start.
    /// </summary>
    public static class LightingCameraOff
    {
        static Action<StencilLighting_MaskEffect> original;

        [Replaces("StencilLighting_MaskEffect", "Start", KeepOriginal = true)]
        public static void Start(StencilLighting_MaskEffect self)
        {
            original ??= (Action<StencilLighting_MaskEffect>)Delegate.CreateDelegate(typeof(Action<StencilLighting_MaskEffect>),
                typeof(StencilLighting_MaskEffect).GetMethod("Start__u360_original", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null));
            original(self);
            var main = Camera.main;
            if (main == null || main.transform.childCount == 0) return;
            var lighting = main.transform.GetChild(0).GetComponent<Camera>();
            if (lighting != null) lighting.enabled = false;
        }
    }
}
