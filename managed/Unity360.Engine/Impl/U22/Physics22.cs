using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// Unity 2022.3's own 2D physics entry points: PhysicsScene2D's casts and overlaps (every Physics2D.Raycast, CircleCast,
    /// OverlapCircle... goes through them), composites, closest points, contacts asked for, and property blocks. They answer
    /// from the engine's queries (Physics.Cast, Physics.OverlapShape).
    /// </summary>
    public static unsafe partial class Icalls
    {
        static Collider2D FirstOf(List<NCollider2D> c) => c.Count > 0 ? (Collider2D)c[0].Managed : null;
        static int FillList(List<RaycastHit2D> hits, List<RaycastHit2D> results) { results.Clear(); results.AddRange(hits); return hits.Count; }
        static int FillList(List<NCollider2D> cols, List<Collider2D> results)
        {
            results.Clear();
            for (int i = 0; i < cols.Count; i++) results.Add((Collider2D)cols[i].Managed);
            return cols.Count;
        }

        public static bool UnityEngine_PhysicsScene2D__IsValid_Internal_Injected(ref PhysicsScene2D physicsScene) => true;
        public static bool UnityEngine_PhysicsScene2D__IsEmpty_Internal_Injected(ref PhysicsScene2D physicsScene) => Typed.Colliders.Count == 0;
        public static void UnityEngine_PhysicsScene2D__Linecast_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 start, ref Vector2 end, ref ContactFilter2D contactFilter, out RaycastHit2D ret)
            => ret = First(Physics.Cast(start, Physics.PointShape, end - start, (end - start).magnitude, contactFilter));
        public static int UnityEngine_PhysicsScene2D__LinecastArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 start, ref Vector2 end, ref ContactFilter2D contactFilter, RaycastHit2D[] results)
            => Fill(Physics.Cast(start, Physics.PointShape, end - start, (end - start).magnitude, contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__LinecastNonAllocList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 start, ref Vector2 end, ref ContactFilter2D contactFilter, List<RaycastHit2D> results)
            => FillList(Physics.Cast(start, Physics.PointShape, end - start, (end - start).magnitude, contactFilter), results);
        public static void UnityEngine_PhysicsScene2D__Raycast_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, out RaycastHit2D ret)
            => ret = First(Physics.Cast(origin, Physics.PointShape, direction, distance, contactFilter));
        public static int UnityEngine_PhysicsScene2D__RaycastArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, RaycastHit2D[] results)
            => Fill(Physics.Cast(origin, Physics.PointShape, direction, distance, contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__RaycastList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, List<RaycastHit2D> results)
            => FillList(Physics.Cast(origin, Physics.PointShape, direction, distance, contactFilter), results);
        public static void UnityEngine_PhysicsScene2D__CircleCast_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, float radius, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, out RaycastHit2D ret)
            => ret = First(Physics.Cast(origin, Physics.CircleShape(Vector2.zero, radius), direction, distance, contactFilter));
        public static int UnityEngine_PhysicsScene2D__CircleCastArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, float radius, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, RaycastHit2D[] results)
            => Fill(Physics.Cast(origin, Physics.CircleShape(Vector2.zero, radius), direction, distance, contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__CircleCastList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, float radius, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, List<RaycastHit2D> results)
            => FillList(Physics.Cast(origin, Physics.CircleShape(Vector2.zero, radius), direction, distance, contactFilter), results);
        public static void UnityEngine_PhysicsScene2D__BoxCast_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, out RaycastHit2D ret)
            => ret = First(Physics.Cast(origin, Physics.BoxShape(size, angle), direction, distance, contactFilter));
        public static int UnityEngine_PhysicsScene2D__BoxCastArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, RaycastHit2D[] results)
            => Fill(Physics.Cast(origin, Physics.BoxShape(size, angle), direction, distance, contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__BoxCastList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, List<RaycastHit2D> results)
            => FillList(Physics.Cast(origin, Physics.BoxShape(size, angle), direction, distance, contactFilter), results);
        public static void UnityEngine_PhysicsScene2D__CapsuleCast_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, CapsuleDirection2D capsuleDirection, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, out RaycastHit2D ret)
            => ret = First(Physics.Cast(origin, Physics.CapsuleShape(size, capsuleDirection, angle), direction, distance, contactFilter));
        public static int UnityEngine_PhysicsScene2D__CapsuleCastArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, CapsuleDirection2D capsuleDirection, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, RaycastHit2D[] results)
            => Fill(Physics.Cast(origin, Physics.CapsuleShape(size, capsuleDirection, angle), direction, distance, contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__CapsuleCastList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 origin, ref Vector2 size, CapsuleDirection2D capsuleDirection, float angle, ref Vector2 direction, float distance, ref ContactFilter2D contactFilter, List<RaycastHit2D> results)
            => FillList(Physics.Cast(origin, Physics.CapsuleShape(size, capsuleDirection, angle), direction, distance, contactFilter), results);
        public static Collider2D UnityEngine_PhysicsScene2D__OverlapPoint_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref ContactFilter2D contactFilter)
            => FirstOf(Physics.OverlapShape(Physics.CircleShape(point, 0f), contactFilter));
        public static int UnityEngine_PhysicsScene2D__OverlapPointArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref ContactFilter2D contactFilter, Collider2D[] results)
            => Fill(Physics.OverlapShape(Physics.CircleShape(point, 0f), contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__OverlapPointList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref ContactFilter2D contactFilter, List<Collider2D> results)
            => FillList(Physics.OverlapShape(Physics.CircleShape(point, 0f), contactFilter), results);
        public static Collider2D UnityEngine_PhysicsScene2D__OverlapCircle_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, float radius, ref ContactFilter2D contactFilter)
            => FirstOf(Physics.OverlapShape(Physics.CircleShape(point, radius), contactFilter));
        public static int UnityEngine_PhysicsScene2D__OverlapCircleArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, float radius, ref ContactFilter2D contactFilter, Collider2D[] results)
            => Fill(Physics.OverlapShape(Physics.CircleShape(point, radius), contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__OverlapCircleList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, float radius, ref ContactFilter2D contactFilter, List<Collider2D> results)
            => FillList(Physics.OverlapShape(Physics.CircleShape(point, radius), contactFilter), results);
        public static Collider2D UnityEngine_PhysicsScene2D__OverlapBox_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, float angle, ref ContactFilter2D contactFilter)
            => FirstOf(Physics.OverlapShape(Physics.Moved(Physics.BoxShape(size, angle), point), contactFilter));
        public static int UnityEngine_PhysicsScene2D__OverlapBoxArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, float angle, ref ContactFilter2D contactFilter, Collider2D[] results)
            => Fill(Physics.OverlapShape(Physics.Moved(Physics.BoxShape(size, angle), point), contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__OverlapBoxList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, float angle, ref ContactFilter2D contactFilter, List<Collider2D> results)
            => FillList(Physics.OverlapShape(Physics.Moved(Physics.BoxShape(size, angle), point), contactFilter), results);
        public static Collider2D UnityEngine_PhysicsScene2D__OverlapCapsule_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, CapsuleDirection2D direction, float angle, ref ContactFilter2D contactFilter)
            => FirstOf(Physics.OverlapShape(Physics.Moved(Physics.CapsuleShape(size, direction, angle), point), contactFilter));
        public static int UnityEngine_PhysicsScene2D__OverlapCapsuleArray_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, CapsuleDirection2D direction, float angle, ref ContactFilter2D contactFilter, Collider2D[] results)
            => Fill(Physics.OverlapShape(Physics.Moved(Physics.CapsuleShape(size, direction, angle), point), contactFilter), results);
        public static int UnityEngine_PhysicsScene2D__OverlapCapsuleList_Internal_Injected(ref PhysicsScene2D physicsScene, ref Vector2 point, ref Vector2 size, CapsuleDirection2D direction, float angle, ref ContactFilter2D contactFilter, List<Collider2D> results)
            => FillList(Physics.OverlapShape(Physics.Moved(Physics.CapsuleShape(size, direction, angle), point), contactFilter), results);

        /// <summary>The colliders a collider's shapes overlap, itself and (contacts) its body's others, ignored pairs and layers apart.</summary>
        static List<NCollider2D> Around(NCollider2D c, ContactFilter2D f, bool contacts)
        {
            var found = new List<NCollider2D>();
            if (c == null) return found;
            foreach (var s in c.Shapes())
                foreach (var o in Physics.OverlapShape(s, f))
                {
                    if (o == c || found.Contains(o)) continue;
                    if (contacts && (!Physics.LayersCollide(c.GameObject.Layer, o.GameObject.Layer) || Physics.Ignored(c, o)
                        || (o.Rigidbody != null ? o.Rigidbody == c.Rigidbody : c.Rigidbody == null))) continue;
                    found.Add(o);
                }
            return found;
        }
        public static int UnityEngine_PhysicsScene2D__OverlapColliderArray_Internal_Injected(Collider2D collider, ref ContactFilter2D contactFilter, Collider2D[] results) => Fill(Around(Col(collider), contactFilter, false), results);
        public static int UnityEngine_PhysicsScene2D__OverlapColliderList_Internal_Injected(Collider2D collider, ref ContactFilter2D contactFilter, List<Collider2D> results) => FillList(Around(Col(collider), contactFilter, false), results);
        public static int UnityEngine_Physics2D__GetColliderContactsCollidersOnlyArray_Injected(Collider2D collider, ref ContactFilter2D contactFilter, Collider2D[] results) => Fill(Around(Col(collider), contactFilter, true), results);
        public static int UnityEngine_Physics2D__GetColliderContactsCollidersOnlyList_Injected(Collider2D collider, ref ContactFilter2D contactFilter, List<Collider2D> results) => FillList(Around(Col(collider), contactFilter, true), results);

        public static bool UnityEngine_Physics2D__IsTouching(Collider2D collider1, Collider2D collider2) => L_UnityEngine_Collider2D__IsTouching(collider1, collider2);
        public static bool UnityEngine_Physics2D__IsTouchingLayers(Collider2D collider, int layerMask) => L_UnityEngine_Collider2D__IsTouchingLayers(collider, layerMask);
        public static int UnityEngine_Physics2D__GetLayerCollisionMask_Internal(int layer) => (int)Physics.LayerMatrix[layer & 31];
        public static void UnityEngine_Physics2D__SetLayerCollisionMask_Internal(int layer, int layerMask)
        {
            for (int i = 0; i < 32; i++) UnityEngine_Physics2D__IgnoreLayerCollision_Internal(layer & 31, i, (layerMask & (1 << i)) == 0);
        }

        public static void UnityEngine_Physics2D__ClosestPoint_Collider_Injected(ref Vector2 position, Collider2D collider, out Vector2 ret)
        { var c = Col(collider); ret = c == null ? position : Composites.Closest(c, position); }

        /// <summary>ContactFilter2D.CheckConsistency: ranges the right way round, angles within a turn.</summary>
        public static void UnityEngine_ContactFilter2D__CheckConsistency_Injected(ref ContactFilter2D self)
        {
            if (float.IsNaN(self.minDepth)) self.minDepth = float.NegativeInfinity;
            if (float.IsNaN(self.maxDepth)) self.maxDepth = float.PositiveInfinity;
            if (self.minDepth > self.maxDepth) (self.minDepth, self.maxDepth) = (self.maxDepth, self.minDepth);
            self.minNormalAngle = float.IsNaN(self.minNormalAngle) ? 0f : Mathf.Clamp(self.minNormalAngle, 0f, ContactFilter2D.NormalAngleUpperLimit);
            self.maxNormalAngle = float.IsNaN(self.maxNormalAngle) ? ContactFilter2D.NormalAngleUpperLimit : Mathf.Clamp(self.maxNormalAngle, 0f, ContactFilter2D.NormalAngleUpperLimit);
            if (self.minNormalAngle > self.maxNormalAngle) (self.minNormalAngle, self.maxNormalAngle) = (self.maxNormalAngle, self.minNormalAngle);
        }

        // ------------------------------------------------------------ composite and polygon paths

        public static void UnityEngine_CompositeCollider2D__GenerateGeometry(CompositeCollider2D self) { var c = Col(self); if (c != null) Composites.Generate(c); }
        static List<Vector2[]> PathsOf(Collider2D self) { var c = Col(self); if (c == null) return new List<Vector2[]>(); if (c.PathsStale) Composites.Generate(c); return c.Paths; }
        public static int UnityEngine_CompositeCollider2D__get_pathCount(CompositeCollider2D self) => PathsOf(self).Count;
        public static int UnityEngine_CompositeCollider2D__get_pointCount(CompositeCollider2D self) { int n = 0; foreach (var p in PathsOf(self)) n += p.Length; return n; }
        public static int UnityEngine_CompositeCollider2D__GetPathPointCount_Internal(CompositeCollider2D self, int index) { var p = PathsOf(self); return index >= 0 && index < p.Count ? p[index].Length : 0; }
        public static int UnityEngine_CompositeCollider2D__GetPathArray_Internal(CompositeCollider2D self, int index, Vector2[] points)
        {
            var p = PathsOf(self);
            if (index < 0 || index >= p.Count || points == null) return 0;
            int n = Math.Min(points.Length, p[index].Length);
            Array.Copy(p[index], points, n);
            return n;
        }
        public static int UnityEngine_CompositeCollider2D__GetPathList_Internal(CompositeCollider2D self, int index, List<Vector2> points)
        {
            var p = PathsOf(self);
            points.Clear();
            if (index < 0 || index >= p.Count) return 0;
            points.AddRange(p[index]);
            return points.Count;
        }
        public static CompositeCollider2D.GeometryType UnityEngine_CompositeCollider2D__get_geometryType(CompositeCollider2D self) => Col(self)?.SolidPaths == true ? CompositeCollider2D.GeometryType.Polygons : CompositeCollider2D.GeometryType.Outlines;
        public static void UnityEngine_CompositeCollider2D__set_geometryType(CompositeCollider2D self, CompositeCollider2D.GeometryType value)
        { var c = Col(self); bool solid = value == CompositeCollider2D.GeometryType.Polygons; if (c != null && c.SolidPaths != solid) { c.SolidPaths = solid; c.World.Clear(); c.Version++; } }
        public static CompositeCollider2D.GenerationType UnityEngine_CompositeCollider2D__get_generationType(CompositeCollider2D self) => Col(self)?.Manual == true ? CompositeCollider2D.GenerationType.Manual : CompositeCollider2D.GenerationType.Synchronous;
        public static void UnityEngine_CompositeCollider2D__set_generationType(CompositeCollider2D self, CompositeCollider2D.GenerationType value)
        { var c = Col(self); if (c != null) { c.Manual = value == CompositeCollider2D.GenerationType.Manual; if (!c.Manual) { c.PathsStale = true; c.Version++; } } }

        public static Vector2[] UnityEngine_PolygonCollider2D__GetPath_Internal(PolygonCollider2D self, int index) => L_UnityEngine_PolygonCollider2D__GetPath(self, index);
        public static void UnityEngine_PolygonCollider2D__SetPath_Internal(PolygonCollider2D self, int index, Vector2[] points)
        { L_UnityEngine_PolygonCollider2D__SetPath(self, index, points); var c = Col(self); if (c != null && c.UsedByComposite) Composites.Changed(c); }
        public static int UnityEngine_PolygonCollider2D__GetPathList_Internal(PolygonCollider2D self, int index, List<Vector2> points)
        { points.Clear(); var c = Col(self); if (c != null && index >= 0 && index < c.Paths.Count) points.AddRange(c.Paths[index]); return points.Count; }
        public static void UnityEngine_PolygonCollider2D__SetPathList_Internal(PolygonCollider2D self, int index, List<Vector2> points) => UnityEngine_PolygonCollider2D__SetPath_Internal(self, index, points.ToArray());
        public static int UnityEngine_EdgeCollider2D__GetPoints(EdgeCollider2D self, List<Vector2> points) { points.Clear(); var c = Col(self); if (c != null) points.AddRange(c.Points); return points.Count; }
        public static bool UnityEngine_EdgeCollider2D__SetPoints(EdgeCollider2D self, List<Vector2> points) { L_UnityEngine_EdgeCollider2D__set_points(self, points.ToArray()); return true; }

        // ------------------------------------------------------------ MaterialPropertyBlock

        // Their values by handle; the finalizer thread frees them.
        static readonly Dictionary<IntPtr, MaterialState> blocks = new Dictionary<IntPtr, MaterialState>();
        static long blockIds;
        static MaterialState BlockOf(MaterialPropertyBlock b) { lock (blocks) return b != null && blocks.TryGetValue(b.m_Ptr, out var s) ? s : null; }
        static void CopyBlock(MaterialState from, MaterialState to)
        {
            to.Floats.Clear(); to.Vectors.Clear(); to.Textures.Clear();
            if (from == null) return;
            foreach (var kv in from.Floats) to.Floats[kv.Key] = kv.Value;
            foreach (var kv in from.Vectors) to.Vectors[kv.Key] = kv.Value;
            foreach (var kv in from.Textures) to.Textures[kv.Key] = kv.Value;
        }
        static bool EmptyBlock(MaterialState s) => s == null || s.Floats.Count + s.Vectors.Count + s.Textures.Count == 0;

        public static IntPtr UnityEngine_MaterialPropertyBlock__CreateImpl() { lock (blocks) { var id = (IntPtr)(++blockIds); blocks[id] = new MaterialState(); return id; } }
        public static void UnityEngine_MaterialPropertyBlock__DestroyImpl(IntPtr mpb) { lock (blocks) blocks.Remove(mpb); }
        public static void UnityEngine_MaterialPropertyBlock__Clear(MaterialPropertyBlock self, bool keepMemory) { var s = BlockOf(self); if (s != null) CopyBlock(null, s); }
        public static bool UnityEngine_MaterialPropertyBlock__get_isEmpty(MaterialPropertyBlock self) => EmptyBlock(BlockOf(self));
        public static bool UnityEngine_MaterialPropertyBlock__HasPropertyImpl(MaterialPropertyBlock self, int name) { var s = BlockOf(self); return s != null && (s.Floats.ContainsKey(name) || s.Vectors.ContainsKey(name) || s.Textures.ContainsKey(name)); }
        public static bool UnityEngine_MaterialPropertyBlock__HasFloatImpl(MaterialPropertyBlock self, int name) => BlockOf(self)?.Floats.ContainsKey(name) ?? false;
        public static bool UnityEngine_MaterialPropertyBlock__HasIntImpl(MaterialPropertyBlock self, int name) => BlockOf(self)?.Floats.ContainsKey(name) ?? false;
        public static bool UnityEngine_MaterialPropertyBlock__HasTextureImpl(MaterialPropertyBlock self, int name) => BlockOf(self)?.Textures.ContainsKey(name) ?? false;
        public static bool UnityEngine_MaterialPropertyBlock__HasVectorImpl(MaterialPropertyBlock self, int name) => BlockOf(self)?.Vectors.ContainsKey(name) ?? false;
        public static float UnityEngine_MaterialPropertyBlock__GetFloatImpl(MaterialPropertyBlock self, int name) { var s = BlockOf(self); return s != null && s.Floats.TryGetValue(name, out var f) ? f : 0f; }
        public static int UnityEngine_MaterialPropertyBlock__GetIntImpl(MaterialPropertyBlock self, int name) => (int)UnityEngine_MaterialPropertyBlock__GetFloatImpl(self, name);
        public static Texture UnityEngine_MaterialPropertyBlock__GetTextureImpl(MaterialPropertyBlock self, int name) { var s = BlockOf(self); return s != null && s.Textures.TryGetValue(name, out var t) ? t : null; }
        public static void UnityEngine_MaterialPropertyBlock__GetVectorImpl_Injected(MaterialPropertyBlock self, int name, out Vector4 ret) { var s = BlockOf(self); ret = s != null && s.Vectors.TryGetValue(name, out var v) ? v : default; }
        public static void UnityEngine_MaterialPropertyBlock__GetColorImpl_Injected(MaterialPropertyBlock self, int name, out Color ret) { var s = BlockOf(self); ret = s != null && s.Vectors.TryGetValue(name, out var v) ? (Color)v : default; }
        public static void UnityEngine_MaterialPropertyBlock__SetFloatImpl(MaterialPropertyBlock self, int name, float value) { var s = BlockOf(self); if (s != null) s.Floats[name] = value; }
        public static void UnityEngine_MaterialPropertyBlock__SetIntImpl(MaterialPropertyBlock self, int name, int value) { var s = BlockOf(self); if (s != null) s.Floats[name] = value; }
        public static void UnityEngine_MaterialPropertyBlock__SetTextureImpl(MaterialPropertyBlock self, int name, Texture value) { var s = BlockOf(self); if (s != null) s.Textures[name] = value; }
        public static void UnityEngine_MaterialPropertyBlock__SetVectorImpl_Injected(MaterialPropertyBlock self, int name, ref Vector4 value) { var s = BlockOf(self); if (s != null) s.Vectors[name] = value; }
        public static void UnityEngine_MaterialPropertyBlock__SetColorImpl_Injected(MaterialPropertyBlock self, int name, ref Color value) { var s = BlockOf(self); if (s != null) s.Vectors[name] = value; }

        public static void UnityEngine_Renderer__Internal_SetPropertyBlock(Renderer self, MaterialPropertyBlock properties)
        {
            var r = Rend(self); var s = BlockOf(properties);
            if (r == null) return;
            if (EmptyBlock(s)) { r.Block = null; return; }
            CopyBlock(s, r.Block ??= new MaterialState());
        }
        public static void UnityEngine_Renderer__Internal_GetPropertyBlock(Renderer self, MaterialPropertyBlock dest) { var s = BlockOf(dest); if (s != null) CopyBlock(Rend(self)?.Block, s); }
        public static bool UnityEngine_Renderer__HasPropertyBlock(Renderer self) => Rend(self)?.Block != null;
        // by material slot: one block a renderer here
        public static void UnityEngine_Renderer__Internal_SetPropertyBlockMaterialIndex(Renderer self, MaterialPropertyBlock properties, int materialIndex) => UnityEngine_Renderer__Internal_SetPropertyBlock(self, properties);
        public static void UnityEngine_Renderer__Internal_GetPropertyBlockMaterialIndex(Renderer self, MaterialPropertyBlock dest, int materialIndex) => UnityEngine_Renderer__Internal_GetPropertyBlock(self, dest);
    }
}
