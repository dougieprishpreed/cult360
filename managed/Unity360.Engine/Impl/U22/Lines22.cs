using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// A TrailRenderer: the places its object passed in the last m_Time seconds, drawn as a line (Scene3D.GatherLine) from
    /// where the object is now (0 along it) to the oldest place (1). A place is kept once the object has moved the minimum
    /// vertex distance; the last one moves up its segment as it runs out, so the end follows smoothly. The points are world
    /// space, stepped once a frame after LateUpdate (Trails.Step).
    /// </summary>
    public sealed class NTrailRenderer : NLineRenderer
    {
        public float Time = 5f, MinVertexDistance = 0.1f;
        public bool Autodestruct, Emitting = true;
        Vector3[] at = new Vector3[16];   // the places kept, oldest first, from first on
        float[] born = new float[16];
        int first, last;                  // kept: [first, last)
        float now;
        bool drew;

        public override void Load(ChobObject co, SceneBuild b)
        {
            base.Load(co, b);
            var t = co.Tree;
            Time = Tree.Float(t, "m_Time", 5f); MinVertexDistance = Tree.Float(t, "m_MinVertexDistance", 0.1f);
            Autodestruct = Tree.Bool(t, "m_Autodestruct"); Emitting = Tree.Bool(t, "m_Emitting", true);
            WorldSpace = true; Loop = false; Used = 0;
        }

        public override void CopyFrom(NComponent src, Dictionary<NObject, NObject> map)
        {
            base.CopyFrom(src, map);
            var s = (NTrailRenderer)src;
            Time = s.Time; MinVertexDistance = s.MinVertexDistance; Autodestruct = s.Autodestruct; Emitting = s.Emitting;
            Positions = Array.Empty<Vector3>(); Used = 0;
        }

        public override void Activated(bool on) { base.Activated(on); if (!on) Clear(); }

        public void Clear() { first = last = 0; Used = 0; drew = false; Changed(); }

        void Keep(Vector3 p)
        {
            if (last == at.Length)
            {
                int n = last - first;
                if (first > at.Length / 4) { Array.Copy(at, first, at, 0, n); Array.Copy(born, first, born, 0, n); }
                else
                {
                    var a = new Vector3[at.Length * 2]; var b = new float[at.Length * 2];
                    Array.Copy(at, first, a, 0, n); Array.Copy(born, first, b, 0, n);
                    at = a; born = b;
                }
                first = 0; last = n;
            }
            at[last] = p; born[last++] = now;
        }

        public void Add(Vector3 p) { Keep(p); Lay(false); }
        /// <summary>The places kept, oldest first (TrailRenderer.GetPosition).</summary>
        public int Kept => last - first;
        public Vector3 Place(int i) => i >= 0 && i < Kept ? at[first + i] : default;
        public void SetPlace(int i, Vector3 p) { if (i >= 0 && i < Kept) { at[first + i] = p; Lay(Emitting); } }

        public void Step(float dt)
        {
            now += dt;
            bool on = Emitting && Enabled;
            var p = GameObject.Transform.Position;
            if (on && (last == first || (p - at[last - 1]).sqrMagnitude >= MinVertexDistance * MinVertexDistance)) Keep(p);
            // the places run out, but for the one the end is still leaving
            while (last - first > 1 && now - born[first + 1] >= Time) first++;
            if (last - first == 1 && now - born[first] >= Time && (!on || (p - at[first]).sqrMagnitude < 1e-10f))
            {
                if (on) born[first] = now; else first = last;
            }
            if (last - first == 0 && Used == 0)
            {
                if (Autodestruct && drew) UnityEngine.Object.Destroy(GameObject.Managed);
                return;
            }
            Lay(on);
        }

        /// <summary>The line's points from the places kept: the object's own first, if it emits.</summary>
        void Lay(bool head)
        {
            int n = last - first, want = n + 1;
            if (Positions.Length < want) Positions = new Vector3[Math.Max(want, Math.Max(16, Positions.Length * 2))];
            int k = 0;
            if (head) Positions[k++] = GameObject.Transform.Position;
            for (int i = last - 1; i >= first; i--)
            {
                var p = at[i];
                float age = now - born[i];
                if (i == first && age > Time)
                {
                    // the end between this place and the next one (or the object)
                    Vector3 next = i + 1 < last ? at[i + 1] : head ? Positions[0] : p;
                    float bornNext = i + 1 < last ? born[i + 1] : now, span = bornNext - born[i];
                    p += (next - p) * (span > 1e-6f ? Mathf.Clamp01((age - Time) / span) : 1f);
                }
                if (k == 1 && head && (p - Positions[0]).sqrMagnitude < 1e-10f) continue;
                Positions[k++] = p;
            }
            if (k < 2) k = 0;
            if (k == 0 && Used == 0) return;
            drew |= k > 0;
            Used = k;
            Changed();
        }
    }

    public static class Trails
    {
        /// <summary>Every active trail, once a frame.</summary>
        public static void Step()
        {
            var l = Scene3D.ActiveLines();
            for (int i = 0; i < l.Count; i++) if (l[i] is NTrailRenderer t && !t.Destroyed && t.GameObject != null) t.Step(Clock.DeltaTime);
        }
    }

    // LineRenderer's and TrailRenderer's scripting: 2022 names both apart from the older glues.
    public static unsafe partial class Icalls
    {
        static readonly NLineRenderer noLine = new NLineRenderer();
        static NLineRenderer Ln(Renderer r) => Objects.Of(r) as NLineRenderer ?? noLine;
        static NLineRenderer Lw(Renderer r) { var l = Objects.Of(r) as NLineRenderer ?? new NLineRenderer(); l.Changed(); return l; }
        static readonly NTrailRenderer noTrail = new NTrailRenderer();
        static NTrailRenderer Tr(TrailRenderer r) => Objects.Of(r) as NTrailRenderer ?? noTrail;

        static AnimationCurve WidthCurveOf(NLineRenderer l)
        {
            var k = new Keyframe[l.WidthValues.Length];
            for (int i = 0; i < k.Length; i++) k[i] = new Keyframe(l.WidthTimes[i], l.WidthValues[i]);
            return new AnimationCurve(k);
        }
        static void SetWidthCurveOf(NLineRenderer l, AnimationCurve c)
        {
            var k = CurveKeys(c, out _, out _);
            l.WidthTimes = new float[k.Count]; l.WidthValues = new float[k.Count];
            for (int i = 0; i < k.Count; i++) { l.WidthTimes[i] = k[i].time; l.WidthValues[i] = k[i].value; }
        }
        static Gradient GradientOf(NLineRenderer l)
        {
            var g = new Gradient(); var d = G(g.m_Ptr);
            d.Colors = new GradientColorKey[l.ColorKeys.Length]; d.Alphas = new GradientAlphaKey[l.AlphaKeys.Length];
            for (int i = 0; i < d.Colors.Length; i++) d.Colors[i] = new GradientColorKey(l.ColorKeys[i], l.ColorTimes[i]);
            for (int i = 0; i < d.Alphas.Length; i++) d.Alphas[i] = new GradientAlphaKey(l.AlphaKeys[i], l.AlphaTimes[i]);
            d.Mode = l.FixedGradient ? GradientMode.Fixed : GradientMode.Blend;
            return g;
        }
        static void SetGradientOf(NLineRenderer l, Gradient g)
        {
            if (g == null) return;
            var d = G(g.m_Ptr);
            l.ColorKeys = new Color[d.Colors.Length]; l.ColorTimes = new float[d.Colors.Length];
            l.AlphaKeys = new float[d.Alphas.Length]; l.AlphaTimes = new float[d.Alphas.Length];
            for (int i = 0; i < d.Colors.Length; i++) { l.ColorKeys[i] = d.Colors[i].color; l.ColorTimes[i] = d.Colors[i].time; }
            for (int i = 0; i < d.Alphas.Length; i++) { l.AlphaKeys[i] = d.Alphas[i].alpha; l.AlphaTimes[i] = d.Alphas[i].time; }
            l.FixedGradient = d.Mode == GradientMode.Fixed;
        }

        // ------------------------------------------------------------ LineRenderer

        public static float UnityEngine_LineRenderer__get_startWidth(LineRenderer self) => Ln(self).WidthAt(0f);
        public static void UnityEngine_LineRenderer__set_startWidth(LineRenderer self, float value) => Lw(self).SetWidth(0, value);
        public static float UnityEngine_LineRenderer__get_endWidth(LineRenderer self) => Ln(self).WidthAt(1f);
        public static void UnityEngine_LineRenderer__set_endWidth(LineRenderer self, float value) => Lw(self).SetWidth(1, value);
        public static float UnityEngine_LineRenderer__get_widthMultiplier(LineRenderer self) => Ln(self).WidthMultiplier;
        public static void UnityEngine_LineRenderer__set_widthMultiplier(LineRenderer self, float value) => Lw(self).WidthMultiplier = value;
        public static int UnityEngine_LineRenderer__get_numCornerVertices(LineRenderer self) => Ln(self).CornerVertices;
        public static void UnityEngine_LineRenderer__set_numCornerVertices(LineRenderer self, int value) => Lw(self).CornerVertices = value;
        public static int UnityEngine_LineRenderer__get_numCapVertices(LineRenderer self) => Ln(self).CapVertices;
        public static void UnityEngine_LineRenderer__set_numCapVertices(LineRenderer self, int value) => Lw(self).CapVertices = value;
        public static LineTextureMode UnityEngine_LineRenderer__get_textureMode(LineRenderer self) => (LineTextureMode)Ln(self).TextureMode;
        public static void UnityEngine_LineRenderer__set_textureMode(LineRenderer self, LineTextureMode value) => Lw(self).TextureMode = (int)value;
        public static LineAlignment UnityEngine_LineRenderer__get_alignment(LineRenderer self) => (LineAlignment)Ln(self).Alignment;
        public static void UnityEngine_LineRenderer__set_alignment(LineRenderer self, LineAlignment value) => Lw(self).Alignment = (int)value;
        public static AnimationCurve UnityEngine_LineRenderer__GetWidthCurveCopy(LineRenderer self) => WidthCurveOf(Ln(self));
        public static void UnityEngine_LineRenderer__SetWidthCurve(LineRenderer self, AnimationCurve curve) => SetWidthCurveOf(Lw(self), curve);
        public static Gradient UnityEngine_LineRenderer__GetColorGradientCopy(LineRenderer self) => GradientOf(Ln(self));
        public static void UnityEngine_LineRenderer__SetColorGradient(LineRenderer self, Gradient curve) => SetGradientOf(Lw(self), curve);
        public static void UnityEngine_LineRenderer__get_startColor_Injected(LineRenderer self, out Color ret) => ret = Ln(self).ColorAt(0f);
        public static void UnityEngine_LineRenderer__set_startColor_Injected(LineRenderer self, ref Color value) => Lw(self).SetColor(0, value);
        public static void UnityEngine_LineRenderer__get_endColor_Injected(LineRenderer self, out Color ret) => ret = Ln(self).ColorAt(1f);
        public static void UnityEngine_LineRenderer__set_endColor_Injected(LineRenderer self, ref Color value) => Lw(self).SetColor(1, value);
        public static void UnityEngine_LineRenderer__get_textureScale_Injected(LineRenderer self, out Vector2 ret) => ret = Ln(self).TextureScale;
        public static void UnityEngine_LineRenderer__set_textureScale_Injected(LineRenderer self, ref Vector2 value) => Lw(self).TextureScale = value;
        public static bool UnityEngine_LineRenderer__get_useWorldSpace(LineRenderer self) => Ln(self).WorldSpace;
        public static void UnityEngine_LineRenderer__set_useWorldSpace(LineRenderer self, bool value) => Lw(self).WorldSpace = value;
        public static bool UnityEngine_LineRenderer__get_loop(LineRenderer self) => Ln(self).Loop;
        public static void UnityEngine_LineRenderer__set_loop(LineRenderer self, bool value) => Lw(self).Loop = value;
        public static int UnityEngine_LineRenderer__get_positionCount(LineRenderer self) => Ln(self).Used;
        public static void UnityEngine_LineRenderer__set_positionCount(LineRenderer self, int value) => Lw(self).Resize(value);
        public static int UnityEngine_LineRenderer__GetPositions(LineRenderer self, Vector3[] positions)
        {
            var l = Ln(self); int n = Math.Min(l.Used, positions.Length);
            Array.Copy(l.Positions, positions, n);
            return n;
        }
        public static void UnityEngine_LineRenderer__SetPositions(LineRenderer self, Vector3[] positions)
        {
            var l = Lw(self);
            Array.Copy(positions, l.Positions, Math.Min(l.Used, positions.Length));
        }
        public static void UnityEngine_LineRenderer__SetPosition_Injected(LineRenderer self, int index, ref Vector3 position)
        {
            var l = Lw(self);
            if (index >= 0 && index < l.Used) l.Positions[index] = position;
        }
        public static void UnityEngine_LineRenderer__GetPosition_Injected(LineRenderer self, int index, out Vector3 ret)
        {
            var l = Ln(self);
            ret = index >= 0 && index < l.Used ? l.Positions[index] : default;
        }

        // ------------------------------------------------------------ TrailRenderer

        public static float UnityEngine_TrailRenderer__get_startWidth(TrailRenderer self) => Ln(self).WidthAt(0f);
        public static void UnityEngine_TrailRenderer__set_startWidth(TrailRenderer self, float value) => Lw(self).SetWidth(0, value);
        public static float UnityEngine_TrailRenderer__get_endWidth(TrailRenderer self) => Ln(self).WidthAt(1f);
        public static void UnityEngine_TrailRenderer__set_endWidth(TrailRenderer self, float value) => Lw(self).SetWidth(1, value);
        public static float UnityEngine_TrailRenderer__get_widthMultiplier(TrailRenderer self) => Ln(self).WidthMultiplier;
        public static void UnityEngine_TrailRenderer__set_widthMultiplier(TrailRenderer self, float value) => Lw(self).WidthMultiplier = value;
        public static int UnityEngine_TrailRenderer__get_numCornerVertices(TrailRenderer self) => Ln(self).CornerVertices;
        public static void UnityEngine_TrailRenderer__set_numCornerVertices(TrailRenderer self, int value) => Lw(self).CornerVertices = value;
        public static int UnityEngine_TrailRenderer__get_numCapVertices(TrailRenderer self) => Ln(self).CapVertices;
        public static void UnityEngine_TrailRenderer__set_numCapVertices(TrailRenderer self, int value) => Lw(self).CapVertices = value;
        public static LineTextureMode UnityEngine_TrailRenderer__get_textureMode(TrailRenderer self) => (LineTextureMode)Ln(self).TextureMode;
        public static void UnityEngine_TrailRenderer__set_textureMode(TrailRenderer self, LineTextureMode value) => Lw(self).TextureMode = (int)value;
        public static LineAlignment UnityEngine_TrailRenderer__get_alignment(TrailRenderer self) => (LineAlignment)Ln(self).Alignment;
        public static void UnityEngine_TrailRenderer__set_alignment(TrailRenderer self, LineAlignment value) => Lw(self).Alignment = (int)value;
        public static AnimationCurve UnityEngine_TrailRenderer__GetWidthCurveCopy(TrailRenderer self) => WidthCurveOf(Ln(self));
        public static void UnityEngine_TrailRenderer__SetWidthCurve(TrailRenderer self, AnimationCurve curve) => SetWidthCurveOf(Lw(self), curve);
        public static Gradient UnityEngine_TrailRenderer__GetColorGradientCopy(TrailRenderer self) => GradientOf(Ln(self));
        public static void UnityEngine_TrailRenderer__SetColorGradient(TrailRenderer self, Gradient curve) => SetGradientOf(Lw(self), curve);
        public static void UnityEngine_TrailRenderer__get_startColor_Injected(TrailRenderer self, out Color ret) => ret = Ln(self).ColorAt(0f);
        public static void UnityEngine_TrailRenderer__set_startColor_Injected(TrailRenderer self, ref Color value) => Lw(self).SetColor(0, value);
        public static void UnityEngine_TrailRenderer__get_endColor_Injected(TrailRenderer self, out Color ret) => ret = Ln(self).ColorAt(1f);
        public static void UnityEngine_TrailRenderer__set_endColor_Injected(TrailRenderer self, ref Color value) => Lw(self).SetColor(1, value);
        public static void UnityEngine_TrailRenderer__get_textureScale_Injected(TrailRenderer self, out Vector2 ret) => ret = Ln(self).TextureScale;
        public static void UnityEngine_TrailRenderer__set_textureScale_Injected(TrailRenderer self, ref Vector2 value) => Lw(self).TextureScale = value;
        public static float UnityEngine_TrailRenderer__get_time(TrailRenderer self) => Tr(self).Time;
        public static void UnityEngine_TrailRenderer__set_time(TrailRenderer self, float value) => Tr(self).Time = value;
        public static float UnityEngine_TrailRenderer__get_minVertexDistance(TrailRenderer self) => Tr(self).MinVertexDistance;
        public static void UnityEngine_TrailRenderer__set_minVertexDistance(TrailRenderer self, float value) => Tr(self).MinVertexDistance = value;
        public static bool UnityEngine_TrailRenderer__get_autodestruct(TrailRenderer self) => Tr(self).Autodestruct;
        public static void UnityEngine_TrailRenderer__set_autodestruct(TrailRenderer self, bool value) => Tr(self).Autodestruct = value;
        public static bool UnityEngine_TrailRenderer__get_emitting(TrailRenderer self) => Tr(self).Emitting;
        /// <summary>Emitting again starts a new trail (the old one's rest goes: one line a renderer).</summary>
        public static void UnityEngine_TrailRenderer__set_emitting(TrailRenderer self, bool value)
        {
            var t = Tr(self);
            if (value && !t.Emitting) t.Clear();
            t.Emitting = value;
        }
        public static int UnityEngine_TrailRenderer__get_positionCount(TrailRenderer self) => Tr(self).Kept;
        public static void UnityEngine_TrailRenderer__Clear(TrailRenderer self) => Tr(self).Clear();
        public static int UnityEngine_TrailRenderer__GetPositions(TrailRenderer self, Vector3[] positions)
        {
            var t = Tr(self); int n = Math.Min(t.Kept, positions.Length);
            for (int i = 0; i < n; i++) positions[i] = t.Place(i);
            return n;
        }
        public static int UnityEngine_TrailRenderer__GetVisiblePositions(TrailRenderer self, Vector3[] positions) => UnityEngine_TrailRenderer__GetPositions(self, positions);
        public static void UnityEngine_TrailRenderer__AddPosition_Injected(TrailRenderer self, ref Vector3 position) => Tr(self).Add(position);
        public static void UnityEngine_TrailRenderer__AddPositions(TrailRenderer self, Vector3[] positions) { foreach (var p in positions) Tr(self).Add(p); }
        public static void UnityEngine_TrailRenderer__SetPosition_Injected(TrailRenderer self, int index, ref Vector3 position) => Tr(self).SetPlace(index, position);
        public static void UnityEngine_TrailRenderer__GetPosition_Injected(TrailRenderer self, int index, out Vector3 ret) => ret = Tr(self).Place(index);
    }
}
