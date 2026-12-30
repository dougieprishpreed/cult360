using Unity360;

namespace Cult360.Fixes
{
    /// <summary>
    /// DeviceLightingManager lights gaming keyboards from the picture: while a video effect is on, each frame it makes a
    /// 210 x 70 texture, reads the screen into it and destroys it. There is no such keyboard here (and no read-back).
    /// </summary>
    public static class KeyboardLightingOff
    {
        [Replaces("DeviceLightingManager", "UpdateVideo")]
        public static void UpdateVideo(DeviceLightingManager self) { }
    }
}
