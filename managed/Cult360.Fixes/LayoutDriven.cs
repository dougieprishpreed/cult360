using UnityEngine;

namespace Cult360.Fixes
{
    /// <summary>
    /// UGUI's layouts tell DrivenRectTransformTracker which rects they set; its methods are empty in Unity's player, whose
    /// animation has the layout run again after writing such a rect. The engine is told instead and keeps animations off
    /// those values (NRectTransform.Drive): the pause menu's column went to the screen's corner while the menu was open.
    /// </summary>
    public static class LayoutDriven
    {
        [Replaces("UnityEngine.DrivenRectTransformTracker", "Add")]
        public static void Add(ref DrivenRectTransformTracker self, Object driver, RectTransform rectTransform, DrivenTransformProperties drivenProperties) =>
            Unity360.Engine.NRectTransform.Drive(driver, rectTransform, drivenProperties);
    }
}
