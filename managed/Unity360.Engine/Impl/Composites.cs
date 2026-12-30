using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity360.Engine
{
    /// <summary>
    /// CompositeCollider2D: the shapes of the colliders on its body that are "used by composite", merged into closed paths
    /// (outer ones counter-clockwise, holes clockwise, as Unity's), in the composite's own space. Cult's rooms merge their
    /// island pieces so: the outline holds the player in, and the ground's sprite shape is made from each path.
    /// </summary>
    public static class Composites
    {
        /// <summary>The composite a collider's shape goes into: the live one on its rigidbody's object; null: it acts itself.</summary>
        public static NCollider2D Of(NCollider2D c)
        {
            var go = c.Rigidbody?.GameObject;
            if (go == null || c.Kind == ColliderKind.Composite) return null;
            var cs = go.Components;
            for (int i = 0; i < cs.Count; i++) if (cs[i] is NCollider2D k && k.Kind == ColliderKind.Composite && !k.Destroyed && k.Enabled) return k;
            return null;
        }

        /// <summary>A collider joined or left its composite, or was switched: a Synchronous one makes its paths again when next used.</summary>
        public static void Changed(NCollider2D c)
        {
            if (c.GameObject == null) return;
            var k = Of(c);
            if (k != null && !k.Manual) { k.PathsStale = true; k.Version++; }
        }

        /// <summary>CompositeCollider2D.GenerateGeometry.</summary>
        public static void Generate(NCollider2D composite)
        {
            composite.PathsStale = false;
            var body = composite.Rigidbody;
            var regions = new List<List<Vector2[]>>();
            if (body != null && composite.GameObject != null)
            {
                var toLocal = composite.GameObject.Transform.LocalToWorld.inverse;
                foreach (var c in Typed.Colliders)
                {
                    if (!c.UsedByComposite || c.Destroyed || !c.Enabled || c.GameObject == null || c.GameObject.IsAsset || !c.GameObject.ActiveInHierarchy) continue;
                    if (c.Rigidbody != body || c.Kind == ColliderKind.Composite) continue;
                    var loops = LoopsOf(c, toLocal);
                    if (loops.Count > 0) regions.Add(loops);
                }
            }
            composite.Paths = Union(regions);
            composite.Version++;
        }

        // A collider's closed outlines in the composite's space: polygon paths, a box's corners, a circle or capsule as 32 points.
        static List<Vector2[]> LoopsOf(NCollider2D c, Matrix4x4 toLocal)
        {
            var m = toLocal * c.GameObject.Transform.LocalToWorld;
            Vector2 P(Vector2 v) { var w = m.MultiplyPoint3x4(new Vector3(v.x + c.Offset.x, v.y + c.Offset.y, 0f)); return new Vector2(w.x, w.y); }
            var r = new List<Vector2[]>();
            void Add(Vector2[] local) { if (local.Length < 3) return; var o = new Vector2[local.Length]; for (int i = 0; i < o.Length; i++) o[i] = P(local[i]); r.Add(o); }
            float hx = c.Size.x / 2f, hy = c.Size.y / 2f;
            switch (c.Kind)
            {
                case ColliderKind.Polygon: foreach (var p in c.Paths) Add(p); break;
                case ColliderKind.Box: Add(new[] { new Vector2(-hx, -hy), new Vector2(hx, -hy), new Vector2(hx, hy), new Vector2(-hx, hy) }); break;
                case ColliderKind.Circle:
                case ColliderKind.Capsule:
                    {
                        bool circle = c.Kind == ColliderKind.Circle, vertical = c.Direction == CapsuleDirection2D.Vertical;
                        float rad = circle ? c.Radius : vertical ? hx : hy;
                        float half = circle ? 0f : Math.Max(0f, (vertical ? hy : hx) - rad);
                        var pts = new Vector2[32];
                        for (int i = 0; i < 32; i++)
                        {
                            double a = (i + 0.5) * Math.PI / 16;
                            float x = (float)Math.Cos(a) * rad, y = (float)Math.Sin(a) * rad;
                            if (vertical) y += y > 0 ? half : -half; else x += x > 0 ? half : -half;
                            pts[i] = new Vector2(x, y);
                        }
                        Add(pts);
                        break;
                    }
            }
            return r;
        }

        const float Near = 1e-3f;   // points this close are one (Unity's default vertex distance is 0.0005)

        /// <summary>
        /// The outline of the union of regions (each a set of closed loops, filled by the even-odd rule). Every edge is cut
        /// where another region's edges meet it; the parts inside another region go, as do two regions' shared borders; what is
        /// left is joined into loops with the inside on the left.
        /// </summary>
        public static List<Vector2[]> Union(List<List<Vector2[]>> regions)
        {
            int n = regions.Count;
            var loops = new List<Vector2[]>[n];
            var boxes = new Rect[n];
            for (int r = 0; r < n; r++)
            {
                loops[r] = new List<Vector2[]>();
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int i = 0; i < regions[r].Count; i++)
                {
                    var l = Geometry.Ccw(regions[r][i]);
                    int depth = 0;
                    for (int j = 0; j < regions[r].Count; j++) if (i != j && Geometry.Contains(regions[r][j], l[0])) depth++;
                    if ((depth & 1) != 0) { l = (Vector2[])l.Clone(); Array.Reverse(l); }
                    loops[r].Add(l);
                    foreach (var p in l) { x0 = Math.Min(x0, p.x); y0 = Math.Min(y0, p.y); x1 = Math.Max(x1, p.x); y1 = Math.Max(y1, p.y); }
                }
                boxes[r] = Rect.MinMaxRect(x0 - Near, y0 - Near, x1 + Near, y1 + Near);
            }
            // points within Near of each other share an index
            var points = new List<Vector2>();
            var grid = new Dictionary<(int, int), List<int>>();
            const float cell = 0.01f;
            int Point(Vector2 p)
            {
                int cx = (int)Math.Floor(p.x / cell), cy = (int)Math.Floor(p.y / cell);
                for (int y = cy - 1; y <= cy + 1; y++)
                    for (int x = cx - 1; x <= cx + 1; x++)
                        if (grid.TryGetValue((x, y), out var at))
                            foreach (int k in at) if ((points[k] - p).sqrMagnitude <= Near * Near) return k;
                if (!grid.TryGetValue((cx, cy), out var own)) grid[(cx, cy)] = own = new List<int>();
                own.Add(points.Count);
                points.Add(p);
                return points.Count - 1;
            }
            foreach (var rl in loops) foreach (var l in rl) foreach (var p in l) Point(p);

            var kept = new HashSet<(int, int)>();
            var next = new Dictionary<int, List<int>>();
            var cuts = new List<float>();
            for (int r = 0; r < n; r++)
                foreach (var l in loops[r])
                    for (int e = 0; e < l.Length; e++)
                    {
                        Vector2 a = l[e], b = l[(e + 1) % l.Length], d = b - a;
                        float len = d.magnitude;
                        if (len < Near) continue;
                        var u = d / len;
                        cuts.Clear(); cuts.Add(0f); cuts.Add(len);
                        var eb = Rect.MinMaxRect(Math.Min(a.x, b.x), Math.Min(a.y, b.y), Math.Max(a.x, b.x), Math.Max(a.y, b.y));
                        for (int o = 0; o < n; o++)
                        {
                            if (o == r || eb.xMin > boxes[o].xMax || eb.xMax < boxes[o].xMin || eb.yMin > boxes[o].yMax || eb.yMax < boxes[o].yMin) continue;
                            foreach (var ol in loops[o])
                                for (int f = 0; f < ol.Length; f++) Cut(a, u, len, ol[f], ol[(f + 1) % ol.Length], cuts);
                        }
                        cuts.Sort();
                        for (int k = 0; k + 1 < cuts.Count; k++)
                        {
                            if (cuts[k + 1] - cuts[k] < Near) { cuts[k + 1] = cuts[k]; continue; }
                            var mid = a + u * ((cuts[k] + cuts[k + 1]) * 0.5f);
                            bool keep = true;
                            for (int o = 0; o < n && keep; o++)
                            {
                                if (o == r || !boxes[o].Contains(mid)) continue;
                                int side = Border(loops[o], mid, u);
                                // on the other's border: the same way (one of the two stays), the other way (inside the union)
                                if (side != 0) keep = side > 0 && r < o;
                                else keep = !Inside(loops[o], mid);
                            }
                            if (!keep) continue;
                            int p = Point(a + u * cuts[k]), q = Point(a + u * cuts[k + 1]);
                            if (p == q || !kept.Add((p, q))) continue;
                            if (!next.TryGetValue(p, out var outs)) next[p] = outs = new List<int>();
                            outs.Add(q);
                        }
                    }

            var result = new List<Vector2[]>();
            var starts = new List<int>(next.Keys);
            var path = new List<int>();
            foreach (int s in starts)
                while (next[s].Count > 0)
                {
                    path.Clear();
                    int at = s, from = -1;
                    while (true)
                    {
                        if (!next.TryGetValue(at, out var outs) || outs.Count == 0) { path.Clear(); break; }   // an open end: dropped
                        int pick = 0;
                        if (outs.Count > 1 && from >= 0)
                        {
                            // several ways on (loops touching at a point): the sharpest left turn stays on this loop
                            var din = points[at] - points[from];
                            double best = double.MinValue;
                            for (int i = 0; i < outs.Count; i++)
                            {
                                var dout = points[outs[i]] - points[at];
                                double turn = Math.Atan2(din.x * dout.y - din.y * dout.x, din.x * dout.x + din.y * dout.y);
                                if (turn > best) { best = turn; pick = i; }
                            }
                        }
                        path.Add(at);
                        int to = outs[pick];
                        outs.RemoveAt(pick);
                        from = at; at = to;
                        if (at == s) break;
                    }
                    if (path.Count >= 3) { var loop = Tidy(path, points); if (loop != null) result.Add(loop); }
                }
            return result;
        }

        // Where segment p-q meets the edge a + u * t (0..len): its crossing, or its ends lying on the edge.
        static void Cut(Vector2 a, Vector2 u, float len, Vector2 p, Vector2 q, List<float> cuts)
        {
            float sp = u.x * (p.y - a.y) - u.y * (p.x - a.x), sq = u.x * (q.y - a.y) - u.y * (q.x - a.x);
            if ((sp > Near && sq > Near) || (sp < -Near && sq < -Near)) return;
            float tp = (p.x - a.x) * u.x + (p.y - a.y) * u.y, tq = (q.x - a.x) * u.x + (q.y - a.y) * u.y;
            bool onP = Math.Abs(sp) <= Near, onQ = Math.Abs(sq) <= Near;
            if (onP && tp > Near && tp < len - Near) cuts.Add(tp);
            if (onQ && tq > Near && tq < len - Near) cuts.Add(tq);
            if (onP || onQ) return;
            float t = tp + (tq - tp) * (sp / (sp - sq));
            if (t > Near && t < len - Near) cuts.Add(t);
        }

        // 1: p lies on an edge running the way of u, -1: on one running against it, 0: on none.
        static int Border(List<Vector2[]> loops, Vector2 p, Vector2 u)
        {
            foreach (var l in loops)
                for (int i = 0; i < l.Length; i++)
                {
                    Vector2 a = l[i], e = l[(i + 1) % l.Length] - a;
                    float len = e.magnitude;
                    if (len < Near) continue;
                    e /= len;
                    float t = (p.x - a.x) * e.x + (p.y - a.y) * e.y, s = e.x * (p.y - a.y) - e.y * (p.x - a.x);
                    if (Math.Abs(s) > Near || t < -Near || t > len + Near) continue;
                    float along = e.x * u.x + e.y * u.y;
                    if (Math.Abs(along) > 0.99f) return along > 0 ? 1 : -1;
                }
            return 0;
        }

        static bool Inside(List<Vector2[]> loops, Vector2 p)
        {
            bool c = false;
            foreach (var l in loops) if (Geometry.Contains(l, p)) c = !c;
            return c;
        }

        // Points in the middle of straight runs left out; null for a sliver.
        static Vector2[] Tidy(List<int> path, List<Vector2> points)
        {
            var o = new List<Vector2>(path.Count);
            foreach (int k in path) o.Add(points[k]);
            for (int i = 0; i < o.Count && o.Count > 3;)
            {
                Vector2 a = o[(i + o.Count - 1) % o.Count], b = o[i], c = o[(i + 1) % o.Count];
                var ac = c - a;
                float len = ac.magnitude;
                float off = len < Near ? 0f : Math.Abs(ac.x * (b.y - a.y) - ac.y * (b.x - a.x)) / len;
                if (off < Near * 0.5f && Vector2.Dot(b - a, c - b) > 0f) o.RemoveAt(i); else i++;
            }
            double area = 0;
            for (int i = 0; i < o.Count; i++) { var a = o[i]; var b = o[(i + 1) % o.Count]; area += (double)a.x * b.y - (double)a.y * b.x; }
            return Math.Abs(area) < 1e-4 ? null : o.ToArray();
        }

        /// <summary>Collider2D.ClosestPoint: the position itself inside the collider, else the nearest point of its outline.</summary>
        public static Vector2 Closest(NCollider2D c, Vector2 p)
        {
            float best = float.MaxValue; var r = p;
            foreach (var s in c.Shapes())
            {
                Vector2 q;
                if (s.Pts.Length == 0) continue;
                if (s.Pts.Length >= 3 && Geometry.Distance(s, p) <= 0f) return p;
                q = s.Pts[0];
                if (s.Pts.Length > 1)
                {
                    float bd = float.MaxValue;
                    for (int i = 0; i < (s.Pts.Length == 2 ? 1 : s.Pts.Length); i++)
                    {
                        Vector2 a = s.Pts[i], e = s.Pts[(i + 1) % s.Pts.Length] - a;
                        float l2 = e.x * e.x + e.y * e.y;
                        float t = l2 > 0f ? Mathf.Clamp01(((p.x - a.x) * e.x + (p.y - a.y) * e.y) / l2) : 0f;
                        var k = a + e * t;
                        float kd = (p - k).sqrMagnitude;
                        if (kd < bd) { bd = kd; q = k; }
                    }
                }
                var d = p - q;
                float dist = d.magnitude;
                if (s.R > 0f) { if (dist <= s.R) return p; q += d / dist * s.R; dist -= s.R; }
                if (dist < best) { best = dist; r = q; }
            }
            return r;
        }
    }
}
