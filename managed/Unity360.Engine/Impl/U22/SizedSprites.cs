using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// SpriteRenderer.drawMode Sliced and Tiled: the sprite's middle stretched or repeated to the renderer's size, its
    /// borders kept (hanging chains and ropes, the buildings' radius rings). They were drawn as the plain sprite.
    /// </summary>
    public static partial class Scene3D
    {
        sealed class SizedSprite
        {
            public Sprites.Info Info; public Vector2[] UvFrom, Uv; public Vector2 Size; public SpriteDrawMode Mode; public SpriteTileMode Tile;
            public float Threshold; public bool FlipX, FlipY; public Vector3[] Verts; public int[] Tris; public MeshData Mesh;
        }

        /// <summary>One stretch along an axis: from A to B on the renderer, showing NA to NB of the sprite.</summary>
        struct Stretch { public float A, B, NA, NB; }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NSpriteRenderer, SizedSprite> sizedSprites = new System.Runtime.CompilerServices.ConditionalWeakTable<NSpriteRenderer, SizedSprite>();
        static readonly List<Stretch> stretchX = new List<Stretch>(), stretchY = new List<Stretch>();
        const int MaxTiles = 1024;   // a side's repeats at most: past it the middle is stretched

        /// <summary>The box a sized sprite covers, in the renderer's space, before its flips.</summary>
        public static Bounds SizedBounds(NSpriteRenderer r, Sprites.Info info)
        {
            float w = Math.Abs(r.Size.x), h = Math.Abs(r.Size.y);
            return new Bounds(new Vector3((0.5f - info.Pivot.x) * w, (0.5f - info.Pivot.y) * h, 0f), new Vector3(w, h, 0.0001f));
        }

        static void Stretches(List<Stretch> to, float size, float nat, float lo, float hi, bool tile, bool adaptive, float threshold)
        {
            to.Clear();
            float k = lo + hi > size && lo + hi > 0f ? size / (lo + hi) : 1f;   // smaller than its borders: they shrink
            float a = lo * k, b = size - hi * k, step = nat - lo - hi, span = b - a;
            if (lo > 0f) to.Add(new Stretch { A = 0f, B = a, NA = 0f, NB = lo });
            if (span > 1e-5f && step > 1e-5f)
            {
                float times = span / step;
                if (!tile || times > MaxTiles) to.Add(new Stretch { A = a, B = b, NA = lo, NB = nat - hi });
                else
                {
                    int full = (int)MathF.Floor(times + 1e-4f);
                    float rest = times - full;
                    if (adaptive)
                    {
                        // whole repeats only, stretched to fit: one more once the part left passes the threshold
                        if (rest >= threshold && rest > 1e-4f) full++;
                        full = Math.Max(1, full); step = span / full; rest = 0f;
                    }
                    for (int i = 0; i < full; i++) to.Add(new Stretch { A = a + i * step, B = a + (i + 1) * step, NA = lo, NB = nat - hi });
                    if (rest > 1e-3f) to.Add(new Stretch { A = a + full * step, B = b, NA = lo, NB = lo + rest * step });
                }
            }
            if (hi > 0f) to.Add(new Stretch { A = b, B = size, NA = nat - hi, NB = nat });
        }

        /// <summary>The renderer's sliced or tiled mesh, kept while its sprite, size and modes stay. Null: nothing to draw.</summary>
        static SizedSprite SizedOf(NSpriteRenderer r, Sprites.Info info, Vector2[] uvFrom)
        {
            var z = sizedSprites.GetOrCreateValue(r);
            if (z.Verts != null && ReferenceEquals(z.Info, info) && ReferenceEquals(z.UvFrom, uvFrom) && z.Size.x == r.Size.x && z.Size.y == r.Size.y
                && z.Mode == r.DrawMode && z.Tile == r.TileMode && z.Threshold == r.AdaptiveThreshold && z.FlipX == r.FlipX && z.FlipY == r.FlipY)
                return z.Tris.Length > 0 ? z : null;
            z.Info = info; z.UvFrom = uvFrom; z.Size = r.Size; z.Mode = r.DrawMode; z.Tile = r.TileMode; z.Threshold = r.AdaptiveThreshold;
            z.FlipX = r.FlipX; z.FlipY = r.FlipY;
            float ppu = info.PixelsPerUnit > 0f ? info.PixelsPerUnit : 100f;
            float natW = info.Rect.width / ppu, natH = info.Rect.height / ppu, sizeW = Math.Abs(r.Size.x), sizeH = Math.Abs(r.Size.y);
            bool tile = r.DrawMode == SpriteDrawMode.Tiled, adaptive = r.TileMode == SpriteTileMode.Adaptive;
            var bo = info.Border;   // left, bottom, right, top, in pixels
            Stretches(stretchX, sizeW, natW, bo.x / ppu, bo.z / ppu, tile, adaptive, r.AdaptiveThreshold);
            Stretches(stretchY, sizeH, natH, bo.y / ppu, bo.w / ppu, tile, adaptive, r.AdaptiveThreshold);
            if (stretchX.Count * stretchY.Count > 4 * MaxTiles)   // 16-bit indices on the console: stretched instead
            {
                Stretches(stretchX, sizeW, natW, bo.x / ppu, bo.z / ppu, false, false, 0f);
                Stretches(stretchY, sizeH, natH, bo.y / ppu, bo.w / ppu, false, false, 0f);
            }
            Texture2D tex = null; Vector4 u = default; Rect tr = default; int settings = 0;
            bool bound = Sprites.Binding(r.Sprite, out tex, out tr, out u, out settings) && tex != null;
            float tw = bound ? Icalls.TextureWidth(tex) : 0f, th = bound ? Icalls.TextureHeight(tex) : 0f;
            int n = tw > 0f && th > 0f ? stretchX.Count * stretchY.Count : 0;
            var verts = new Vector3[n * 4]; var uv = new Vector2[n * 4]; var tris = new int[n * 6];
            int rot = (settings >> 2) & 0xF, q = 0;
            float px = info.Pivot.x, py = info.Pivot.y;
            for (int j = 0; j < stretchY.Count && n > 0; j++)
                for (int i = 0; i < stretchX.Count; i++, q++)
                {
                    var x = stretchX[i]; var y = stretchY[j];
                    for (int c = 0; c < 4; c++)
                    {
                        bool right = c == 1 || c == 2, top = c >= 2;
                        float vx = (right ? x.B : x.A) - px * sizeW, vy = (top ? y.B : y.A) - py * sizeH;
                        verts[q * 4 + c] = new Vector3(r.FlipX ? -vx : vx, r.FlipY ? -vy : vy, 0f);
                        // the sprite's own place there, through its texture binding (Sprites.RenderUvs)
                        float tx = ((right ? x.NB : x.NA) - px * natW) * u.x + u.y, ty = ((top ? y.NB : y.NA) - py * natH) * u.z + u.w;
                        if (rot == 1 || rot == 3) tx = 2f * (tr.x + tr.width * 0.5f) - tx;
                        if (rot == 2 || rot == 3) ty = 2f * (tr.y + tr.height * 0.5f) - ty;
                        uv[q * 4 + c] = new Vector2(tx / tw, ty / th);
                    }
                    int t = q * 6, v0 = q * 4;
                    tris[t] = v0; tris[t + 1] = v0 + 2; tris[t + 2] = v0 + 1; tris[t + 3] = v0; tris[t + 4] = v0 + 3; tris[t + 5] = v0 + 2;
                }
            z.Verts = verts; z.Uv = uv; z.Tris = tris;
            if (SpritesAsMeshes)
            {
                var u4 = new Vector4[uv.Length];
                for (int i = 0; i < uv.Length; i++) u4[i] = new Vector4(uv[i].x, uv[i].y, 0f, 0f);
                z.Mesh ??= new MeshData();
                z.Mesh.Vertices = verts; z.Mesh.Uv[0] = u4; z.Mesh.SubMeshes = new List<int[]> { tris }; z.Mesh.Version++;
            }
            return n > 0 ? z : null;
        }

        /// <summary>For the self-test: how many quads a sized sprite makes, and the box they cover.</summary>
        public static int SizedQuads(SpriteRenderer s, out Bounds box)
        {
            box = default;
            if (!(Objects.Of(s) is NSpriteRenderer r) || r.Sprite == null) return 0;
            var info = Sprites.Of(r.Sprite);
            var z = SizedOf(r, info, Sprites.RenderUvs(r.Sprite));
            if (z == null) return 0;
            box = new Bounds(z.Verts[0], Vector3.zero);
            foreach (var v in z.Verts) box.Encapsulate(v);
            return z.Tris.Length / 6;
        }
    }
}
