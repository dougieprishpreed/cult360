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
        /// wherever another meets it or has a corner within Near of it, until none does; what is left meets only at corners, so
        /// each piece has one state on either side, and those with the inside on one side alone close into loops (the inside on
        /// the left) however nearly two regions' borders coincide.
        /// </summary>
        public static List<Vector2[]> Union(List<List<Vector2[]>> regions)
        {
            var px = new List<double>(); var py = new List<double>();
            var grid = new Dictionary<(int, int), List<int>>();
            const double cell = 0.01;
            // points within Near of each other share an index
            int Point(double x, double y)
            {
                int cx = (int)Math.Floor(x / cell), cy = (int)Math.Floor(y / cell);
                for (int gy = cy - 1; gy <= cy + 1; gy++)
                    for (int gx = cx - 1; gx <= cx + 1; gx++)
                        if (grid.TryGetValue((gx, gy), out var at))
                            foreach (int k in at) { double ex = px[k] - x, ey = py[k] - y; if (ex * ex + ey * ey <= Near * Near) return k; }
                if (!grid.TryGetValue((cx, cy), out var own)) grid[(cx, cy)] = own = new List<int>();
                own.Add(px.Count); px.Add(x); py.Add(y);
                return px.Count - 1;
            }
            // the pieces: a region's piece met twice is none (even-odd)
            var pieces = new HashSet<(int A, int B, int R)>();
            void Toggle(HashSet<(int A, int B, int R)> to, int a, int b, int r)
            {
                if (a == b) return;
                var k = a < b ? (a, b, r) : (b, a, r);
                if (!to.Remove(k)) to.Add(k);
            }
            for (int r = 0; r < regions.Count; r++)
                foreach (var l in regions[r])
                {
                    if (l.Length < 3) continue;
                    int first = Point(l[0].x, l[0].y), last = first;
                    for (int i = 1; i < l.Length; i++) { int k = Point(l[i].x, l[i].y); Toggle(pieces, last, k, r); last = k; }
                    Toggle(pieces, last, first, r);
                }

            var cuts = new List<(double T, int P)>();
            for (int round = 0; round < 16; round++)
            {
                var all = new (int A, int B, int R)[pieces.Count];
                pieces.CopyTo(all);
                var done = new HashSet<(int A, int B, int R)>();
                bool cut = false;
                int corners = px.Count;
                foreach (var e in all)
                {
                    double ax = px[e.A], ay = py[e.A], dx = px[e.B] - ax, dy = py[e.B] - ay, len = Math.Sqrt(dx * dx + dy * dy);
                    dx /= len; dy /= len;
                    double x0 = Math.Min(ax, px[e.B]) - Near, x1 = Math.Max(ax, px[e.B]) + Near, y0 = Math.Min(ay, py[e.B]) - Near, y1 = Math.Max(ay, py[e.B]) + Near;
                    cuts.Clear();
                    for (int k = 0; k < corners; k++)
                    {
                        double x = px[k], y = py[k];
                        if (x < x0 || x > x1 || y < y0 || y > y1 || k == e.A || k == e.B) continue;
                        double t = (x - ax) * dx + (y - ay) * dy;
                        if (t > 0 && t < len && Math.Abs(dx * (y - ay) - dy * (x - ax)) <= Near) cuts.Add((t, k));
                    }
                    foreach (var o in all)
                    {
                        if (o.A == e.A || o.B == e.B || o.A == e.B || o.B == e.A) continue;
                        double cx = px[o.A], cy = py[o.A], fx = px[o.B], fy = py[o.B];
                        if ((cx < x0 && fx < x0) || (cx > x1 && fx > x1) || (cy < y0 && fy < y0) || (cy > y1 && fy > y1)) continue;
                        double sp = dx * (cy - ay) - dy * (cx - ax), sq = dx * (fy - ay) - dy * (fx - ax);
                        if (Math.Abs(sp) <= Near || Math.Abs(sq) <= Near || (sp > 0) == (sq > 0)) continue;   // an end near this edge cuts it above
                        double s = sp / (sp - sq), x = cx + (fx - cx) * s, y = cy + (fy - cy) * s, t = (x - ax) * dx + (y - ay) * dy;
                        if (t > Near && t < len - Near) { int k = Point(x, y); if (k != e.A && k != e.B) cuts.Add((t, k)); }
                    }
                    if (cuts.Count == 0) { Toggle(done, e.A, e.B, e.R); continue; }
                    cut = true;
                    cuts.Sort((a, b) => a.T != b.T ? a.T.CompareTo(b.T) : a.P.CompareTo(b.P));
                    int from = e.A;
                    foreach (var c in cuts) { Toggle(done, from, c.P, e.R); from = c.P; }
                    Toggle(done, from, e.B, e.R);
                }
                pieces = done;
                if (!cut) break;
            }

            // the same piece of several regions is one, with the regions it borders
            var sorted = new List<(int A, int B, int R)>(pieces);
            sorted.Sort((a, b) => a.A != b.A ? a.A.CompareTo(b.A) : a.B != b.B ? a.B.CompareTo(b.B) : a.R.CompareTo(b.R));
            var beyond = new bool[regions.Count];
            var next = new Dictionary<int, List<int>>();
            for (int i = 0, end; i < sorted.Count; i = end)
            {
                var e = sorted[i];
                for (end = i + 1; end < sorted.Count && sorted[end].A == e.A && sorted[end].B == e.B; end++) { }
                // a ray from its middle, across it: which regions lie just beyond it, and (those it borders turned over) before it
                bool up = Math.Abs(px[e.B] - px[e.A]) >= Math.Abs(py[e.B] - py[e.A]);
                var along = up ? px : py; var across = up ? py : px;
                double mx = (along[e.A] + along[e.B]) * 0.5, my = (across[e.A] + across[e.B]) * 0.5;
                Array.Clear(beyond, 0, beyond.Length);
                for (int k = 0; k < sorted.Count; k++)
                {
                    if (k == i) { k = end - 1; continue; }
                    var o = sorted[k];
                    double ox = along[o.A], ux = along[o.B];
                    if ((ox > mx) == (ux > mx)) continue;
                    if (across[o.A] + (across[o.B] - across[o.A]) * ((mx - ox) / (ux - ox)) > my) beyond[o.R] = !beyond[o.R];
                }
                bool after = false, before = false;
                foreach (bool b in beyond) after |= b;
                for (int k = i; k < end; k++) beyond[sorted[k].R] = !beyond[sorted[k].R];
                foreach (bool b in beyond) before |= b;
                if (after == before) continue;
                // the inside on the left: above an edge going right, beside (x less) one going up
                bool forward = (along[e.B] > along[e.A]) == (up ? after : !after) ;
                int p = forward ? e.A : e.B, q = forward ? e.B : e.A;
                if (!next.TryGetValue(p, out var outs)) next[p] = outs = new List<int>();
                outs.Add(q);
            }

            var points = new List<Vector2>(px.Count);
            for (int i = 0; i < px.Count; i++) points.Add(new Vector2((float)px[i], (float)py[i]));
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
