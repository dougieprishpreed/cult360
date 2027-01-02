using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Unity360.Engine;
using UnityEngine;

namespace Cult360.Player
{
    // Cult's Assembly-CSharp has global Clock, Platform and Tree types: the engine's win inside this namespace
    using Clock = Unity360.Engine.Clock;
    using Platform = Unity360.Engine.Platform;
    using Tree = Unity360.Engine.Tree;

    /// <summary>
    /// The 3D half of the console's frame (Scene3D): each camera's view into its target with its
    /// lights and fog (draw_env), its meshes once uploaded (mesh_data) and drawn by reference, its
    /// sprites with their own vertices (draw_mesh), then the UI items RenderList made for the same
    /// camera on top. console/u360_draw3d.inc reads the same slots.
    /// </summary>
    internal static unsafe partial class ConsoleHost
    {
        [DllImport("u360", EntryPoint = "mesh_data"), WasmImportLinkage]
        static extern void MeshDataImport(int id, int version, int n, Vector3* pos, Vector3* nrm, float* uv, Color32* col, int ni, int* idx);
        [DllImport("u360", EntryPoint = "draw_env"), WasmImportLinkage]
        static extern void DrawEnv(float* args);
        [DllImport("u360", EntryPoint = "draw_mesh"), WasmImportLinkage]
        static extern void DrawMesh(int* args);
        [DllImport("u360", EntryPoint = "mesh_weights"), WasmImportLinkage]
        static extern void MeshWeightsImport(int id, int n, int* bones, float* weights);
        [DllImport("u360", EntryPoint = "mesh_skin"), WasmImportLinkage]
        static extern void MeshSkin(int dst, int src, int bones, float* mats);

        sealed class Uploaded
        {
            public int Version = -1, WeightsVersion = -1;
            public int[] SubFirst, SubCount;
            // the last upload's buffers, filled again at every new version
            public int[] Idx; public float[] Uv;
        }
        static readonly Dictionary<int, Uploaded> uploaded = new Dictionary<int, Uploaded>();
        static float[] skinMats;

        /// <summary>
        /// The PS1 snap's world grid (cells a unit; 0 off), as PSXEffects does it in CloverPit (WORLD_SPACE_SNAPPING,
        /// _VertexSnappingDetail = vertexInaccuracy / 2 = 32): its shaders' vertices only, fixed in the world. Below 0: the
        /// game's global. The screen-space grid snapped every vertex anew as the view moved: posters, the photo on the
        /// desk and the patterns board flickered against what they lie on (rp07).
        /// </summary>
        public static float Snap = -1f;
        static readonly int snapDetailId = ShaderProps.Id("_VertexSnappingDetail"), culId = ShaderProps.Id("_Cul");
        static readonly Dictionary<Shader, bool> psxShaders = new Dictionary<Shader, bool>();
        static bool PsxSnapped(MaterialState ms)
        {
            var sh = ms?.Shader;
            if (sh == null) return false;
            if (!psxShaders.TryGetValue(sh, out bool psx)) psxShaders[sh] = psx = (Objects.Of(sh)?.Name ?? "").StartsWith("PSXEffects", StringComparison.Ordinal);
            return psx;
        }
        static float SnapGrid => Snap >= 0f ? Snap : ShaderProps.Globals.Floats.TryGetValue(snapDetailId, out var g) ? g : 0f;
        static readonly int vertexInaccuracyId = ShaderProps.Id("_VertexInaccuracy"), camPosFlagId = ShaderProps.Id("_CamPos");

        /// <summary>
        /// PS1Shader's WORLD_SPACE_SNAPPING grid, cells a unit, as its vertex shader (DXBC) has it: a step of detail / 2048,
        /// detail the material's _VertexInaccuracy, or the global _VertexSnappingDetail when that is negative (PSXEffects:
        /// vertexInaccuracy / 2, 32 in the room: 64 cells a unit; 207 of the room's materials ask 16, 24 ask 8). It was the
        /// global value as cells (32) for every material: twice to eight times coarser (rp09: decals and shadows
        /// flickering against what they lie on, charms wobbling in the trigger animation). 0: off.
        /// </summary>
        /// <summary>
        /// PS1Shader's depth offset: its pass has Offset [_Offset], 1, _Offset PSXEffects' polygonInaccuracy (2 in the room;
        /// no material has its own), its slope term pushing each PS1 surface away from the eye by about two pixels' depth
        /// as Unity's Offset does (u360_mesh.vert, the console has no depth bias): the soft shadows and decals over PS1
        /// surfaces stay on top as the view moves. rp15 pulled toward the eye (for the desk polaroid): the slot machine's
        /// soft shadow on the desk and the "20%" painted by the magazines flickered (rp16). U360_PS1_OFFSET: the factor (0 off).
        /// </summary>
        static readonly int offsetId = ShaderProps.Id("_Offset");
        /// <summary>U360_TRACE_DRAW=name part (env.txt beside the XEX on the console): one line a frame for the first draw of a
        /// renderer whose name holds it, as handed to the host (rp15: the slot's TOTAL text missing on the console only).</summary>
        static readonly string traceDraw = Environment.GetEnvironmentVariable("U360_TRACE_DRAW");
        /// <summary>U360_TRACE_SKIN=name part: each frame such a skinned draw is posed, whether its bones moved, whether the
        /// pose was made again and its bones' matrices' translations (the trapdoor's leaves stayed shut on the console, rp16).</summary>
        static readonly string traceSkin = Environment.GetEnvironmentVariable("U360_TRACE_SKIN");
        static int traceDrawFrame = -1;
        /// <summary>U360_TRACE_MODES=1: with each DRAW3D line, the draws of those 300 frames by shader, kind, queue and flags
        /// (what ShaderFacts made of each shader: 4 blended, 8 additive, 1024 premultiplied, 2 cutout, 512 depth written).</summary>
        static readonly bool traceModes = Environment.GetEnvironmentVariable("U360_TRACE_MODES") == "1";
        static readonly Dictionary<(Shader, int, int, int), int> modeCounts = new Dictionary<(Shader, int, int, int), int>();
        static readonly float offsetOverride = float.TryParse(Environment.GetEnvironmentVariable("U360_PS1_OFFSET"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float oo) ? oo : -1f;
        static readonly Dictionary<Shader, bool> ps1Offset = new Dictionary<Shader, bool>();
        static float PolyOffset(MaterialState ms)
        {
            var sh = ms?.Shader;
            if (sh == null) return 0f;
            if (!ps1Offset.TryGetValue(sh, out bool has)) ps1Offset[sh] = has = (Objects.Of(sh)?.Name ?? "") == "PSXEffects/PS1Shader";
            if (!has) return 0f;
            if (offsetOverride >= 0f) return offsetOverride;
            return ShaderProps.Globals.Floats.TryGetValue(offsetId, out var g) && g > 0f ? g : 0f;
        }

        static float SnapCells(MaterialState ms)
        {
            if (Snap >= 0f) return Snap;
            float detail = ms != null && ms.Floats.TryGetValue(vertexInaccuracyId, out var mv) && mv >= 0f ? mv : SnapGrid;
            return detail > 0f ? 2048f / detail : 0f;
        }

        // U360_MESH_CHECK=1: counts the uploads whose triangles changed while their number stayed the same
        static readonly bool checkMesh = Environment.GetEnvironmentVariable("U360_MESH_CHECK") == "1";
        static long meshUploads; static int meshReindexed;

        static Uploaded Upload(MeshData d)
        {
            if (!uploaded.TryGetValue(d.Id, out var u)) uploaded[d.Id] = u = new Uploaded();
            if (u.Version == d.Version) return u;
            u.Version = d.Version;
            int n = d.Vertices.Length;
            int total = 0;
            for (int s = 0; s < d.SubMeshes.Count; s++) total += d.SubMeshes[s].Length;
            // Copied at every new version, as the uvs below: Mesh.SetTriangles writes a list of the same length into the
            // array it has (MeshData.Take), so an array that is still the same one can hold other triangles. Kept by the
            // array's identity, the Lamb's skeleton was drawn with the triangles of an earlier pose (run 17).
            int subs = d.SubMeshes.Count, len = Math.Max(1, total);
            var idx = u.Idx != null && u.Idx.Length == len ? u.Idx : new int[len];
            if (u.SubFirst == null || u.SubFirst.Length != subs) { u.SubFirst = new int[subs]; u.SubCount = new int[subs]; }
            int at = 0, moved = 0;
            for (int s = 0; s < subs; s++)
            {
                var from = d.SubMeshes[s];
                if (checkMesh && ReferenceEquals(idx, u.Idx) && u.SubFirst[s] == at && u.SubCount[s] == from.Length)
                    for (int i = 0; i < from.Length; i++) if (idx[at + i] != from[i]) moved++;
                u.SubFirst[s] = at; u.SubCount[s] = from.Length;
                Array.Copy(from, 0, idx, at, from.Length);
                at += from.Length;
            }
            u.Idx = idx;
            if (checkMesh)
            {
                meshUploads++;
                if (moved > 0 && ++meshReindexed <= 20)
                    Unity360.Engine.Log.Line($"MESH CHECK mesh {d.Id} v{d.Version}: {n} vertices, {total} indices, {moved} of them new in a list of the same length");
                if (meshUploads % 100000 == 0) Unity360.Engine.Log.Line($"MESH CHECK {meshUploads} uploads, {meshReindexed} with new triangles in a list of the same length");
            }
            float[] uv = null;
            var u0 = d.Uv[0];
            if (u0 != null && u0.Length >= n)
            {
                // filled again at every new version, the buffer kept: a canvas renderer's mesh takes new uvs into the same
                // array (MeshData.CopyInto), so a text changed at the same length ("30" -> "40", the ATM's deposit)
                // kept its old glyphs when the array's identity said the uvs were the same (rp06)
                uv = u.Uv != null && u.Uv.Length == n * 2 ? u.Uv : new float[n * 2];
                for (int i = 0; i < n; i++) { uv[i * 2] = u0[i].x; uv[i * 2 + 1] = u0[i].y; }
                u.Uv = uv;
            }
            var nrm = d.Normals != null && d.Normals.Length >= n ? d.Normals : null;
            var col = d.Colors != null && d.Colors.Length >= n ? d.Colors : null;
            fixed (Vector3* pp = d.Vertices)
            fixed (Vector3* np = nrm)
            fixed (float* up = uv)
            fixed (Color32* cp = col)
            fixed (int* ip = u.Idx)
                MeshDataImport(d.Id, d.Version, n, pp, np, up, cp, total, ip);
            u.WeightsVersion = -1;   // the host's copy was made again without them
            return u;
        }

        /// <summary>
        /// A skinned draw posed on the host (Scene3D.SkinOnHost): the bind-pose mesh uploaded with its bone weights once,
        /// its bones' matrices each frame, posed into the renderer's own mesh slot; that slot's id.
        /// </summary>
        sealed class LastPose { public float[] Mats = Array.Empty<float>(); public int Count = -1, Mesh = -1, MeshVersion = -1; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeshData, LastPose> lastPose = new System.Runtime.CompilerServices.ConditionalWeakTable<MeshData, LastPose>();

        static int PoseOnHost(Scene3D.Draw d, Uploaded u)
        {
            var md = d.Mesh;
            if (u.WeightsVersion != md.Version)
            {
                int n = md.Vertices.Length;
                var bones = new int[n * 4];
                var weights = new float[n * 4];
                var bw = md.BoneWeights;
                for (int i = 0; i < n && i < bw.Length; i++)
                {
                    var w = bw[i];
                    bones[i * 4] = w.boneIndex0; bones[i * 4 + 1] = w.boneIndex1; bones[i * 4 + 2] = w.boneIndex2; bones[i * 4 + 3] = w.boneIndex3;
                    weights[i * 4] = w.weight0; weights[i * 4 + 1] = w.weight1; weights[i * 4 + 2] = w.weight2; weights[i * 4 + 3] = w.weight3;
                }
                fixed (int* bp = bones) fixed (float* wp = weights) MeshWeightsImport(md.Id, n, bp, wp);
                u.WeightsVersion = md.Version;
            }
            long tp0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { return PoseSlot(d, md); }
            finally { parts[3] += System.Diagnostics.Stopwatch.GetTimestamp() - tp0; }
        }

        static int PoseSlot(Scene3D.Draw d, MeshData md)
        {
            var slot = d.Skin.PosedSlot;
            // once a frame per renderer (its submeshes and cameras draw the same pose); the slot's Version is its frame
            if (slot.Version != Clock.FrameCount)
            {
                slot.Version = Clock.FrameCount;
                var last0 = lastPose.GetValue(slot, _ => new LastPose());
                // no bone (nor the renderer) moved since the pose the slot holds: nothing to make or compare
                bool moved = d.Skin.BonesMoved();
                bool tr = traceSkin != null && d.Name != null && d.Name.Contains(traceSkin, StringComparison.Ordinal);
                if (!moved && last0.Mesh == md.Id && last0.MeshVersion == md.Version)
                {
                    if (tr) Unity360.Engine.Log.Line($"TRACE skin frame {Clock.FrameCount} {d.Name}: no bone moved, the slot's pose kept");
                    return slot.Id;
                }
                int nb = d.Skin.SkinMatrices(md, ref skinMats);
                // The same bones as the pose the slot holds (the reels' idle symbols, still charms): its vertices stay
                // (mesh_skin was 4% of host_native's room frame). A new source mesh version poses again.
                var last = lastPose.GetValue(slot, _ => new LastPose());
                int nf = nb * 12;
                bool same = last.Mesh == md.Id && last.MeshVersion == md.Version && last.Count == nf;
                if (same) for (int i = 0; i < nf; i++) if (last.Mats[i] != skinMats[i]) { same = false; break; }
                if (tr)
                {
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < nb && i < 6; i++) sb.Append($" [{skinMats[i * 12 + 3]:0.00} {skinMats[i * 12 + 7]:0.00} {skinMats[i * 12 + 11]:0.00} r{skinMats[i * 12 + 5]:0.00}]");
                    Unity360.Engine.Log.Line($"TRACE skin frame {Clock.FrameCount} {d.Name}: moved {moved} same {same} bones {nb} slot {slot.Id} mesh {md.Id} v{md.Version}:{sb}");
                }
                if (!same)
                {
                    fixed (float* sm = skinMats) MeshSkin(slot.Id, md.Id, nb, sm);
                    if (last.Mats.Length < nf) last.Mats = new float[nf];
                    Array.Copy(skinMats, last.Mats, nf);
                    last.Count = nf; last.Mesh = md.Id; last.MeshVersion = md.Version;
                }
            }
            return slot.Id;
        }

        static readonly int cutoffId3 = ShaderProps.Id("_Cutoff"), cutoutThresholdId = ShaderProps.Id("_CutoutThreshold");

        static readonly Dictionary<Shader, bool> ps1Shaders = new Dictionary<Shader, bool>();
        static bool IsPs1(MaterialState ms)
        {
            var sh = ms?.Shader;
            if (sh == null) return false;
            if (!ps1Shaders.TryGetValue(sh, out bool ps1)) ps1Shaders[sh] = ps1 = (Objects.Of(sh)?.Name ?? "").StartsWith("PSXEffects/PS1Shader", StringComparison.Ordinal);
            return ps1;
        }

        /// <summary>
        /// The alpha below which a cut-out material's texels are dropped: Unity's _Cutoff, but PS1Shader's CUTOUT drops
        /// alpha at or below _CutoutThreshold (its pixel shader: discard if threshold >= alpha; Mat Alarm's 0 drops only
        /// the clear texels), half a step up so the console's "below" test matches.
        /// </summary>
        public static float Cutoff(MaterialState ms)
        {
            if (ms == null) return 0.5f;
            if (IsPs1(ms) && ms.Floats.TryGetValue(cutoutThresholdId, out var th)) return th + 0.5f / 255f;
            return ms.Floats.TryGetValue(cutoffId3, out var co) ? co : 0.5f;
        }

        /// <summary>A PS1Shader material whose ZWrite [_ZWrite] is off (its pass takes ZWrite from the property).</summary>
        /// <summary>
        /// A blended material whose shader writes depth by its _ZWrite (Standard, Particles/Standard, PS1Shader: the
        /// ticket machine's, rp06). Sprites/, UI/, legacy particle and TextMesh Pro shaders have ZWrite Off fixed, whatever
        /// float a material kept from an earlier shader: the slot symbols' sparkles (Mat Shine Particles, Sprites/Default
        /// with a stray _ZWrite 1) hid the diamonds behind their quads as black squares (rp11).
        /// </summary>
        public static bool BlendWritesDepth(MaterialState ms)
        {
            if (ms?.Shader == null || !ms.Floats.TryGetValue(zWriteId, out var zw) || zw < 0.5f) return false;
            if (!zWriteShaders.TryGetValue(ms.Shader, out bool reads))
            {
                string n = Objects.Of(ms.Shader)?.Name ?? "";
                reads = !(n.StartsWith("Sprites/", StringComparison.Ordinal) || n.StartsWith("UI/", StringComparison.Ordinal)
                    || n.StartsWith("Legacy Shaders/Particles", StringComparison.Ordinal) || n.StartsWith("Mobile/Particles", StringComparison.Ordinal)
                    || n.StartsWith("Particles/Alpha", StringComparison.Ordinal) || n.StartsWith("Particles/Additive", StringComparison.Ordinal)
                    || n.StartsWith("TextMeshPro", StringComparison.Ordinal));
                zWriteShaders[ms.Shader] = reads;
            }
            return reads;
        }
        static readonly Dictionary<Shader, bool> zWriteShaders = new Dictionary<Shader, bool>();

        public static bool NoDepthWrite(MaterialState ms) => IsPs1(ms) && ms.Floats.TryGetValue(zWriteId, out var z) && z < 0.5f;
        static readonly Dictionary<Shader, int> shaderKind = new Dictionary<Shader, int>();

        /// <summary>1 lit, 8 additive (per shader name).</summary>
        static readonly int zWriteId = ShaderProps.Id("_ZWrite");

        static int ShaderFlags(Shader s)
        {
            if (s == null) return 0;
            if (shaderKind.TryGetValue(s, out int k)) return k;
            string n = Objects.Of(s)?.Name ?? "";
            k = 0;
            if (n.StartsWith("PSXEffects", StringComparison.Ordinal) || n == "Standard" || n.StartsWith("Legacy Shaders/Diffuse", StringComparison.Ordinal)
                || n.StartsWith("Legacy Shaders/VertexLit", StringComparison.Ordinal) || n.StartsWith("ProBuilder6/Standard", StringComparison.Ordinal))
                k |= 1;
            if (n.Contains("Additive") || n.EndsWith("/Add", StringComparison.Ordinal)) k |= 8;
            if (n == "Effects/AlphaTowardsCamera_Additive") k |= 65536;
            if (n.StartsWith("TextMeshPro/Distance", StringComparison.Ordinal) || n.StartsWith("TextMeshPro/Mobile/Distance", StringComparison.Ordinal)) k |= 32;
            if (Effects.ModeOf(s) == Effects.Particle) k |= 32768;
            if (GoopFx.Is(s) || TrailFx.Is(s)) k |= 32768 | 1073741824;
            if (n == "KeyArt/Candles") k |= 536870912;   // (the glue draws it twice: flame.frag)
            shaderKind[s] = k;
            return k;
        }

        /// <summary>
        /// Flags from the shader's own render state (ShaderFacts, tools/convert_shaders.py): RenderType TransparentCutout
        /// clips by alpha at the material's _Cutoff (2: Cult of the Lamb's UberShader, its props and sprites drawn as
        /// meshes, opaque in the Geometry queue); a pass that blends (4), adding (8: One or SrcAlpha onto One) or
        /// premultiplied (1024: One, OneMinusSrcAlpha: Spine's skeletons, unless _STRAIGHT_ALPHA_INPUT); a blended pass
        /// writing depth (512). Run 10's menu without them: the Lamb's parts, the candles and the sigil behind the Lamb
        /// drew their atlases' clear texels as black boxes, the floating motes as black squares.
        /// </summary>
        static int FactFlags(MaterialState ms)
        {
            var sf = ShaderFacts.Of(ms.Shader);
            if (sf == null) return 0;
            int k = sf.Cutout ? 2 : 0;
            int src = sf.SrcBlend(ms), dst = sf.DstBlend(ms);
            // opaque without a depth write (16384: mode 50): the Spriteshape ground shapes, laid over each other by their
            // sorting orders alone: written, the shapes in one plane fought for each row of pixels (run 17's black strip)
            if (src == 1 && dst == 0) return sf.ZWrite(ms) == 0 ? k | 16384 : k;
            if (src < 0 || dst < 0) return k;   // not known
            k |= 4;
            if (dst == 1) k |= 8;
            else if (src == 1 && dst == 10 && PremultipliedTextures(ms)) k |= 1024;
            if (sf.ZWrite(ms) == 1) k |= 512;
            return k;
        }

        /// <summary>
        /// One, OneMinusSrcAlpha with textures premultiplied already: Spine's skeleton shaders (unless the material's
        /// _STRAIGHT_ALPHA_INPUT) and Particles/Alpha Blended Premultiply. Most of the game's 87 One/OneMinusSrcAlpha
        /// shaders premultiply in their own fragment code (UI/Default, Sprites/Default, TextMesh Pro, Amplify's sprite
        /// shaders): their textures are straight, so mode 46 would add their clear texels' colour (a soft glow drawn as
        /// a solid rectangle).
        /// </summary>
        static bool PremultipliedTextures(MaterialState ms)
        {
            if (!premulShaders.TryGetValue(ms.Shader, out bool pm))
            {
                string n = Objects.Of(ms.Shader)?.Name ?? "";
                pm = n.StartsWith("Spine/", StringComparison.Ordinal) || n.Contains("Skeleton", StringComparison.Ordinal)
                    || n == "Legacy Shaders/Particles/Alpha Blended Premultiply";
                premulShaders[ms.Shader] = pm;
            }
            return pm && !ms.Keywords.Contains("_STRAIGHT_ALPHA_INPUT");
        }
        static readonly Dictionary<Shader, bool> premulShaders = new Dictionary<Shader, bool>();

        /// <summary>Its shader's blend is fixed (or set) to replace: One, Zero.</summary>
        static bool KnownOpaque(MaterialState ms)
        {
            var sf = ShaderFacts.Of(ms.Shader);
            return sf != null && sf.SrcBlend(ms) == 1 && sf.DstBlend(ms) == 0;
        }

        static void Env(Scene3D.View v, float* e)
        {
            var amb = Scene3D.AmbientLinear;   // linear, as the lights (u360_draw3d.inc)
            e[0] = amb.r; e[1] = amb.g; e[2] = amb.b;
            ((uint*)e)[3] = !Scene3D.FogOn ? 0u : Scene3D.FogMode == FogMode.Linear ? 1u : Scene3D.FogMode == FogMode.Exponential ? 2u : 3u;
            e[4] = Scene3D.FogStart; e[5] = Scene3D.FogEnd; e[6] = Scene3D.FogDensity;
            e[7] = Scene3D.FogColor.r; e[8] = Scene3D.FogColor.g; e[9] = Scene3D.FogColor.b;
            int n = Math.Min(8, v.Lights.Count);
            ((uint*)e)[10] = (uint)n;
            for (int i = 0; i < n; i++)
            {
                var l = v.Lights[i];
                var t = l.GameObject.Transform;
                float* o = e + 11 + i * 12;
                if (l.Type == LightType.Directional)
                {
                    var d = -(t.Rotation * Vector3.forward);
                    o[0] = 1; o[1] = d.x; o[2] = d.y; o[3] = d.z;
                }
                else
                {
                    var p = t.Position;
                    o[0] = l.Type == LightType.Spot ? 0 : 2; o[1] = p.x; o[2] = p.y; o[3] = p.z;
                }
                var lc = Scene3D.LightLinear(l);
                o[4] = lc.r; o[5] = lc.g; o[6] = lc.b;
                o[7] = l.Range;
            }
            *(Matrix4x4*)(e + 107) = v.Proj * v.ViewM;   // column-major, as the draws' matrices
            // the snap grid's anchor, as PS1Shader's DXBC has it: (_WorldSpaceCameraPos + 100 * unity_CameraToWorld's z
            // column) * _CamPos, a point 100 units ahead of the camera (PSXEffects' camSnapping), else the world's origin.
            // Without the forward term the grid never moved at the desk: the polaroid there (snapped to 3.750) stayed
            // under the shelf's soft shadow (3.752) and showed black; the game's grid moves as the view turns, the
            // flicker the original has around the polaroids (rp13).
            float cp = ShaderProps.Globals.Floats.TryGetValue(camPosFlagId, out var cpv) ? cpv : 0f;
            var anchor = cp != 0f ? (v.Eye + v.Camera.GameObject.Transform.Rotation * Vector3.forward * 100f) * cp : Vector3.zero;
            e[123] = anchor.x; e[124] = anchor.y; e[125] = anchor.z;
            // PS1Shader's depth offset (Offset [_Offset], 1): the eye and the angle a pixel of this view spans (perspective
            // views; 0: none), for the vertices' pull toward the eye (u360_mesh.vert)
            e[126] = v.Eye.x; e[127] = v.Eye.y; e[128] = v.Eye.z;
            eyeAt = v.Eye;
            float ph = v.Pixel.height > 0 ? v.Pixel.height : 720f;
            e[129] = v.Camera != null && !v.Camera.Ortho && v.Proj.m11 > 1e-6f ? 2f / (v.Proj.m11 * ph) : 0f;
            SceneLook.Env(v, e + EnvScene, v.Target == null && !v.Graded && !v.Styled, v.Graded ? PictureScale : 1f);
            DrawEnv(e);
        }

        // U360_HOST_CHECK=1 (PC): what was kept for a sprite's draw against the same worked out again
        static readonly bool checkHost = Environment.GetEnvironmentVariable("U360_HOST_CHECK") == "1";
        static long hostChecked; static int hostWrong;

        // from 52: the particle shader's values, or the scene program's (SceneLook) (u360_draw3d.inc)
        const int MeshSlots = 52 + (ParticleFx.Slots > SceneLook.Size ? ParticleFx.Slots : SceneLook.Size);
        const int EnvScene = 11 + 8 * 12 + 16 + 3 + 4;   // the scene program's 32 values of a view (SceneLook.Env)

        static void WorldRows(in Matrix4x4 w, float* f)
        {
            f[22] = w.m00; f[23] = w.m01; f[24] = w.m02; f[25] = w.m03;
            f[26] = w.m10; f[27] = w.m11; f[28] = w.m12; f[29] = w.m13;
            f[30] = w.m20; f[31] = w.m21; f[32] = w.m22; f[33] = w.m23;
        }

        /// <summary>Draws into the ground's map only (what stands outside the picture with its shadow in it): GroundMap.</summary>
        static bool castOnly;

        static void Draw3D(Scene3D.Draw d, Matrix4x4 vp, int* a)
        {
            var f = (float*)a;
            int tex = -1;
            if (d.Texture is RenderTexture drt && !Effects.WasDrawn(drt)) return;   // never drawn into: transparent
            if (d.Texture != null && (tex = TextureId(d.Texture)) < 0) tex = -1;
            if (d.Kind >= 6) { LightShape(d, tex, in vp, a); return; }
            // a kept sprite's draw (Scene3D.KeptSprite): all but its place on the screen and its colour as it was worked out
            bool ready = d.Stamp != 0 && d.HostStamp == d.Stamp && d.Host[3] == tex && d.HostMeshVersion == d.Mesh.Version;
            if (ready && traceDraw == null && !traceModes && !checkHost)
            {
                MathX.Mul(in vp, in d.World, out var kmvp);
                fixed (int* k = d.Host)
                {
                    var kf = (float*)k;
                    *(Matrix4x4*)(kf + 6) = kmvp;
                    if (d.Moves) WorldRows(d.World, kf);
                    kf[34] = d.Color.r; kf[35] = d.Color.g; kf[36] = d.Color.b; kf[37] = d.Color.a;
                    if (d.Mat?.Look is SceneLook kl && kl.Crowd) CrowdFill(kl, d, kf);
                    DrawMesh(k);
                }
                return;
            }
            var ms = d.Mat;
            int flags;
            if (ms == null) flags = ShaderFlags(null);
            else if (ms.HostFlagsVersion == ms.Version && ReferenceEquals(ms.HostFlagsShader, ms.Shader)) flags = ms.HostFlags;
            else
            {
                flags = ShaderFlags(ms.Shader);
                if (ms.Keywords.Contains("CUTOUT") || ms.Keywords.Contains("_ALPHATEST_ON")) flags |= 2;
                flags |= FactFlags(ms);
                ms.HostFlags = flags; ms.HostFlagsVersion = ms.Version; ms.HostFlagsShader = ms.Shader;
            }
            // opaque by its shader whatever the queue (a material's own: Unity's queue orders the draws, its shader blends them)
            if (d.Queue >= 2500 && !(ms != null && KnownOpaque(ms))) flags |= 4;
            // a blended material that writes depth (_ZWrite 1: the ticket machine's): its own mode, else the wall shadow
            // behind it came through it (rp06)
            if ((flags & 12) == 4 && BlendWritesDepth(ms)) flags |= 512;
            if (d.Kind == 1 || d.Kind == 2) flags = (flags & ~(1 | 512)) | 4;   // sprites and canvas meshes: unlit, blended
            // a world-space canvas showing a camera's render texture (the slot screen): its texels premultiplied already
            // (mode 46, meshpremul.frag), as Unity's linear-space render texture comes out of UI/Default
            if (d.Kind == 2 && d.Texture is RenderTexture && (flags & 40) == 0) flags |= 1024;
            if (d.Kind == 4) flags = 0;   // an outline hull: unlit, opaque, its front faces culled (below)
            if (d.Pass == 1) flags = 4096;   // Quick Outline's mask: the stencil marked, nothing drawn (mode 47)
            if (d.Pass == 2) flags = 8192;   // its fill: on top where the mask is not, blended, both faces (mode 48)
            if (d.Kind == 5) flags &= ~1;   // a line: unlit (its quads carry no normals)
            // an opaque PS1Shader material not writing depth (_ZWrite 0, Mat Alarm): mode 50; the siren's bulb and reflector,
            // drawn after its dome, show over it (rp08: the dome was solid orange)
            if ((flags & 12) == 0 && (d.Kind == 0 || d.Kind == 3) && d.Pass == 0 && NoDepthWrite(ms)) flags |= 16384;
            if (d.Texture != null && Icalls.PointFiltered(d.Texture)) flags |= 64;   // sampled nearest (u360_item.filter)
            // meshes' and canvas meshes' textures repeat as their wrap modes say (Unity's default): the alarm siren's dome took
            // one texel of its atlas through the console's clamping samplers, the LED line's scanlines (a RawImage of uv
            // height 2) one row over the letters' tops (rp06); sprites stay clamped (sprite pages)
            if (d.Texture != null && d.Kind != 1 && d.Kind != 4 && (flags & 32) == 0) flags |= Icalls.RepeatBits(d.Texture) << 7;   // 128 U, 256 V
            var color = d.Color;
            if ((flags & 32768) != 0)
            {
                bool goop = (flags & 1073741824) != 0;
                flags &= ~1073741824;
                if (d.Pass != 0 || d.Kind == 4 || !(goop ? GoopFx.Is(ms.Shader) ? GoopFx.Fill(ms, a + 52, textureIds, new Vector3(d.World.m03, d.World.m13, d.World.m23)) : TrailFx.Fill(ms, a + 52, textureIds) : ParticleFx.Fill(ms, a + 52, textureIds))) flags &= ~32768;
                else
                {
                    flags = 32768 | 4 | (flags & 448) | (ParticleFx.WritesDepth(ms) ? 512 : 0);
                    if (d.Kind != 1 && d.Kind != 2) color = ParticleFx.Without(ms, color);   // (sprites' and canvas meshes' colours come without it)
                }
            }
            // the game's scene shaders (SceneLook): their own program, with the room's light and the fades
            var look = d.Mesh != null && d.Pass == 0 && (d.Kind == 0 || d.Kind == 1 || d.Kind == 3) && (flags & (32 | 32768 | 65536)) == 0 ? SceneLook.Of(ms) : null;
            if (look != null)
            {
                flags = look.Flags | (flags & 448);
                // what casts the sun's shadow: the glue draws it again from above (GroundMap)
                if (castOnly) flags |= 67108864;
                else if (d.Cast != 0 && d.Cast != 255 && look.Opaque && look.Lit) flags |= 33554432;
                fixed (float* lv = look.V) for (int i = 0; i < SceneLook.Size; i++) a[52 + i] = ((int*)lv)[i];
                f[60] = d.Fill.r; f[61] = d.Fill.g; f[62] = d.Fill.b; f[63] = d.Fill.a;
                if (look.Crowd) CrowdFill(look, d, f);
            }
            else if (d.Kind == 5 && (flags & 8) == 0 && SceneLook.Of(ms) is SceneLook pl && pl.Lit)
            {
                var li = SceneLook.Facing;   // particles and lines of a lit shader: the light on what faces the camera
                color = new Color(color.r * li.r, color.g * li.g, color.b * li.b, color.a);
            }
            if ((d.Kind == 5 || d.Kind == 0) && d.Pass == 0 && OverlayBlended(ms))
            {
                flags = 8388608 | (flags & 448);
                // _TintColor (the shader has no _Color); a particle drawn with a mesh has its own colour in the draw's, quads in their corners
                if (ms.Vectors.TryGetValue(tintColorId, out var otc)) color = d.Kind == 0 ? (Color)otc * d.Color : (Color)otc;
            }
            Matrix4x4 mvp;
            if (d.HasMvp) mvp = d.Mvp; else MathX.Mul(in vp, in d.World, out mvp);
            if ((flags & 65536) != 0) { LightRay(d, ms, tex, flags, in mvp, a); return; }
            a[0] = 0; a[1] = 0; a[2] = 0; a[3] = tex;
            f[5] = Cutoff(ms);
            // column-major, as Matrix4x4 lays out its fields (m00 m10 m20 m30 m01 ...): copied whole
            *(Matrix4x4*)(f + 6) = mvp;
            WorldRows(d.World, f);
            f[34] = color.r; f[35] = color.g; f[36] = color.b; f[37] = color.a;
            f[38] = (d.Kind == 0 || d.Kind == 3 || d.Kind == 4) && PsxSnapped(ms) ? SnapCells(ms) : 0f;
            f[43] = (d.Kind == 0 || d.Kind == 3) && d.Pass == 0 ? PolyOffset(ms) : 0f;
            if ((flags & 32) == 0) { f[40] = d.Fill.r; f[41] = d.Fill.g; f[42] = d.Fill.b; }   // the fill (cut out draws, meshcut.frag); SDF text's own fields below
            f[44] = (flags & 32) == 0 ? d.Fill.a : 0f;
            a[39] = d.Kind == 4 && d.Pass == 0 ? 2 : 0;   // cull: the old hull's front faces
            // a PS1Shader material culling faces (keyword BFC, Cull [_Cul]: Unity's 1 front, 2 back): the alarm siren's dome
            // hid its light behind its own back faces (rp07)
            if ((d.Kind == 0 || d.Kind == 3) && d.Pass == 0 && ms != null && ms.Keywords.Contains("BFC") && ms.Floats.TryGetValue(culId, out var cul))
                a[39] = cul >= 1.5f ? 1 : cul >= 0.5f ? 2 : 0;
            if (traceDraw != null && d.Name != null && d.Name.Contains(traceDraw, StringComparison.Ordinal) && (Unity360.Engine.Clock.FrameCount >= traceDrawFrame + 60 || Unity360.Engine.Clock.FrameCount < traceDrawFrame))
            {
                traceDrawFrame = Unity360.Engine.Clock.FrameCount;
                Unity360.Engine.Log.Line($"TRACE draw frame {traceDrawFrame} {d.Name}: kind {d.Kind} pass {d.Pass} queue {d.Queue} flags {flags} tex {tex} ({d.Texture?.name} {d.Texture?.width}x{d.Texture?.height}) "
                    + $"colour {f[34]:0.00},{f[35]:0.00},{f[36]:0.00},{f[37]:0.00} cutoff {f[5]:0.000} mesh {(d.Mesh != null ? d.Mesh.Vertices.Length + " verts v" + d.Mesh.Version : "own " + (d.Vertices?.Length ?? 0))} "
                    + $"distance {Math.Sqrt(d.Distance):0.00} order {d.SortLayer}/{d.SortOrder}/{d.Sequence} snap {f[38]} offset {f[43]}");
            }
            if (traceModes)
            {
                var mk = (ms?.Shader, d.Kind, d.Queue, flags);
                modeCounts.TryGetValue(mk, out int mc);
                modeCounts[mk] = mc + 1;
            }
            if (d.Mesh != null)
            {
                var u = Upload(d.Mesh);
                if (d.SubMesh >= u.SubFirst.Length) return;
                a[0] = d.Skin != null ? PoseOnHost(d, u) : d.Mesh.Id; a[1] = u.SubFirst[d.SubMesh]; a[2] = u.SubCount[d.SubMesh];
                a[4] = flags;
                if ((flags & 32) != 0) SdfDraw(d, mvp, a, f, false);
                else
                {
                    DrawMesh(a);
                    if (ready && checkHost)
                    {
                        hostChecked++;
                        if (look != null && look.Crowd) fixed (int* hk = d.Host) CrowdFill(look, d, (float*)hk);   // as the kept draw does, above
                        for (int i = 0; i < (look != null ? 52 + SceneLook.Size : 46); i++)   // but the matrix and the colour, written for each draw
                            if ((i < 6 || i > (d.Moves ? 33 : 21)) && (i < 34 || i > 37) && (i < 46 || i > 51) && d.Host[i] != a[i] && ++hostWrong <= 40)
                                Unity360.Engine.Log.Line($"HOST DRAW WRONG {d.Name}: slot {i} kept {d.Host[i]:x} now {a[i]:x}");
                        if (hostChecked % 1000000 == 0) Unity360.Engine.Log.Line($"HOST DRAW {hostChecked} checked, {hostWrong} wrong");
                    }
                    if (d.Stamp != 0 && (flags & 32768) == 0)   // (the particle shader's values move with the time)
                    {
                        int slots = look != null ? 52 + SceneLook.Size : 52;
                        if (d.Host == null || d.Host.Length < slots) d.Host = new int[slots];
                        for (int i = 0; i < slots; i++) d.Host[i] = a[i];
                        d.HostStamp = d.Stamp; d.HostMeshVersion = d.Mesh.Version;
                    }
                }
                return;
            }
            if (d.Vertices == null || d.Triangles == null || d.Triangles.Length == 0) return;
            a[4] = flags | 16;
            a[46] = d.Vertices.Length; a[50] = d.Triangles.Length;
            fixed (Vector3* p = d.Vertices)
            fixed (Vector2* uv = d.Uv)
            fixed (Color32* c = d.Colors)
            fixed (int* t = d.Triangles)
            {
                a[47] = (int)p; a[48] = (int)uv; a[49] = (int)c; a[51] = (int)t;
                if ((flags & 32) != 0) SdfDraw(d, mvp, a, f, true);
                else DrawMesh(a);
            }
        }

        static readonly int timeOfDayId = ShaderProps.Id("_TimeOfDayColor"), lightColorId = ShaderProps.Id("_LightColor"), useTimeOfDayId = ShaderProps.Id("_UseTimeOfDayColor"),
            transitionId = ShaderProps.Id("_TransitionDistance"), fallOffId = ShaderProps.Id("_FallOff"), maxAlphaId = ShaderProps.Id("_MaxAlphaClamp");
        static Vector2[] rayUv = new Vector2[8];
        static Color32[] rayColors = new Color32[8];

        /// <summary>
        /// Effects/AlphaTowardsCamera_Additive (the rooms' god rays, large quads floating among the trees): a corner's share is
        /// clamp((1 - min(1, (its distance from the camera / _TransitionDistance) ^ _FallOff)) x the particle's alpha, 0,
        /// _MaxAlphaClamp), and it counts twice, as the colour and as the alpha that scales it onto the picture; the tint is
        /// the lighting's _TimeOfDayColor (or the material's _LightColor), its alpha too. Worked out for each corner here; the
        /// texel's alpha to the third power in meshray.frag (mode 55). Drawn as plain additive before: a ray drifting past the
        /// camera swept the first room as a white wedge.
        /// </summary>
        static void LightRay(Scene3D.Draw d, MaterialState ms, int tex, int flags, in Matrix4x4 mvp, int* a)
        {
            var at = d.Mesh != null ? d.Mesh.Vertices : d.Vertices;
            var tris = d.Mesh != null ? (d.SubMesh < d.Mesh.SubMeshes.Count ? d.Mesh.SubMeshes[d.SubMesh] : null) : d.Triangles;
            if (at == null || at.Length == 0 || tris == null || tris.Length == 0) return;
            var from = d.Mesh != null ? d.Mesh.Colors : d.Colors;
            if (from != null && from.Length != at.Length) from = null;
            float F(int id, float def) => ms != null && ms.Floats.TryGetValue(id, out float v) ? v : def;
            float reach = Math.Max(1e-3f, F(transitionId, 0.08f)), fall = F(fallOffId, 0f), most = F(maxAlphaId, 0.5f), own = F(useTimeOfDayId, 0f);
            var day = ShaderProps.Globals.Vectors.TryGetValue(timeOfDayId, out var g) ? g : default;
            var light = ms != null && ms.Vectors.TryGetValue(lightColorId, out var l) ? l : default;
            var tint = day + (light - day) * own;
            float r = d.Color.r * tint.x * tint.w, gr = d.Color.g * tint.y * tint.w, b = d.Color.b * tint.z * tint.w;
            int n = at.Length;
            if (rayColors.Length < n) { rayColors = new Color32[n]; rayUv = new Vector2[n]; }
            bool shows = false;
            for (int i = 0; i < n; i++)
            {
                var c = from != null ? from[i] : new Color32(255, 255, 255, 255);
                float va = d.Color.a * c.a / 255f, dist = (d.World.MultiplyPoint3x4(at[i]) - eyeAt).magnitude;
                float x = 1f - Math.Min(1f, MathF.Pow(Math.Max(1e-3f, dist) / reach, fall));
                x = Math.Min(Math.Max(x * va, 0f), most);
                float k = x * x * va;   // the vertex's alpha a third time with the texel's
                var o = new Color32((byte)(Mathf.Clamp01(r * k * c.r / 255f) * 255f + 0.5f), (byte)(Mathf.Clamp01(gr * k * c.g / 255f) * 255f + 0.5f),
                    (byte)(Mathf.Clamp01(b * k * c.b / 255f) * 255f + 0.5f), 255);
                shows |= (o.r | o.g | o.b) != 0;
                rayColors[i] = o;
            }
            if (!shows) return;
            if (d.Mesh != null)
            {
                var u0 = d.Mesh.Uv[0];
                for (int i = 0; i < n; i++) rayUv[i] = u0 != null && i < u0.Length ? new Vector2(u0[i].x, u0[i].y) : default;
            }
            var f = (float*)a;
            for (int i = 0; i < 52; i++) a[i] = 0;
            a[3] = tex; a[4] = 65536 | 16 | 8 | (flags & 448);   // (8: fog fades it to nothing)
            *(Matrix4x4*)(f + 6) = mvp;
            f[34] = f[35] = f[36] = f[37] = 1f;
            var w = d.World;
            float det = w.m00 * (w.m11 * w.m22 - w.m12 * w.m21) - w.m01 * (w.m10 * w.m22 - w.m12 * w.m20) + w.m02 * (w.m10 * w.m21 - w.m11 * w.m20);
            a[39] = d.Mesh != null ? 0 : det < 0f ? 2 : 1;   // Cull Back, turned round for a mirrored ray; a particle's mesh as it turns
            a[46] = n; a[50] = tris.Length;
            fixed (Vector3* p = at)
            fixed (Vector2* uv = d.Mesh != null ? rayUv : d.Uv)
            fixed (Color32* c = rayColors)
            fixed (int* t = tris)
            {
                a[47] = (int)p; a[48] = (int)uv; a[49] = (int)c; a[51] = (int)t;
                DrawMesh(a);
            }
        }

        /// <summary>
        /// TextMesh Pro's distance-field text in the scene (u360_draw3d.inc, meshsdf.frag): its edge in the cutoff (5), its
        /// sharpness (40), an underlay's uv offset (41/42). An underlay first, a draw of its own (flags 2048: its colour
        /// alone), then the face in the face colour (TmpSdf).
        /// </summary>
        static void SdfDraw(Scene3D.Draw d, Matrix4x4 mvp, int* a, float* f, bool own)
        {
            var p = TmpSdf.Of(d.Mat);
            f[40] = d.Vertices != null && d.Uv != null ? TmpSdf.Sharpness3D(d.Vertices, d.Uv, d.Texture, mvp, viewW, viewH, p)   // canvas meshes carry both
                : TmpSdf.Sharpness3D(d.Mesh, d.Texture, mvp, viewW, viewH, p);
            var c = d.Color;
            if (p.Underlay)
            {
                f[34] = p.Under.r; f[35] = p.Under.g; f[36] = p.Under.b; f[37] = p.Under.a * c.a;
                f[5] = p.UnderEdge; f[41] = p.UnderOffset.x; f[42] = p.UnderOffset.y;
                a[4] |= 2048;
                DrawMesh(a);
                a[4] &= ~2048;
            }
            f[34] = p.Face.r * c.r; f[35] = p.Face.g * c.g; f[36] = p.Face.b * c.b; f[37] = p.Face.a * c.a;
            f[5] = p.FaceEdge; f[41] = 0f; f[42] = 0f;
            DrawMesh(a);
        }

        // ---- Cult of the Lamb's light shapes and colour grade ----
        static readonly int tintColorId = ShaderProps.Id("_TintColor");
        static readonly Dictionary<Shader, bool> overlays = new Dictionary<Shader, bool>();
        /// <summary>BlendModes' particles over a grab of the screen, in its Overlay mode (the intro's and the key rooms' god rays).</summary>
        static bool OverlayBlended(MaterialState ms)
        {
            if (ms?.Shader == null) return false;
            if (!overlays.TryGetValue(ms.Shader, out bool o)) overlays[ms.Shader] = o = (Objects.Of(ms.Shader)?.Name ?? "").StartsWith("Hidden/BlendModes/ParticlesAdditive", StringComparison.Ordinal);
            return o;
        }

        static void CrowdFill(SceneLook look, Scene3D.Draw d, float* f)
        {
            float x = d.World.m03 - eyeAt.x, y = d.World.m13 - eyeAt.y, z = d.World.m23 - eyeAt.z;
            var c = look.CrowdColor(MathF.Sqrt(x * x + y * y + z * z));
            f[60] = c.r; f[61] = c.g; f[62] = c.b; f[63] = 1f;
        }

        /// <summary>A lamp's glowing ball (kind 6: u360_volume.vert, its own values from slot 52) or a pool of light (kind 7).</summary>
        static void LightShape(Scene3D.Draw d, int tex, in Matrix4x4 vp, int* a)
        {
            var f = (float*)a;
            for (int i = 0; i < 52 + SceneLook.Size; i++) a[i] = 0;
            a[3] = tex;
            f[34] = d.Color.r; f[35] = d.Color.g; f[36] = d.Color.b; f[37] = d.Color.a;
            if (d.Kind >= 7)
            {
                *(Matrix4x4*)(f + 6) = vp;
                a[4] = d.Kind == 7 ? 2097152 | 16 : 268435456 | 16 | (d.Pass == 1 ? 4 : 0);
                if (d.Kind == 8) for (int i = 34; i < 38; i++) f[i] *= 0.5f;   // (past 1: decal.frag doubles it)
                a[46] = d.Vertices.Length; a[50] = d.Triangles.Length;
                fixed (Vector3* p = d.Vertices)
                fixed (Vector2* uv = d.Uv)
                fixed (int* t = d.Triangles)
                {
                    a[47] = (int)p; a[48] = (int)uv; a[51] = (int)t;
                    DrawMesh(a);
                    if (d.Kind == 8 && d.Pass == 1) { a[4] = 268435456 | 16 | 2; DrawMesh(a); }
                }
                return;
            }
            MathX.Mul(in vp, in d.World, out var mvp);
            *(Matrix4x4*)(f + 6) = mvp;
            ref readonly var w = ref d.World;
            f[22] = w.m00; f[23] = w.m01; f[24] = w.m02; f[25] = w.m03;
            f[26] = w.m10; f[27] = w.m11; f[28] = w.m12; f[29] = w.m13;
            f[30] = w.m20; f[31] = w.m21; f[32] = w.m22; f[33] = w.m23;
            var eye = d.World.inverse.MultiplyPoint3x4(eyeAt);
            f[52] = eye.x; f[53] = eye.y; f[54] = eye.z; f[55] = d.Fill.r;
            f[56] = eyeAt.z; f[57] = d.Fill.g;
            a[4] = d.Fill.g > 0.5f ? 524288 : 1048576;
            a[39] = 1;
            var u = Upload(d.Mesh);
            if (d.SubMesh >= u.SubFirst.Length) return;
            a[0] = d.Mesh.Id; a[1] = u.SubFirst[d.SubMesh]; a[2] = u.SubCount[d.SubMesh];
            DrawMesh(a);
        }

        static readonly Vector3[] allOver = { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f) };
        static readonly int[] quadTris = { 0, 2, 1, 1, 2, 3 };
        static readonly Vector2[] quadUv = { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) };
        static readonly Vector2[] quadAt = new Vector2[4];

        /// <summary>The light shapes into the graded picture's alpha (the game's mask texture's red): nothing first, then each added.</summary>
        static void EmptyAlpha(int* m)
        {
            var f = (float*)m;
            for (int i = 0; i < 52; i++) m[i] = 0;
            f[6] = f[11] = f[16] = f[21] = 1f;
            m[3] = -1; m[4] = 4194304 | 16;
            m[46] = 4; m[50] = 6;
            fixed (Vector3* p = allOver) fixed (int* t = quadTris) { m[47] = (int)p; m[51] = (int)t; DrawMesh(m); }
        }

        static void LightMask(Scene3D.View v, in Matrix4x4 vp, int* m)
        {
            EmptyAlpha(m);
            var me = StencilLighting_MaskEffect.Instance;
            if (me == null || !me.enabled || StencilLighting_MaskEffect.DisableRender) return;
            foreach (var d in v.Shapes) { Draw3D(d, vp, m); kinds[d.Kind]++; }
        }

        // The game's post effect (AmplifyPostEffect, "Hidden/Amplify Color/PPE_MaskDual"): the picture through two colour tables,
        // one for what is dark and one for what the lamps light, chosen between by the light mask; while the lighting changes
        // (LightingManager), each on its way to another by BlendAmount. Here the camera draws into a picture of its own, the
        // mask into that picture's alpha, the tables (blended) into a small texture, and mode 60 (grade.frag) puts it on the screen.
        static readonly bool gradeOff = SceneLook.Off || Environment.GetEnvironmentVariable("U360_GRADE") == "0";
        static RenderTexture gradedRt, tablesRt;
        static AmplifyPostEffect grade;
        static readonly List<UnityEngine.Rendering.PostProcessing.PostProcessVolume> volumes = new List<UnityEngine.Rendering.PostProcessing.PostProcessVolume>();

        /// <summary>Scene3D.Graded: whether the camera has the game's post effects on, with a colour table to go through (kept in grade).</summary>
        static bool GradeOf(NCamera cam)
        {
            if (gradeOff) return false;
            UnityEngine.Rendering.PostProcessing.PostProcessLayer layer = null;
            foreach (var c in cam.GameObject.Components)
                if (c is NBehaviour nb && nb.Enabled && nb.Managed is UnityEngine.Rendering.PostProcessing.PostProcessLayer pl) { layer = pl; break; }
            if (layer == null) return false;
            volumes.Clear();
            UnityEngine.Rendering.PostProcessing.PostProcessManager.instance.GetActiveVolumes(layer, volumes, true, true);
            AmplifyPostEffect found = null;
            foreach (var vol in volumes)   // by priority: the last one's word holds
            {
                var prof = vol.HasInstantiatedProfile() ? vol.profile : vol.sharedProfile;
                if (prof == null || !prof.TryGetSettings<AmplifyPostEffect>(out var s) || !s.active || !s.enabled.value) continue;
                if (s.LutTexture.value != null && s.LutHighlightTexture.value != null) found = s;
            }
            volumes.Clear();
            if (found != null) grade = found;
            return found != null;
        }

        static float gradeGain = 1f;   // mode 60's (grade.frag)
        static void Quad(int* a, int tex, int tex2, int mode, float x0, float y0, float x1, float y1, float alpha)
        {
            for (int i = 47; i < ItemSlots; i++) a[i] = 0;
            FxQuad(a, tex, tex2, mode, x0, y0, x1, y1, alpha);
        }

        /// <summary>The same with the values of its own program from slot 47 as the caller put them (u360_fx: the room's light, the paper).</summary>
        static void FxQuad(int* a, int tex, int tex2, int mode, float x0, float y0, float x1, float y1, float alpha)
        {
            var f = (float*)a;
            for (int i = 0; i < 47; i++) a[i] = 0;
            quadAt[0] = new Vector2(x0, y0); quadAt[1] = new Vector2(x1, y0); quadAt[2] = new Vector2(x0, y1); quadAt[3] = new Vector2(x1, y1);
            a[0] = tex; a[1] = mode; f[2] = gradeGain; f[3] = f[4] = 1f; f[5] = alpha; f[7] = 1f;
            a[9] = 6; a[11] = 4; a[13] = 4; a[26] = tex2; a[27] = -1;
            fixed (Vector2* p = quadAt) fixed (Vector2* uv = quadUv) fixed (int* t = quadTris)
            {
                a[8] = (int)t; a[10] = (int)p; a[12] = (int)uv;
                DrawItem(a);
            }
        }

        static void ViewOf(float* vh, RenderTexture target, int w, int h, float clearAlpha = 1f)
        {
            vh[0] = vh[1] = 0f; vh[2] = w; vh[3] = h;
            ((uint*)vh)[4] = 1u; vh[5] = vh[6] = vh[7] = 0f; vh[8] = clearAlpha;
            ((uint*)vh)[9] = (uint)Effects.TargetId(target);
            Effects.MarkDrawn(target);
            ((uint*)vh)[10] = (uint)w; ((uint*)vh)[11] = (uint)h;
            vh[12] = clearAlpha;
            DrawView(vh);
        }

        /// <summary>The two tables as they are now, one over the other (1024 x 64).</summary>
        static void Tables(float* vh, int* a)
        {
            tablesRt ??= Effects.HostTarget("the grade's tables", 1024, 64);
            ViewOf(vh, tablesRt, 1024, 64);
            float k = grade.LutBlendTexture.value != null || grade.LutHighlightBlendTexture.value != null ? Mathf.Clamp01(grade.BlendAmount.value) : 0f;
            Table(a, grade.LutTexture.value, grade.LutBlendTexture.value, k, 0f);
            Table(a, grade.LutHighlightTexture.value, grade.LutHighlightBlendTexture.value, k, 32f);
            lastMaterial = null;
        }
        static void Table(int* a, Texture from, Texture to, float k, float y)
        {
            Quad(a, TextureId(from), -1, 0, 0f, y, 1024f, y + 32f, 1f);
            if (k > 0f && to != null && !ReferenceEquals(to, from)) Quad(a, TextureId(to), -1, 0, 0f, y, 1024f, y + 32f, k);
        }

        /// <summary>U360_PICTURE_SCALE (u360_host.h): a graded camera's picture is drawn this dark, for the light over 1.</summary>
        const float PictureScale = 0.6f;
        static float Exposure => Mathf.Clamp(grade.Exposure.value, 0f, 2f);

        // The clouds' shadows over the whole picture (ScreenSpaceOverlay with "COTL/ScreenSpaceOverlay_CloudShadow"): a texture by the
        // place in the world, twice, added; where it is white the picture times _ShadowColor, less far away and by _BlendAmount.
        static readonly int texAId = ShaderProps.Id("_TexA"), shadowColorId = ShaderProps.Id("_ShadowColor"), layerAId = ShaderProps.Id("_CloudLayerA_SO"),
            layerBId = ShaderProps.Id("_CloudLayerB_SO"), scrollId = ShaderProps.Id("_ScrollSpeed"), blendAmountId = ShaderProps.Id("_BlendAmount");
        static readonly bool cloudsOff = Environment.GetEnvironmentVariable("U360_CLOUDS") == "0";
        static MaterialState cloud; static Vector3 cloudTakes;
        static void FindClouds()
        {
            cloud = null; cloudTakes = default;
            var o = cloudsOff ? null : ScreenSpaceOverlay.Instance;
            if (o == null || !(Objects.Of(o.gameObject) is NGameObject go) || !go.ActiveInHierarchy) return;
            foreach (var c in go.Components)
            {
                if (!(c is NRenderer r) || !r.Enabled) continue;
                foreach (var m in r.Materials)
                {
                    var ms = m == null ? null : MaterialState.Of(m);
                    if (ms?.Shader == null || Objects.Of(ms.Shader)?.Name != "COTL/ScreenSpaceOverlay_CloudShadow" || !ms.Textures.TryGetValue(texAId, out var t) || t == null) continue;
                    var sc = ms.Vectors.TryGetValue(shadowColorId, out var v) ? v : new Vector4(0.5f, 0.5f, 0.7f, 1f);
                    float k = 1f - Mathf.Clamp01(ms.Floats.TryGetValue(blendAmountId, out float b) ? b : 0f);
                    var takes = new Vector3(Mathf.Clamp01(1f - sc.x), Mathf.Clamp01(1f - sc.y), Mathf.Clamp01(1f - sc.z)) * k;
                    if (takes.x + takes.y + takes.z > cloudTakes.x + cloudTakes.y + cloudTakes.z) { cloud = ms; cloudTakes = takes; }
                }
            }
        }

        /// <summary>The clouds into the ground map's red, a half of each layer.</summary>
        static void CloudMap(Scene3D.View v, int* a)
        {
            if (cloud == null) return;
            var tex = cloud.Textures[texAId];
            int id = TextureId(tex);
            if (id < 0) { cloudTakes = default; return; }
            var scroll = cloud.Vectors.TryGetValue(scrollId, out var s) ? s : default;
            double time = Clock.Time;
            for (int i = 0; i < 2; i++)
            {
                var so = cloud.Vectors.TryGetValue(i == 0 ? layerAId : layerBId, out var l) ? l : new Vector4(1f, 1f, 0f, 0f);
                double su = (i == 0 ? scroll.x : scroll.z) * time, sv = (i == 0 ? scroll.y : scroll.w) * time;
                double u0 = v.MapX * 0.05 * so.x + so.z + su, v0 = v.MapY * 0.05 * so.y + so.w + sv;
                u0 -= Math.Floor(u0); v0 -= Math.Floor(v0);
                float u1 = (float)(u0 + v.MapW * 0.05 * so.x), v1 = (float)(v0 + v.MapH * 0.05 * so.y);
                cloudUv[0] = new Vector2((float)u0, (float)v0); cloudUv[1] = new Vector2(u1, (float)v0); cloudUv[2] = new Vector2((float)u0, v1); cloudUv[3] = new Vector2(u1, v1);
                const float n = Scene3D.MapTexels;
                quadAt[0] = default; quadAt[1] = new Vector2(n, 0f); quadAt[2] = new Vector2(0f, n); quadAt[3] = new Vector2(n, n);
                for (int k = 0; k < ItemSlots; k++) a[k] = 0;
                var f = (float*)a;
                a[0] = id; f[2] = 1f; f[5] = i == 0 ? 1f : 0.5f; f[7] = 1f;
                a[9] = 6; a[11] = 4; a[13] = 4; a[26] = a[27] = -1;
                a[31] = 1 << 9 | 1 << 10;   // (both repeat)
                fixed (Vector2* p = quadAt) fixed (Vector2* uv = cloudUv) fixed (int* t = quadTris)
                {
                    a[8] = (int)t; a[10] = (int)p; a[12] = (int)uv;
                    DrawItem(a);
                }
            }
        }
        static readonly Vector2[] cloudUv = new Vector2[4];

        static RenderTexture groundRt, paperRt;
        const string groundName = "the ground's lights and shadows";

        /// <summary>
        /// A graded view's ground (Scene3D.View.Ground): the fill lights in the alpha of a texture of its own, and in its green how high
        /// what casts a shadow stands along the sun's ray that ends there (an eighth a unit; the highest stays). What the view drew and
        /// casts one is drawn again by the glue (flag 134217728), without this side making it twice.
        /// </summary>
        static void GroundMap(Scene3D.View v, float* vh, float* env, int* m, int* a)
        {
            const int n = Scene3D.MapTexels;
            groundRt ??= Effects.HostTarget(groundName, n, n);
            ViewOf(vh, groundRt, n, n, 0f);
            FindClouds();
            CloudMap(v, a);
            if (cloud != null) EmptyAlpha(m);
            // the texels round its edge stay empty: past it they are what is read
            vh[0] = vh[1] = 1f; vh[2] = vh[3] = n - 2; ((uint*)vh)[4] = 0u;
            DrawView(vh);
            float kx = 2f / v.MapW, ky = 2f / v.MapH, mx = v.MapX + v.MapW * 0.5f, my = v.MapY + v.MapH * 0.5f;
            var s = env + EnvScene;
            for (int i = 0; i < 32; i++) s[i] = 0f;
            s[0] = v.SunX; s[1] = v.SunY; s[2] = mx; s[3] = my;
            s[4] = kx; s[5] = ky;
            DrawEnv(env);
            const float r = n / (n - 2f);   // (an item's matrix is for its view's own rect)
            var flat = default(Matrix4x4);
            flat.m00 = kx * r; flat.m11 = ky * r; flat.m03 = -mx * kx * r; flat.m13 = -my * ky * r; flat.m33 = 1f;
            foreach (var d in v.Fills) { Draw3D(d, flat, m); kinds[d.Kind]++; }
            if (v.ShadowStrength <= 0f) return;
            for (int i = 0; i < 52; i++) m[i] = 0;
            m[4] = 134217728;
            DrawMesh(m);
            castOnly = true;
            foreach (var d in v.Casters) { Draw3D(d, flat, m); castersDrawn++; }
            castOnly = false;
        }

        /// <summary>Mode 66's values: where the pixel's place in the world (from its depth) lies on the ground's map, along the fill lights' axis and the sun's.</summary>
        static void RoomFx(Scene3D.View v, in Color left, int* a)
        {
            var x = a + 47; var f = (float*)x + 3;
            x[0] = TextureId(tablesRt); x[1] = -2; x[2] = TextureId(groundRt);   // -2: the picture's own depth
            x[35] = 2; ((float*)x)[31] = Exposure * 0.5f; ((float*)x)[32] = ((float*)x)[33] = ((float*)x)[34] = 1f;   // (red: mode 60's, where this is drawn as that)
            double* p = stackalloc double[16], q = stackalloc double[16];
            var vp = v.Proj * v.ViewM;
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) p[r * 4 + c] = vp[r, c];
            Invert(p, q);
            // a row of values of (u, v, depth, 1), from the world's x, y, height and w
            void Row(int at, double wx, double wy, double wh, double w1)
            {
                double c0 = 0, c1 = 0, c2 = 0, c3 = 0;
                for (int i = 0; i < 4; i++)
                {
                    double w = i == 0 ? wx : i == 1 ? wy : i == 2 ? -wh : w1;
                    c0 += w * q[i * 4]; c1 += w * q[i * 4 + 1]; c2 += w * q[i * 4 + 2]; c3 += w * q[i * 4 + 3];
                }
                f[at] = (float)(2 * c0); f[at + 1] = (float)(2 * c1); f[at + 2] = (float)(2 * c2); f[at + 3] = (float)(c3 - c0 - c1 - c2);
            }
            double tx = 1.0 / v.MapW, ty = 1.0 / v.MapH;
            Row(0, tx, 0, v.FillX * tx, -v.MapX * tx); Row(4, 0, ty, v.FillY * ty, -v.MapY * ty);
            Row(8, 0, 0, 0, 1);
            Row(12, 0, 0, 0.125, 0);
            // from the fills' place on the map back to the pixel's own, then to the sun's, an eighth of its height each
            f[16] = (float)(-8 * v.FillX * tx); f[17] = (float)(-8 * v.FillY * ty); f[18] = (float)(8 * v.SunX * tx); f[19] = (float)(8 * v.SunY * ty);
            f[20] = 1f - left.r; f[21] = 1f - left.g; f[22] = 1f - left.b; f[23] = 1f / Math.Max(1f, v.Camera.Far);
            f[24] = cloudTakes.x; f[25] = cloudTakes.y; f[26] = cloudTakes.z; f[27] = Exposure / PictureScale;
        }

        static void Invert(double* m, double* o)
        {
            for (int i = 0; i < 16; i++) o[i] = (i & 3) == i >> 2 ? 1.0 : 0.0;
            for (int c = 0; c < 4; c++)
            {
                int b = c;
                for (int r = c + 1; r < 4; r++) if (Math.Abs(m[r * 4 + c]) > Math.Abs(m[b * 4 + c])) b = r;
                if (b != c) for (int i = 0; i < 4; i++) { (m[c * 4 + i], m[b * 4 + i]) = (m[b * 4 + i], m[c * 4 + i]); (o[c * 4 + i], o[b * 4 + i]) = (o[b * 4 + i], o[c * 4 + i]); }
                double d = m[c * 4 + c];
                if (Math.Abs(d) < 1e-30) return;
                for (int i = 0; i < 4; i++) { m[c * 4 + i] /= d; o[c * 4 + i] /= d; }
                for (int r = 0; r < 4; r++)
                {
                    double k = m[r * 4 + c];
                    if (r == c || k == 0.0) continue;
                    for (int i = 0; i < 4; i++) { m[r * 4 + i] -= k * m[c * 4 + i]; o[r * 4 + i] -= k * o[c * 4 + i]; }
                }
            }
        }

        // ---- the paper look (Beffio.Dithering.Stylizer: the title's, the white room's) ----
        static readonly bool paperOff = Environment.GetEnvironmentVariable("U360_PAPER") == "0";
        static Beffio.Dithering.Stylizer paper;
        static Texture2D paperTile;

        /// <summary>Scene3D.Styled: whether the camera has the game's paper effect on (kept in paper).</summary>
        static bool PaperOf(NCamera cam)
        {
            if (paperOff) return false;
            foreach (var c in cam.GameObject.Components)
                if (c is NBehaviour nb && nb.Enabled && nb.Managed is Beffio.Dithering.Stylizer st && st.Dither && !st.Pixelate && st.EffectIntensity > 0f && st.Palette != null && st.Palette.Texture != null) { paper = st; return true; }
            return false;
        }

        const int PaperTile = 128; const float GrainMost = 0.1f;
        /// <summary>
        /// 128 x 128 texels: the grain (each colour's own, +- GrainMost over the byte; the game's grain texture as it samples it has a
        /// spread of 0.0228 and next to nothing in common from a pixel to the next) and, in the alpha, the pattern's rows of the
        /// palette: LinesSlope_45, one pixel in four along a line rising to the right.
        /// </summary>
        static Texture2D MakePaperTile()
        {
            var px = new byte[PaperTile * PaperTile * 4];
            uint seed = 0x9E3779B9u;
            float Next() { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; return (seed >> 8) * (1f / 16777216f); }
            for (int y = 0; y < PaperTile; y++)
                for (int x = 0; x < PaperTile; x++)
                {
                    int o = (y * PaperTile + x) * 4;   // (runtime pixels have their top row first)
                    for (int c = 0; c < 3; c++)
                    {
                        float g = (Next() + Next() + Next() + Next() + Next() + Next() - 3f) * 0.0228f * 1.41421356f;
                        px[o + c] = (byte)(Mathf.Clamp(g / GrainMost, -1f, 1f) * 127f + 128f);
                    }
                    px[o + 3] = (byte)(((x + y + 1) & 3) == 0 ? 255 : 0);   // (x less the row from the bottom)
                }
            var t = new Texture2D(PaperTile, PaperTile, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.DontUnloadUnusedAsset };
            RuntimePixels.Set(t, px, PaperTile, PaperTile, 4, 1);
            return t;
        }

        /// <summary>The picture onto the screen through the paper effect: grain, then each colour's nearest in the palette's rows, the pattern choosing the row.</summary>
        static void Paper(RenderTexture from, int* a)
        {
            if (paperTile == null) paperTile = MakePaperTile();
            var x = a + 47; var f = (float*)x + 3;
            var second = paper.UseSecondPalette && paper.Palette2 != null && paper.Palette2.Texture != null ? paper.Palette2.Texture : null;
            float lerp = second != null ? Mathf.Clamp01(paper.LerpPalette) : 0f;
            x[0] = TextureId(paper.Palette.Texture); x[1] = lerp > 0f ? TextureId(second) : x[0]; x[2] = TextureId(paperTile);
            x[35] = 2; ((float*)x)[31] = ((float*)x)[32] = ((float*)x)[33] = ((float*)x)[34] = 1f;
            for (int i = 0; i < 28; i++) f[i] = 0f;
            f[0] = Icalls.ScreenWidth / (float)PaperTile; f[1] = Icalls.ScreenHeight / (float)PaperTile;
            // the profile's grain when it has one (Grain_New), moving every frame where it says so
            var g = paper.Grain_New && paper.profile != null && paper.profile.grain != null && paper.profile.grain.enabled ? paper.profile.grain.settings : default;
            if (g.animated)
            {
                uint n = (uint)Clock.FrameCount * 2654435761u;
                f[2] = (n >> 25) / (float)PaperTile; f[3] = (n >> 18 & 127) / (float)PaperTile;
            }
            f[4] = g.intensity * 20f * GrainMost; f[5] = g.luminanceContribution;
            f[6] = paper.Palette.MixedColorCount > 1 ? 0.5f : 0f;   // the pattern's second row of blocks
            f[7] = lerp;
            f[8] = 1f / (16f * Math.Max(1, paper.Palette.MixedColorCount)); f[9] = Mathf.Clamp01(paper.EffectIntensity);
            FxQuad(a, TextureId(from), -1, 68, 0f, 0f, Icalls.ScreenWidth, Icalls.ScreenHeight, 1f);
        }

        /// <summary>The view being drawn: its pixel size (SDF text's sharpness).</summary>
        static float viewW = 1f, viewH = 1f;
        /// <summary>Its camera's place (Env).</summary>
        static Vector3 eyeAt;

        /// <summary>The 3D views, each followed by its camera's UI items; then the overlay canvases.</summary>
        static void DrawFrame3D(List<RenderList.View> ui)
        {
            float* vh = stackalloc float[13];
            float* env = stackalloc float[EnvScene + 32];   // the view-projection at 107, the snap anchor at 123, the eye and pixel angle at 126, the scene program's at 130 (u360_draw3d.inc)
            int* a = stackalloc int[ItemSlots];
            int* m = stackalloc int[MeshSlots];
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Scene3D.Graded ??= GradeOf; Scene3D.Styled ??= PaperOf;
            var views = Scene3D.Build();
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            parts[0] += t1 - t0;
            bool behind = false;
            foreach (var rv in ui)
                if (rv.Camera == null)
                    foreach (var it in rv.Items) if (Effects.IsBackdrop(it.Texture)) { behind = true; break; }
            Effects.SceneGraded = false;
            foreach (var v in views)
            {
                var cam = v.Camera;
                bool own = v.Graded || v.Styled;
                if (own) gradedRt ??= Effects.HostTarget("the graded camera's picture", Icalls.ScreenWidth, Icalls.ScreenHeight);
                if (v.Graded) Tables(vh, a);
                var target = own ? gradedRt : v.Target;
                vh[0] = v.Pixel.x; vh[1] = v.Pixel.y; vh[2] = v.Pixel.width; vh[3] = v.Pixel.height;
                viewW = v.Pixel.width; viewH = v.Pixel.height;
                bool clear = v.Clear == CameraClearFlags.SolidColor || v.Clear == CameraClearFlags.Skybox;
                ((uint*)vh)[4] = (clear ? 1u : 0u) | (v.Clear != CameraClearFlags.Nothing ? 2u : 0u) | (v.Ground ? 8u : 0u) | (v.Graded ? 16u : 0u);   // 8: its depth is read after it; 16: at PictureScale
                var bg = v.Clear == CameraClearFlags.Skybox ? (Scene3D.FogOn ? Scene3D.FogColor : Color.black) : v.Background;
                vh[5] = bg.r; vh[6] = bg.g; vh[7] = bg.b; vh[8] = 1f;
                ((uint*)vh)[9] = (uint)Effects.TargetId(target);
                Effects.MarkDrawn(target);
                ((uint*)vh)[10] = (uint)(target != null ? Effects.Width(target) : Icalls.ScreenWidth);
                ((uint*)vh)[11] = (uint)(target != null ? Effects.Height(target) : Icalls.ScreenHeight);
                vh[12] = v.Target != null ? bg.a : 1f;
                DrawView(vh);
                Env(v, env);
                var vp = v.Proj * v.ViewM;
                // a video on the camera's far plane first, behind what it draws (RenderList.VideoPlanes)
                foreach (var rv in ui)
                    if (ReferenceEquals(rv.Camera, cam))
                        foreach (var it in rv.Items) if (it.Kind == "videofar") { lastMaterial = null; HostItem(it, a); }
                long ta = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var d in v.Opaque) { Draw3D(d, vp, m); kinds[d.Kind]++; }
                long tb = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var d in v.Transparent) { Draw3D(d, vp, m); kinds[d.Kind]++; }
                long tc = System.Diagnostics.Stopwatch.GetTimestamp();
                parts[1] += tb - ta; parts[2] += tc - tb;
                masks.Clear();
                lastMaterial = null;
                // the camera's UI; with meshes under its canvases (View.OverUi): the items behind them, the meshes (the same
                // view again, nothing cleared: its depth kept), then the items in front
                bool split = v.OverUi.Count > 0;
                long td = System.Diagnostics.Stopwatch.GetTimestamp();
                foreach (var rv in ui)
                {
                    if (!ReferenceEquals(rv.Camera, cam)) continue;
                    foreach (var it in rv.Items)
                        if (it.Kind == "mask" || (it.Kind == "ui" && (!split || it.ZDepth > v.OverUiDepth))) { HostItem(it, a); uiItems++; }
                }
                parts[4] += System.Diagnostics.Stopwatch.GetTimestamp() - td;
                if (split)
                {
                    ((uint*)vh)[4] = v.Graded ? 16u : 0u;
                    DrawView(vh);
                    Env(v, env);
                    foreach (var d in v.OverUi) Draw3D(d, vp, m);
                    DrawView(vh);
                    masks.Clear();
                    lastMaterial = null;
                    foreach (var rv in ui)
                    {
                        if (!ReferenceEquals(rv.Camera, cam)) continue;
                        foreach (var it in rv.Items) if (it.Kind == "ui" && it.ZDepth <= v.OverUiDepth) HostItem(it, a);
                    }
                }
                foreach (var rv in ui)
                    if (ReferenceEquals(rv.Camera, cam))
                        foreach (var it in rv.Items) if (it.Kind == "videonear") HostItem(it, a);
                if (v.Graded)
                {
                    LightMask(v, in vp, m);
                    if (v.Ground)
                    {
                        var left = SceneLook.ShadowOf(env + EnvScene, v.ShadowStrength);
                        GroundMap(v, vh, env, m, a);
                        RoomFx(v, left, a);
                    }
                    Effects.SceneGraded = true;
                    if (behind)
                    {
                        // a menu's sheet shows the scene, half its size (Effects.Backdrop)
                        int bw = Effects.Width(Effects.Backdrop), bh = Effects.Height(Effects.Backdrop);
                        ViewOf(vh, Effects.Backdrop, bw, bh);
                        if (v.Ground) FxQuad(a, TextureId(gradedRt), TextureId(tablesRt), 66, 0f, 0f, bw, bh, 1f);
                        else
                        {
                            gradeGain = Exposure * 0.5f;
                            Quad(a, TextureId(gradedRt), TextureId(tablesRt), 60, 0f, 0f, bw, bh, 1f);
                            gradeGain = 1f;
                        }
                    }
                    if (v.Styled) paperRt ??= Effects.HostTarget("the picture before the paper", Icalls.ScreenWidth, Icalls.ScreenHeight);
                    ViewOf(vh, v.Styled ? paperRt : null, Icalls.ScreenWidth, Icalls.ScreenHeight);
                    if (v.Ground) FxQuad(a, TextureId(gradedRt), TextureId(tablesRt), 66, 0f, 0f, Icalls.ScreenWidth, Icalls.ScreenHeight, 1f);
                    else
                    {
                        gradeGain = Exposure * 0.5f;
                        Quad(a, TextureId(gradedRt), TextureId(tablesRt), 60, 0f, 0f, Icalls.ScreenWidth, Icalls.ScreenHeight, 1f);
                        gradeGain = 1f;
                    }
                }
                if (v.Styled)
                {
                    ViewOf(vh, null, Icalls.ScreenWidth, Icalls.ScreenHeight);
                    Paper(v.Graded ? paperRt : gradedRt, a);
                }
                if (own) lastMaterial = null;
            }
            foreach (var rv in ui)
            {
                if (rv.Camera != null) continue;
                vh[0] = rv.PixelRect.x; vh[1] = rv.PixelRect.y; vh[2] = rv.PixelRect.width; vh[3] = rv.PixelRect.height;
                ((uint*)vh)[4] = 0u;
                vh[5] = vh[6] = vh[7] = 0f; vh[8] = 1f;
                ((uint*)vh)[9] = (uint)Effects.TargetId(rv.Target);
                Effects.MarkDrawn(rv.Target);
                ((uint*)vh)[10] = (uint)(rv.Target != null ? Effects.Width(rv.Target) : Icalls.ScreenWidth);
                ((uint*)vh)[11] = (uint)(rv.Target != null ? Effects.Height(rv.Target) : Icalls.ScreenHeight);
                vh[12] = 1f;
                DrawView(vh);
                masks.Clear();
                lastMaterial = null;
                ScreenOverlay = rv.Target == null;
                long te = System.Diagnostics.Stopwatch.GetTimestamp();
                bool onLoading = false;
                foreach (var it in rv.Items)
                {
                    if (loadCover != null && rv.Target == null) LoadingItem(it, ref onLoading);
                    HostItem(it, a);
                    uiItems++;
                }
                ParticleFx.ClockSeconds = -1.0;
                parts[4] += System.Diagnostics.Stopwatch.GetTimestamp() - te;
                ScreenOverlay = false;
            }
            long tf = System.Diagnostics.Stopwatch.GetTimestamp();
            DrawEnd();
            long tg = System.Diagnostics.Stopwatch.GetTimestamp();
            parts[5] += tg - tf;
            parts[6] += tg - t0;
            DrawPartsLine();
        }

        // The console log's DRAW3D line: where the frame's draw list went (the FRAMES line's "submit"), every 300 frames:
        // the views (Scene3D.Build), the opaque and transparent draws (the skinned poses among them), the UI items, the
        // C glue's end of frame.
        static readonly long[] parts = new long[8];
        static readonly int[] kinds = new int[16];
        static int uiItems, partsFrames, castersDrawn;
        static void DrawPartsLine()
        {
            if (++partsFrames < 300) return;
            if (!Diag) { Array.Clear(parts); Array.Clear(kinds); uiItems = castersDrawn = 0; partsFrames = 0; return; }
            double k = 1000.0 / System.Diagnostics.Stopwatch.Frequency / partsFrames;
            Console.WriteLine($"DRAW3D last {partsFrames} frames: {parts[6] * k:0.0} ms/frame: views {parts[0] * k:0.0}, opaque {parts[1] * k:0.0}, transparent {parts[2] * k:0.0} "
                + $"(skinned poses {parts[3] * k:0.0}), ui items {parts[4] * k:0.0}, end {parts[5] * k:0.0}; a frame {kinds[0] / (double)partsFrames:0} meshes, {kinds[3] / (double)partsFrames:0} skinned, "
                + $"{kinds[2] / (double)partsFrames:0} canvas, {kinds[1] / (double)partsFrames:0} sprites, {kinds[5] / (double)partsFrames:0} lines/particles, {uiItems / (double)partsFrames:0} ui items, {castersDrawn / (double)partsFrames:0} casters out of view");
            if (traceModes)
            {
                foreach (var kv in modeCounts.OrderByDescending(x => x.Value).Take(40))
                    Console.WriteLine($"DRAW3D mode {kv.Value / (double)partsFrames,7:0.0} a frame: {(Objects.Of(kv.Key.Item1)?.Name ?? "(no shader)")} kind {kv.Key.Item2} queue {kv.Key.Item3} flags {kv.Key.Item4}");
                modeCounts.Clear();
            }
            Array.Clear(parts); Array.Clear(kinds); uiItems = castersDrawn = 0; partsFrames = 0;
        }
    }
}
