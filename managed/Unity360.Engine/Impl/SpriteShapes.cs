using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.U2D;

namespace Unity360.Engine
{
    /// <summary>
    /// A SpriteShapeRenderer: the 2D Sprite Shape package's controller writes a shape's geometry into its buffers
    /// (GetSegments, GetChannels), then Prepare makes them its mesh: a submesh a segment, segment 0 the fill (the shape
    /// parameters' fill texture, material 0), the others edges and corners (their sprite's texture, material 1). Each
    /// segment's indices count from its own first vertex. The native buffers are freed at Prepare (the job that writes them
    /// has run by then: the patcher's RunJobsInPlace).
    /// </summary>
    public sealed unsafe class NSpriteShapeRenderer : NRendererBase
    {
        public Color Color = Color.white;
        public Bounds LocalBounds;
        /// <summary>The shape as last prepared; null before the first.</summary>
        public MeshData Data;
        /// <summary>Each submesh's texture and material slot.</summary>
        public Texture[] Textures = Array.Empty<Texture>();
        public int[] Slots = Array.Empty<int>();

        internal SpriteShapeSegment* Segments;
        internal ushort* Indices;
        internal byte* Verts;
        internal Bounds* Box;
        internal int SegmentCount, IndexCount, VertexCount;
        // a vertex: position, uv, tangent, normal, colour
        internal const int Stride = 12 + 8 + 16 + 12 + 4, UvAt = 12, TangentAt = 20, NormalAt = 36, ColorAt = 48;

        static Material plain;
        /// <summary>One made by a script starts with two plain sprite materials, as Unity's does (the fill's, the edges'): a
        /// generated room's ground puts its own in their places (GenerateRoom.CreateSpriteShape), and had none to replace.</summary>
        public override void Added()
        {
            base.Added();
            if (Materials.Length == 0)
            {
                if (plain == null) { var sh = Shader.Find("Sprites/Default"); if (sh != null) plain = new Material(sh) { name = "Sprites-Default" }; }
                Materials = new[] { plain, plain };
            }
            if (!Scene3D.shapes.Contains(this)) Scene3D.shapes.Add(this);
        }
        public override void Removed() { base.Removed(); Scene3D.shapes.Remove(this); Free(); }

        public override void Load(ChobObject co, SceneBuild b)
        {
            base.Load(co, b);
            Color = Tree.Get(co.Tree, "m_Color") != null ? Tree.Color(co.Tree, "m_Color") : Color.white;
            if (!Scene3D.shapes.Contains(this)) Scene3D.shapes.Add(this);
        }

        public override void CopyFrom(NComponent src, Dictionary<NObject, NObject> map)
        {
            base.CopyFrom(src, map);
            Color = ((NSpriteShapeRenderer)src).Color;
            if (!Scene3D.shapes.Contains(this)) Scene3D.shapes.Add(this);
        }

        internal void Free()
        {
            NativeMemory.Free(Segments); NativeMemory.Free(Indices); NativeMemory.Free(Verts); NativeMemory.Free(Box);
            Segments = null; Indices = null; Verts = null; Box = null;
            SegmentCount = IndexCount = VertexCount = 0;
        }

        internal void TakeSegments(int n)
        {
            NativeMemory.Free(Segments); NativeMemory.Free(Box);
            SegmentCount = Math.Max(1, n);
            Segments = (SpriteShapeSegment*)NativeMemory.AllocZeroed((nuint)SegmentCount, (nuint)sizeof(SpriteShapeSegment));
            Box = (Bounds*)NativeMemory.AllocZeroed(1, (nuint)sizeof(Bounds));
        }

        internal void TakeMesh(int vertices, int indices)
        {
            NativeMemory.Free(Indices); NativeMemory.Free(Verts);
            VertexCount = Math.Max(1, vertices); IndexCount = Math.Max(1, indices);
            Indices = (ushort*)NativeMemory.AllocZeroed((nuint)IndexCount, 2);
            Verts = (byte*)NativeMemory.AllocZeroed((nuint)VertexCount, Stride);
            for (int i = 0; i < VertexCount; i++) *(Color32*)(Verts + i * Stride + ColorAt) = new Color32(255, 255, 255, 255);
        }

        internal void Prepare(Texture fill, Sprite[] sprites)
        {
            if (Segments == null || Verts == null) return;
            int nv = 0, ni = 0, parts = 0;
            for (int s = 0; s < SegmentCount; s++)
            {
                if (Segments[s].indexCount <= 0 || Segments[s].vertexCount <= 0) continue;
                nv += Segments[s].vertexCount; ni += Segments[s].indexCount; parts++;
            }
            if (nv > VertexCount || ni > IndexCount) { Log.Line($"SPRITESHAPE {Name}: {nv} vertices and {ni} indices of {VertexCount} and {IndexCount}: not drawn"); parts = nv = 0; }
            var md = new MeshData { Vertices = new Vector3[nv], Colors = null };
            var uv = new Vector4[nv];
            md.SubMeshes.Clear(); md.Topologies.Clear();
            Textures = new Texture[parts]; Slots = new int[parts];
            int firstV = 0, firstI = 0, at = 0;
            for (int s = 0; s < SegmentCount && at < parts; s++)
            {
                int vc = Segments[s].vertexCount, ic = Segments[s].indexCount;
                if (ic <= 0 || vc <= 0) continue;
                for (int i = 0; i < vc; i++)
                {
                    byte* v = Verts + (firstV + i) * Stride;
                    md.Vertices[firstV + i] = *(Vector3*)v;
                    var t = *(Vector2*)(v + UvAt);
                    uv[firstV + i] = new Vector4(t.x, t.y, 0f, 0f);
                }
                var tris = new int[ic];
                for (int i = 0; i < ic; i++) tris[i] = firstV + Math.Min((int)Indices[firstI + i], vc - 1);
                md.SubMeshes.Add(tris); md.Topologies.Add(MeshTopology.Triangles);
                int sprite = Segments[s].spriteIndex;
                bool edge = sprite >= 0 && sprites != null && sprite < sprites.Length;
                Textures[at] = edge ? Sprites.BoundTexture(sprites[sprite]) : fill;
                Slots[at] = edge ? 1 : 0;
                firstV += vc; firstI += ic; at++;
            }
            if (md.SubMeshes.Count == 0) { md.SubMeshes.Add(Array.Empty<int>()); md.Topologies.Add(MeshTopology.Triangles); }
            md.Uv[0] = uv;
            md.RecalculateBounds();
            Data = md;
            Free();
        }
    }

    public static unsafe partial class Icalls
    {
        static NSpriteShapeRenderer ShapeOf(SpriteShapeRenderer r) => Objects.Of(r) as NSpriteShapeRenderer;

        public static void UnityEngine_U2D_SpriteShapeRenderer__SetSegmentCount(SpriteShapeRenderer self, int geomCount) => ShapeOf(self)?.TakeSegments(geomCount);
        public static void UnityEngine_U2D_SpriteShapeRenderer__SetMeshDataCount(SpriteShapeRenderer self, int vertexCount, int indexCount) => ShapeOf(self)?.TakeMesh(vertexCount, indexCount);
        public static void UnityEngine_U2D_SpriteShapeRenderer__SetMeshChannelInfo(SpriteShapeRenderer self, int vertexCount, int indexCount, int hotChannelMask) => ShapeOf(self)?.TakeMesh(vertexCount, indexCount);
        public static void UnityEngine_U2D_SpriteShapeRenderer__get_color_Injected(SpriteShapeRenderer self, out Color ret) => ret = ShapeOf(self)?.Color ?? Color.white;
        public static void UnityEngine_U2D_SpriteShapeRenderer__set_color_Injected(SpriteShapeRenderer self, ref Color value) { var s = ShapeOf(self); if (s != null) s.Color = value; }
        public static void UnityEngine_U2D_SpriteShapeRenderer__SetLocalAABB_Injected(SpriteShapeRenderer self, ref Bounds bounds) { var s = ShapeOf(self); if (s != null) s.LocalBounds = bounds; }

        public static void UnityEngine_U2D_SpriteShapeRenderer__GetDataInfo_Injected(SpriteShapeRenderer self, SpriteShapeDataType arrayType, out SpriteChannelInfo ret)
        {
            ret = default;
            var s = ShapeOf(self);
            if (s == null) return;
            switch (arrayType)
            {
                case SpriteShapeDataType.Index: ret.buffer = s.Indices; ret.count = s.IndexCount; ret.stride = 2; break;
                case SpriteShapeDataType.Segment: ret.buffer = s.Segments; ret.count = s.SegmentCount; ret.stride = sizeof(SpriteShapeSegment); break;
                case SpriteShapeDataType.BoundingBox: ret.buffer = s.Box; ret.count = 1; ret.stride = sizeof(Bounds); break;
            }
        }

        public static void UnityEngine_U2D_SpriteShapeRenderer__GetChannelInfo_Injected(SpriteShapeRenderer self, VertexAttribute channel, out SpriteChannelInfo ret)
        {
            ret = default;
            var s = ShapeOf(self);
            if (s == null) return;
            ret.buffer = s.Verts; ret.count = s.VertexCount; ret.stride = NSpriteShapeRenderer.Stride;
            ret.offset = channel == VertexAttribute.TexCoord0 ? NSpriteShapeRenderer.UvAt : channel == VertexAttribute.Tangent ? NSpriteShapeRenderer.TangentAt
                : channel == VertexAttribute.Normal ? NSpriteShapeRenderer.NormalAt : channel == VertexAttribute.Color ? NSpriteShapeRenderer.ColorAt : 0;
        }

        public static void UnityEngine_U2D_SpriteShapeRenderer__Prepare_Injected(SpriteShapeRenderer self, ref JobHandle handle, ref SpriteShapeParameters shapeParams, Sprite[] sprites)
            => ShapeOf(self)?.Prepare(shapeParams.fillTexture, sprites);

        public static void Unity_Jobs_JobHandle__ScheduleBatchedJobs() { }
        public static void Unity_Jobs_JobHandle__ScheduleBatchedJobsAndComplete(ref JobHandle job) { }
        public static bool Unity_Jobs_JobHandle__ScheduleBatchedJobsAndIsCompleted(ref JobHandle job) => true;
        public static void Unity_Jobs_JobHandle__ScheduleBatchedJobsAndCompleteAll(void* jobs, int count) { }
        public static void Unity_Jobs_JobHandle__CombineDependenciesInternal2_Injected(ref JobHandle job0, ref JobHandle job1, out JobHandle ret) => ret = default;
        public static void Unity_Jobs_JobHandle__CombineDependenciesInternal3_Injected(ref JobHandle job0, ref JobHandle job1, ref JobHandle job2, out JobHandle ret) => ret = default;

        /// <summary>Renderer.localBounds: the shape's or the mesh's own box.</summary>
        public static void UnityEngine_Renderer__get_localBounds_Injected(Renderer self, out Bounds ret)
        {
            ret = default;
            var r = Objects.Of(self) as NRenderer;
            if (r is NSpriteShapeRenderer s) ret = s.LocalBounds;
            else if (r is NSpriteRenderer sr) { if (sr.Sprite != null) ret = Sprites.LocalBounds(Sprites.Of(sr.Sprite)); }
            else if (r is NSkinnedMeshRenderer sk) ret = sk.LocalBounds;
            else if (r?.GameObject != null)
                foreach (var c in r.GameObject.Components)
                    if (c is NMeshFilter f) { if (f.Data is MeshData md) ret = md.Bounds; break; }
        }

        /// <summary>Sprite.pivot: in pixels from the rect's corner.</summary>
        public static void UnityEngine_Sprite__get_pivot_Injected(Sprite self, out Vector2 ret)
        {
            var i = Sprites.Of(self);
            ret = i == null ? default : new Vector2(i.Pivot.x * i.Rect.width, i.Pivot.y * i.Rect.height);
        }

        /// <summary>Sprite.textureRect: the pixels it takes in the texture it draws from (its atlas's page).</summary>
        public static void UnityEngine_Sprite__GetTextureRect_Injected(Sprite self, out Rect ret)
        {
            ret = default;
            var i = Sprites.Of(self);
            if (i == null) return;
            if (i.Texture == null && Atlases.Bound(i, out _, out var r, out _, out _)) ret = r;
            else ret = i.TextureRect.width > 0f ? i.TextureRect : i.Rect;
        }
    }
}
