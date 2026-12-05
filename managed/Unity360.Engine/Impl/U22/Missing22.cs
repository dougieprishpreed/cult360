using System;
using UnityEngine;

namespace Unity360.Engine
{
    // Unity 2022.3 engine methods Cult of the Lamb reaches that had no glue (their generated stubs answered default):
    // each answer here is the one Unity's player gives.
    public static unsafe partial class Icalls
    {
        /// <summary>SplashScreen.isFinished: the port shows no Unity splash, so it has always finished. Unify's
        /// engagement screen ("press any button", EngagementManager.Update) waits for it: false kept the main menu from
        /// ever taking input.</summary>
        public static bool UnityEngine_Rendering_SplashScreen__get_isFinished() => true;

        /// <summary>ScalableBufferManager's scale factors: no dynamic resolution, so 1 (0 scaled any size the game
        /// works out from them to nothing).</summary>
        public static float UnityEngine_ScalableBufferManager__get_widthScaleFactor() => 1f;

        public static float UnityEngine_ScalableBufferManager__get_heightScaleFactor() => 1f;

        /// <summary>CanvasRenderer.GetInheritedAlpha: the alpha of the CanvasGroups above it (what the engine draws it
        /// with), 1 without any.</summary>
        public static float UnityEngine_CanvasRenderer__GetInheritedAlpha(CanvasRenderer self) => CR(self)?.InheritedAlpha ?? 1f;

        /// <summary>GeometryUtility.CalculateFrustumPlanes: the six planes of a world-to-clip matrix in Unity's order
        /// (left, right, bottom, top, near, far), normals pointing inward and normalized (Gribb-Hartmann, as Unity's
        /// ExtractProjectionPlanes).</summary>
        public static void UnityEngine_GeometryUtility__Internal_ExtractPlanes_Injected(Plane[] planes, ref Matrix4x4 m)
        {
            SetPlane(planes, 0, m.m30 + m.m00, m.m31 + m.m01, m.m32 + m.m02, m.m33 + m.m03);
            SetPlane(planes, 1, m.m30 - m.m00, m.m31 - m.m01, m.m32 - m.m02, m.m33 - m.m03);
            SetPlane(planes, 2, m.m30 + m.m10, m.m31 + m.m11, m.m32 + m.m12, m.m33 + m.m13);
            SetPlane(planes, 3, m.m30 - m.m10, m.m31 - m.m11, m.m32 - m.m12, m.m33 - m.m13);
            SetPlane(planes, 4, m.m30 + m.m20, m.m31 + m.m21, m.m32 + m.m22, m.m33 + m.m23);
            SetPlane(planes, 5, m.m30 - m.m20, m.m31 - m.m21, m.m32 - m.m22, m.m33 - m.m23);
        }

        static void SetPlane(Plane[] planes, int i, float a, float b, float c, float d)
        {
            float len = (float)Math.Sqrt(a * a + b * b + c * c);
            float inv = len > 0f ? 1f / len : 0f;
            var p = new Plane();
            p.normal = new Vector3(a * inv, b * inv, c * inv);
            p.distance = d * inv;
            planes[i] = p;
        }

        /// <summary>GeometryUtility.TestPlanesAABB: false when the box lies wholly behind any plane (its nearest corner
        /// to the plane's front still behind it), else true, as Unity's IntersectAABBFrustumFull. The game culls Spine
        /// skeletons and effects with it: the stub's false made everything count as off screen.</summary>
        public static bool UnityEngine_GeometryUtility__TestPlanesAABB_Injected(Plane[] planes, ref Bounds bounds)
        {
            Vector3 c = bounds.center, e = bounds.extents;
            for (int i = 0; i < planes.Length; i++)
            {
                var n = planes[i].normal;
                float dist = n.x * c.x + n.y * c.y + n.z * c.z + planes[i].distance;
                float radius = e.x * Math.Abs(n.x) + e.y * Math.Abs(n.y) + e.z * Math.Abs(n.z);
                if (dist + radius < 0f) return false;
            }
            return true;
        }
    }
}
