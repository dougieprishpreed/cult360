using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Unity 2022.3 engine methods Cult of the Lamb's scripts call that 2022 names apart from both older glues, so their
    /// generated stubs answered null or kept a value nothing read (found by the patcher's reach survey against the stubs):
    /// SpriteRenderer.sprite, Physics2D's *All queries, a grid's cells, Vector3.Slerp, Material.Lerp, Mesh.CombineMeshes, a
    /// collider's layer overrides, a particle system's stop action and its rate over distance.
    /// </summary>
    public static unsafe partial class Icalls
    {
        // ------------------------------------------------------------ sprites

        public static Sprite UnityEngine_SpriteRenderer__get_sprite(SpriteRenderer self) => L_UnityEngine_SpriteRenderer__GetSprite_INTERNAL(self);
        public static void UnityEngine_SpriteRenderer__set_sprite(SpriteRenderer self, Sprite value) => L_UnityEngine_SpriteRenderer__SetSprite_INTERNAL(self, value);

        public static Sprite UnityEngine_Sprite__CreateSprite_Injected(Texture2D texture, ref Rect rect, ref Vector2 pivot, float pixelsPerUnit, uint extrude, SpriteMeshType meshType, ref Vector4 border, bool generateFallbackPhysicsShape, SecondarySpriteTexture[] secondaryTexture)
            => L_UnityEngine_Sprite__INTERNAL_CALL_Create(texture, ref rect, ref pivot, pixelsPerUnit, extrude, meshType, ref border, generateFallbackPhysicsShape);

        // ------------------------------------------------------------ Renderer: its materials into the caller's array (GetMaterials, GetSharedMaterials)

        public static int UnityEngine_Renderer__GetMaterialCount(Renderer self) => Rend(self)?.Materials.Length ?? 0;
        public static void UnityEngine_Renderer__CopySharedMaterialArray(Renderer self, Material[] m) => Fill(m, L_UnityEngine_Renderer__GetSharedMaterialArray(self));
        public static void UnityEngine_Renderer__CopyMaterialArray(Renderer self, Material[] m) => Fill(m, L_UnityEngine_Renderer__GetMaterialArray(self));
        static void Fill(Material[] to, Material[] from) { if (to != null) Array.Copy(from, to, Math.Min(from.Length, to.Length)); }

        // ------------------------------------------------------------ Graphics.DrawMesh

        public static void UnityEngine_Graphics__Internal_DrawMesh_Injected(Mesh mesh, int submeshIndex, ref Matrix4x4 matrix, Material material, int layer, Camera camera, MaterialPropertyBlock properties,
            UnityEngine.Rendering.ShadowCastingMode castShadows, bool receiveShadows, Transform probeAnchor, UnityEngine.Rendering.LightProbeUsage lightProbeUsage, LightProbeProxyVolume lightProbeProxyVolume)
            => Scene3D.AskMesh(MeshData.Of(mesh), submeshIndex, in matrix, material, layer, Objects.Of(camera) as NCamera, BlockOf(properties));

        // ------------------------------------------------------------ Physics2D: every hit in an array (never null)

        public static RaycastHit2D[] UnityEngine_Physics2D__LinecastAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 start, ref Vector2 end, ref ContactFilter2D contactFilter)
            => Physics.Cast(start, Physics.PointShape, end - start, (end - start).magnitude, contactFilter).Hits();
        public static RaycastHit2D[] UnityEngine_Physics2D__RaycastAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter)
            => Physics.Cast(origin, Physics.PointShape, direction, distance, contactFilter).Hits();
        public static RaycastHit2D[] UnityEngine_Physics2D__CircleCastAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, float radius, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter)
            => Physics.Cast(origin, Physics.CircleShape(Vector2.zero, radius), direction, distance, contactFilter).Hits();
        public static RaycastHit2D[] UnityEngine_Physics2D__BoxCastAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter)
            => Physics.Cast(origin, Physics.BoxShape(size, angle), direction, distance, contactFilter).Hits();
        public static RaycastHit2D[] UnityEngine_Physics2D__CapsuleCastAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, CapsuleDirection2D capsuleDirection, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter)
            => Physics.Cast(origin, Physics.CapsuleShape(size, capsuleDirection, angle), direction, distance, contactFilter).Hits();
        /// <summary>A 3D ray through the 2D scene: what lies at its origin, as the engine's GetRayIntersection answers.</summary>
        public static RaycastHit2D[] UnityEngine_Physics2D__GetRayIntersectionAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector3 origin, ref Vector3 direction, float distance, int layerMask)
        {
            var f = new ContactFilter2D { useTriggers = Physics.QueriesHitTriggers, useLayerMask = true, layerMask = layerMask };
            return Physics.Cast(new Vector2(origin.x, origin.y), Physics.PointShape, Vector2.zero, 0, f).Hits();
        }
        public static Collider2D[] UnityEngine_Physics2D__OverlapPointAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref ContactFilter2D contactFilter)
            => Physics.OverlapShape(Physics.CircleShape(point, 0f), contactFilter).Colliders();
        public static Collider2D[] UnityEngine_Physics2D__OverlapCircleAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, float radius, ref ContactFilter2D contactFilter)
            => Physics.OverlapShape(Physics.CircleShape(point, radius), contactFilter).Colliders();
        public static Collider2D[] UnityEngine_Physics2D__OverlapBoxAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, float angle, ref ContactFilter2D contactFilter)
            => Physics.OverlapShape(Physics.Moved(Physics.BoxShape(size, angle), point), contactFilter).Colliders();
        public static Collider2D[] UnityEngine_Physics2D__OverlapCapsuleAll_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, CapsuleDirection2D direction, float angle, ref ContactFilter2D contactFilter)
            => Physics.OverlapShape(Physics.Moved(Physics.CapsuleShape(size, direction, angle), point), contactFilter).Colliders();

        static NCollider2D Col22(Collider2D c) => Objects.Of(c) as NCollider2D;
        public static void UnityEngine_Collider2D__get_excludeLayers_Injected(Collider2D self, out LayerMask ret) => ret = Col22(self)?.ExcludeLayers ?? 0;
        public static void UnityEngine_Collider2D__set_excludeLayers_Injected(Collider2D self, ref LayerMask value) { var c = Col22(self); if (c != null) c.ExcludeLayers = value; }
        public static void UnityEngine_Collider2D__get_includeLayers_Injected(Collider2D self, out LayerMask ret) => ret = Col22(self)?.IncludeLayers ?? 0;
        public static void UnityEngine_Collider2D__set_includeLayers_Injected(Collider2D self, ref LayerMask value) { var c = Col22(self); if (c != null) c.IncludeLayers = value; }

        // ------------------------------------------------------------ grids (rectangular cells: the game's only layout seen)

        static Vector3 CellStep(GridLayout g)
        {
            // a Tilemap lies in the Grid above it
            var grid = g as Grid;
            if (grid == null && g != null) grid = g.GetComponentInParent<Grid>();
            if (grid == null) return Vector3.one;
            return Props.Get<Vector3>(grid, "cellSize", "UnityEngine.Grid::get_cellSize") + Props.Get<Vector3>(grid, "cellGap", "UnityEngine.Grid::get_cellGap");
        }
        static float CellOf(float p, float step) => step != 0f ? p / step : 0f;
        public static void UnityEngine_Grid__get_cellSize_Injected(Grid self, out Vector3 ret) => ret = Props.Get<Vector3>(self, "cellSize", "UnityEngine.Grid::get_cellSize");
        public static void UnityEngine_Grid__get_cellGap_Injected(Grid self, out Vector3 ret) => ret = Props.Get<Vector3>(self, "cellGap", "UnityEngine.Grid::get_cellGap");
        public static void UnityEngine_GridLayout__get_cellSize_Injected(GridLayout self, out Vector3 ret)
        {
            var grid = self as Grid;
            if (grid == null && self != null) grid = self.GetComponentInParent<Grid>();
            ret = grid == null ? Vector3.one : Props.Get<Vector3>(grid, "cellSize", "UnityEngine.Grid::get_cellSize");
        }
        public static void UnityEngine_GridLayout__CellToLocal_Injected(GridLayout self, ref Vector3Int cellPosition, out Vector3 ret)
            => ret = Vector3.Scale(cellPosition, CellStep(self));
        public static void UnityEngine_GridLayout__CellToLocalInterpolated_Injected(GridLayout self, ref Vector3 cellPosition, out Vector3 ret)
            => ret = Vector3.Scale(cellPosition, CellStep(self));
        public static void UnityEngine_GridLayout__LocalToCellInterpolated_Injected(GridLayout self, ref Vector3 localPosition, out Vector3 ret)
        {
            var s = CellStep(self);
            ret = new Vector3(CellOf(localPosition.x, s.x), CellOf(localPosition.y, s.y), CellOf(localPosition.z, s.z));
        }
        public static void UnityEngine_GridLayout__LocalToCell_Injected(GridLayout self, ref Vector3 localPosition, out Vector3Int ret)
        {
            UnityEngine_GridLayout__LocalToCellInterpolated_Injected(self, ref localPosition, out var c);
            ret = Vector3Int.FloorToInt(c);
        }
        public static void UnityEngine_GridLayout__CellToWorld_Injected(GridLayout self, ref Vector3Int cellPosition, out Vector3 ret)
            => ret = self.transform.TransformPoint(Vector3.Scale(cellPosition, CellStep(self)));
        public static void UnityEngine_GridLayout__WorldToCell_Injected(GridLayout self, ref Vector3 worldPosition, out Vector3Int ret)
        {
            var local = self.transform.InverseTransformPoint(worldPosition);
            UnityEngine_GridLayout__LocalToCell_Injected(self, ref local, out ret);
        }
        public static void UnityEngine_GridLayout__LocalToWorld_Injected(GridLayout self, ref Vector3 localPosition, out Vector3 ret) => ret = self.transform.TransformPoint(localPosition);
        public static void UnityEngine_GridLayout__WorldToLocal_Injected(GridLayout self, ref Vector3 worldPosition, out Vector3 ret) => ret = self.transform.InverseTransformPoint(worldPosition);
        public static void UnityEngine_GridLayout__GetLayoutCellCenter_Injected(GridLayout self, out Vector3 ret) => ret = new Vector3(0.5f, 0.5f, 0.5f);

        // ------------------------------------------------------------ values

        /// <summary>Vector3.Slerp: the direction turned and the length straight between the two (a straight line when either
        /// has no length; opposite ones turn about an axis across them).</summary>
        public static void UnityEngine_Vector3__SlerpUnclamped_Injected(ref Vector3 a, ref Vector3 b, float t, out Vector3 ret)
        {
            float la = a.magnitude, lb = b.magnitude;
            if (la < 1e-5f || lb < 1e-5f) { ret = a + (b - a) * t; return; }
            Vector3 na = a / la, nb = b / lb;
            float dot = Mathf.Clamp(Vector3.Dot(na, nb), -1f, 1f), len = la + (lb - la) * t;
            if (dot > 0.99999f) { ret = (na + (nb - na) * t).normalized * len; return; }
            if (dot < -0.99999f)
            {
                var axis = Vector3.Cross(na, Math.Abs(na.x) < 0.9f ? Vector3.right : Vector3.up).normalized;
                ret = Quaternion.AngleAxis(180f * t, axis) * na * len;
                return;
            }
            float ang = (float)Math.Acos(dot), sin = (float)Math.Sin(ang);
            ret = (na * (float)Math.Sin((1f - t) * ang) + nb * (float)Math.Sin(t * ang)) / sin * len;
        }
        public static void UnityEngine_Vector3__Slerp_Injected(ref Vector3 a, ref Vector3 b, float t, out Vector3 ret)
            => UnityEngine_Vector3__SlerpUnclamped_Injected(ref a, ref b, Mathf.Clamp01(t), out ret);

        /// <summary>Material.Lerp: every float, colour and vector both materials hold, between them.</summary>
        public static void UnityEngine_Material__Lerp(Material self, Material start, Material end, float t)
        {
            MaterialState d = MaterialState.Of(self), a = MaterialState.Of(start), b = MaterialState.Of(end);
            if (d == null || a == null || b == null) return;
            t = Mathf.Clamp01(t);
            foreach (var kv in new List<KeyValuePair<int, float>>(a.Floats))
                if (b.Floats.TryGetValue(kv.Key, out float to)) d.Floats[kv.Key] = kv.Value + (to - kv.Value) * t;
            foreach (var kv in new List<KeyValuePair<int, Vector4>>(a.Vectors))
                if (b.Vectors.TryGetValue(kv.Key, out var to)) d.Vectors[kv.Key] = kv.Value + (to - kv.Value) * t;
        }

        /// <summary>CombineInstance.mesh: the mesh of that instance id (null came back, so nothing was combined).</summary>
        public static Mesh UnityEngine_Mesh__FromInstanceID(int id) => UnityEngine_Object__FindObjectFromInstanceID(id) as Mesh;

        /// <summary>Mesh.CombineMeshes: the meshes' vertices one after another (through their matrices if asked), their
        /// triangles in one submesh or one each.</summary>
        public static void UnityEngine_Mesh__CombineMeshesImpl(Mesh self, CombineInstance[] combine, bool mergeSubMeshes, bool useMatrices, bool hasLightmapData)
        {
            var d = MeshData.Of(self);
            if (d == null || combine == null) return;
            int n = 0; bool normals = false, colors = false; var uv = new bool[d.Uv.Length];
            foreach (var c in combine)
            {
                var m = MeshData.Of(c.mesh);
                if (m == null) continue;
                n += m.Vertices.Length;
                normals |= m.Normals != null && m.Normals.Length > 0; colors |= m.Colors != null && m.Colors.Length > 0;
                for (int k = 0; k < uv.Length; k++) uv[k] |= m.Uv[k] != null && m.Uv[k].Length > 0;
            }
            var pos = new Vector3[n]; var nrm = normals ? new Vector3[n] : null; var col = colors ? new Color32[n] : null;
            var uvs = new Vector4[uv.Length][];
            for (int k = 0; k < uv.Length; k++) if (uv[k]) uvs[k] = new Vector4[n];
            var subs = new List<int[]>(); var all = new List<int>();
            int at = 0;
            foreach (var c in combine)
            {
                var m = MeshData.Of(c.mesh);
                if (m == null) continue;
                var x = c.transform;
                for (int i = 0; i < m.Vertices.Length; i++) pos[at + i] = useMatrices ? x.MultiplyPoint3x4(m.Vertices[i]) : m.Vertices[i];
                if (nrm != null && m.Normals != null)
                    for (int i = 0; i < m.Normals.Length; i++) nrm[at + i] = useMatrices ? x.MultiplyVector(m.Normals[i]).normalized : m.Normals[i];
                if (col != null)
                    for (int i = 0; i < m.Vertices.Length; i++) col[at + i] = m.Colors != null && i < m.Colors.Length ? m.Colors[i] : new Color32(255, 255, 255, 255);
                for (int k = 0; k < uv.Length; k++) if (uvs[k] != null && m.Uv[k] != null) Array.Copy(m.Uv[k], 0, uvs[k], at, Math.Min(m.Uv[k].Length, m.Vertices.Length));
                if (c.subMeshIndex >= 0 && c.subMeshIndex < m.SubMeshes.Count)
                {
                    var src = m.SubMeshes[c.subMeshIndex]; var tri = new int[src.Length];
                    for (int i = 0; i < tri.Length; i++) tri[i] = src[i] + at;
                    if (mergeSubMeshes) all.AddRange(tri); else subs.Add(tri);
                }
                at += m.Vertices.Length;
            }
            if (mergeSubMeshes || subs.Count == 0) { subs.Clear(); subs.Add(all.ToArray()); }
            d.Vertices = pos; d.Normals = nrm; d.Tangents = null; d.Colors = col;
            for (int k = 0; k < uv.Length; k++) d.Uv[k] = uvs[k];
            d.SubMeshes = subs; d.Topologies = new List<MeshTopology>();
            for (int i = 0; i < subs.Count; i++) d.Topologies.Add(MeshTopology.Triangles);
            var box = n > 0 ? new Bounds(pos[0], Vector3.zero) : default;
            for (int i = 1; i < n; i++) box.Encapsulate(pos[i]);
            d.Bounds = box;
            d.Version++;
        }

        // ------------------------------------------------------------ particle systems

        public static bool UnityEngine_ParticleSystem_MainModule__get_prewarm_Injected(ref ParticleSystem.MainModule self) => Pc(self.m_ParticleSystem).Prewarm;
        public static void UnityEngine_ParticleSystem_MainModule__set_prewarm_Injected(ref ParticleSystem.MainModule self, bool value) => Pw(self.m_ParticleSystem).Prewarm = value;
        public static ParticleSystemStopAction UnityEngine_ParticleSystem_MainModule__get_stopAction_Injected(ref ParticleSystem.MainModule self) => (ParticleSystemStopAction)Pc(self.m_ParticleSystem).StopAction;
        public static void UnityEngine_ParticleSystem_MainModule__set_stopAction_Injected(ref ParticleSystem.MainModule self, ParticleSystemStopAction value) => Pw(self.m_ParticleSystem).StopAction = (int)value;
        public static void UnityEngine_ParticleSystem_EmissionModule__get_rateOverDistance_Injected(ref ParticleSystem.EmissionModule self, out ParticleSystem.MinMaxCurve ret) => ret = ToCurve(Pc(self.m_ParticleSystem).RateDistance, 0f);
        public static void UnityEngine_ParticleSystem_EmissionModule__set_rateOverDistance_Injected(ref ParticleSystem.EmissionModule self, ref ParticleSystem.MinMaxCurve value) => Pw(self.m_ParticleSystem).RateDistance = PCurve.From(value);
        public static float UnityEngine_ParticleSystem_EmissionModule__get_rateOverDistanceMultiplier_Injected(ref ParticleSystem.EmissionModule self) => Pc(self.m_ParticleSystem).RateDistance?.Scalar ?? 0f;
        public static void UnityEngine_ParticleSystem_EmissionModule__set_rateOverDistanceMultiplier_Injected(ref ParticleSystem.EmissionModule self, float value) { var c = Pw(self.m_ParticleSystem); c.RateDistance = c.RateDistance?.Times(value) ?? PCurve.From(new ParticleSystem.MinMaxCurve(value)); }
    }
}
