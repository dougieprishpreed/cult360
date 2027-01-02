using System;
using System.Collections;
using System.Collections.Generic;
using Unity360.Engine;
using UnityEngine;

namespace Cult360.Player
{
    // Cult's Assembly-CSharp has global Clock, Platform and Tree types: the engine's win inside this namespace
    using Clock = Unity360.Engine.Clock;
    using Platform = Unity360.Engine.Platform;
    using Tree = Unity360.Engine.Tree;

    // Unity lifecycle semantics the engine must reproduce, checked through the
    // real (patched) UnityEngine assemblies. Each expectation is Unity's
    // documented behaviour.
    public class ProbeBehaviour : MonoBehaviour
    {
        public static readonly List<string> Events = new List<string>();
        public int value = 1;                 // serialized
        [SerializeField] int hidden = 2;      // serialized
        [NonSerialized] public int transientValue = 3;
        public ProbeBehaviour partner;        // reference inside the hierarchy
        public Transform childRef;
        public int updates, fixedUpdates;
        public int Hidden { get => hidden; set => hidden = value; }

        void Awake() => Events.Add("Awake " + name);
        void OnEnable() => Events.Add("OnEnable " + name);
        void Start() => Events.Add("Start " + name);
        void Update() { updates++; if (updates == 1) Events.Add("Update " + name); }
        void FixedUpdate() => fixedUpdates++;
        void OnDisable() => Events.Add("OnDisable " + name);
        void OnDestroy() => Events.Add("OnDestroy " + name);
        void Ping(int x) => Events.Add("Ping " + x);
    }

    public class ContactBehaviour : MonoBehaviour
    {
        public int Entered; public ContactPoint2D First;
        void OnCollisionEnter2D(Collision2D c) { Entered++; if (c.contacts.Length == 1 && c.contactCount == 1) First = c.GetContact(0); }
    }

    public class StopBehaviour : MonoBehaviour { public int Stopped; void OnParticleSystemStopped() => Stopped++; }

    public class RoutineBehaviour : MonoBehaviour
    {
        public static readonly List<string> Log = new List<string>();
        IEnumerator Start()
        {
            Log.Add("start f" + Time.frameCount);
            yield return null;
            Log.Add("after null f" + Time.frameCount);
            yield return new WaitForSeconds(0.5f);
            Log.Add("after wait t" + Time.time.ToString("0.00"));
            yield return StartCoroutine(Inner());
            Log.Add("after inner f" + Time.frameCount);
        }
        IEnumerator Inner()
        {
            Log.Add("inner f" + Time.frameCount);
            yield return null;
            yield return null;
            Log.Add("inner end f" + Time.frameCount);
        }
        public IEnumerator Forever() { while (true) { Log.Add("tick f" + Time.frameCount); yield return null; } }
    }

    internal static class SelfTest
    {
        static int fails, passes;
        static void Check(bool ok, string what)
        {
            if (ok) passes++; else fails++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        }

        const float Dt = 1f / 60f;
        static void Frames(int n) { for (int i = 0; i < n; i++) PlayerLoop.Frame(Dt); }

        public static int Run()
        {
            Unity360.Engine.Scenes.Create("selftest", 0);
            var ev = ProbeBehaviour.Events;

            // Awake + OnEnable inside AddComponent; Start before the first Update.
            var a = new GameObject("A");
            var pa = a.AddComponent<ProbeBehaviour>();
            Check(string.Join(",", ev) == "Awake A,OnEnable A", "AddComponent runs Awake then OnEnable immediately: " + string.Join(",", ev));
            ev.Clear();
            Frames(1);
            Check(string.Join(",", ev) == "Start A,Update A", "Start precedes the first Update: " + string.Join(",", ev));
            Check(a.GetComponent<ProbeBehaviour>() == pa && a.GetComponent<Rigidbody2D>() == null, "GetComponent<T> fast path");
            Check(pa.GetInstanceID() != 0 && pa.GetInstanceID() != a.GetInstanceID(), "component and GameObject have distinct instance ids");

            // Deactivation: OnDisable; reactivation: OnEnable, no second Awake/Start.
            ev.Clear();
            a.SetActive(false);
            int u = pa.updates;
            Frames(2);
            a.SetActive(true);
            Frames(1);
            Check(string.Join(",", ev) == "OnDisable A,OnEnable A" && pa.updates == u + 1, "SetActive(false/true): " + string.Join(",", ev));

            // Fixed steps: 0.02 s fixed step at 60 fps -> 50 per second.
            int f0 = pa.fixedUpdates;
            Frames(60);
            Check(Math.Abs(pa.fixedUpdates - f0 - 50) <= 1, "FixedUpdate runs 50 times per second: " + (pa.fixedUpdates - f0));

            // Transforms.
            var parent = new GameObject("P").transform;
            var child = new GameObject("C").transform;
            parent.position = new Vector3(10, 0, 0);
            parent.localScale = new Vector3(2, 2, 1);
            child.SetParent(parent, false);
            child.localPosition = new Vector3(1, 1, 0);
            Check(Near(child.position, new Vector3(12, 2, 0)), "child world position through parent TRS: " + child.position);
            parent.rotation = Quaternion.Euler(0, 0, 90);
            Check(Near(child.position, new Vector3(8, 2, 0)), "parent rotation moves the child: " + child.position);
            child.SetParent(null, true);
            Check(Near(child.position, new Vector3(8, 2, 0)) && child.parent == null, "SetParent(null, true) keeps the world position");
            Check(Near(Quaternion.Euler(30, 45, 60).eulerAngles, new Vector3(30, 45, 60)), "Euler round trip: " + Quaternion.Euler(30, 45, 60).eulerAngles);
            Check(parent.Find("C") == null && child.root == child, "Find/root after reparenting");

            // Coroutines.
            var r = new GameObject("R").AddComponent<RoutineBehaviour>();
            int start = Time.frameCount;
            Frames(70);
            var log = string.Join(" | ", RoutineBehaviour.Log);
            Console.WriteLine("  routine: " + log);
            Check(RoutineBehaviour.Log.Count == 6 && RoutineBehaviour.Log[0] == "start f" + (start + 1) && RoutineBehaviour.Log[1] == "after null f" + (start + 2),
                  "IEnumerator Start: runs to first yield in Start, yield null resumes next frame");
            Check(RoutineBehaviour.Log[3] == RoutineBehaviour.Log[3] && RoutineBehaviour.Log[4].StartsWith("inner end"), "nested StartCoroutine yields until the inner routine ends");
            int before = RoutineBehaviour.Log.Count;
            var forever = r.StartCoroutine(r.Forever());
            int ticks = RoutineBehaviour.Log.Count;
            Check(ticks == before + 1, "StartCoroutine runs the body to its first yield at once");
            Frames(3);
            r.StopCoroutine(forever);
            Frames(3);
            Check(RoutineBehaviour.Log.Count - ticks == 3, "a yield-null loop resumes once per frame until StopCoroutine: " + (RoutineBehaviour.Log.Count - ticks));
            r.StartCoroutine(r.Forever());
            ticks = RoutineBehaviour.Log.Count;
            r.gameObject.SetActive(false);
            r.gameObject.SetActive(true);
            Frames(3);
            Check(RoutineBehaviour.Log.Count == ticks, "deactivating a GameObject stops its coroutines");

            // SendMessage.
            ev.Clear();
            a.SendMessage("Ping", 7);
            Check(string.Join(",", ev) == "Ping 7", "SendMessage with an argument");

            // Instantiate: serialized fields copied, references inside remapped, Awake on the copy.
            var tmpl = new GameObject("T");
            var tc = new GameObject("TC");
            tc.transform.SetParent(tmpl.transform, false);
            var tp = tmpl.AddComponent<ProbeBehaviour>();
            tp.value = 42; tp.Hidden = 43; tp.transientValue = 44; tp.partner = tp; tp.childRef = tc.transform;
            ev.Clear();
            var copy = UnityEngine.Object.Instantiate(tp, new Vector3(5, 6, 0), Quaternion.identity);
            Check(copy != tp && copy.name == "T(Clone)" && copy.value == 42 && copy.Hidden == 43 && copy.transientValue == 3,
                  "Instantiate copies serialized fields only");
            Check(copy.partner == copy && copy.childRef != tc.transform && copy.childRef.parent == copy.transform,
                  "Instantiate remaps references inside the copied hierarchy");
            Check(string.Join(",", ev) == "Awake T(Clone),OnEnable T(Clone)" && Near(copy.transform.position, new Vector3(5, 6, 0)),
                  "the copy is awake at the given position: " + string.Join(",", ev));

            // Destroy: deferred to the end of the frame; then fake null.
            ev.Clear();
            UnityEngine.Object.Destroy(a);
            Check(a != null && ev.Count == 0, "Destroy is deferred");
            Frames(1);
            Check(a == null && pa == null && (object)pa != null && pa.GetInstanceID() == 0, "destroyed objects compare equal to null");
            var aev = ev.FindAll(e => e.EndsWith(" A"));
            Check(string.Join(",", aev) == "OnDisable A,OnDestroy A", "Destroy calls OnDisable then OnDestroy: " + string.Join(",", aev));

            // Lists handed to the engine: grown and shrunk in place, of values and of references.
            {
                var lv = new List<Vector3> { Vector3.up }; Unity360.Engine.Icalls.L_UnityEngine_NoAllocHelpers__ResizeList(lv, 40);
                var lm = new List<Material>(); Unity360.Engine.Icalls.L_UnityEngine_NoAllocHelpers__ResizeList(lm, 3);
                var arr = Unity360.Engine.Icalls.L_UnityEngine_NoAllocHelpers__ExtractArrayFromList(lm) as Material[];
                Check(lv.Count == 40 && lv[0] == Vector3.up && lm.Count == 3 && arr != null && arr.Length >= 3, "a list resized in place keeps its type: " + lv.Count + ", " + lm.Count + ", " + arr?.GetType());
                Unity360.Engine.Icalls.L_UnityEngine_NoAllocHelpers__ResizeList(lm, 1); Unity360.Engine.Icalls.L_UnityEngine_NoAllocHelpers__ResizeList(lv, 1);
                Check(lm.Count == 1 && lv.Count == 1 && lv[0] == Vector3.up, "and made short again");
                var mr = new GameObject("Two").AddComponent<MeshRenderer>(); mr.sharedMaterials = new Material[2];
                mr.GetSharedMaterials(lm);
                Check(lm.Count == 2, "GetSharedMaterials fills a list: " + lm.Count);
            }

            // CompositeCollider2D: outlines of merged shapes; queries against them.
            {
                Vector2[] Box(float x0, float y0, float x1, float y1) => new[] { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
                float Area(Vector2[] p) { float s = 0; for (int i = 0; i < p.Length; i++) { var q = p[(i + 1) % p.Length]; s += p[i].x * q.y - q.x * p[i].y; } return s / 2; }
                List<Vector2[]> U(params Vector2[][] r) { var l = new List<List<Vector2[]>>(); foreach (var p in r) l.Add(new List<Vector2[]> { p }); return Unity360.Engine.Composites.Union(l); }
                string Sum(List<Vector2[]> l) { var s = new List<string>(); foreach (var p in l) s.Add(p.Length + ":" + Area(p).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)); s.Sort(StringComparer.Ordinal); return string.Join(" ", s); }
                string r1 = Sum(U(Box(0, 0, 2, 2), Box(1, 1, 3, 3))), r2 = Sum(U(Box(0, 0, 2, 2), Box(2, 0, 4, 2))), r3 = Sum(U(Box(0, 0, 4, 4), Box(1, 1, 2, 2))),
                    r4 = Sum(U(Box(0, 0, 5, 1), Box(0, 4, 5, 5), Box(0, 0, 1, 5), Box(4, 0, 5, 5))), r5 = Sum(U(Box(0, 0, 1, 1), Box(3, 0, 4, 1))), r6 = Sum(U(Box(0, 0, 2, 2), Box(0, 0, 2, 2))),
                    r7 = Sum(U(Box(0, 0, 4, 2), Box(1, 2, 2, 4)));
                Check(r1 == "8:7", "union of overlapping boxes: " + r1);
                Check(r2 == "4:8", "union of boxes sharing a side: " + r2);
                Check(r3 == "4:16", "a box inside another adds nothing: " + r3);
                Check(r4 == "4:-9 4:25", "four walls: an outline and a hole: " + r4);
                Check(r5 == "4:1 4:1", "boxes apart stay apart: " + r5);
                Check(r6 == "4:4", "the same box twice: " + r6);
                Check(r7 == "8:10", "a box standing on part of a side: " + r7);

                // rounded rooms laid almost on their like, corridors on their sides, folds: the union holds what any of them does
                {
                    bool In(List<Vector2[]> ls, Vector2 p) { bool c = false; foreach (var l in ls) for (int i = 0, j = l.Length - 1; i < l.Length; j = i++) if ((l[i].y > p.y) != (l[j].y > p.y) && p.x < (l[j].x - l[i].x) * (p.y - l[i].y) / (l[j].y - l[i].y) + l[i].x) c = !c; return c; }
                    float Off(List<Vector2[]> ls, Vector2 p) { float b = 1e9f; foreach (var l in ls) for (int i = 0; i < l.Length; i++) { Vector2 a = l[i], e = l[(i + 1) % l.Length] - a; float t = Mathf.Clamp01(Vector2.Dot(p - a, e) / Math.Max(e.sqrMagnitude, 1e-12f)); b = Math.Min(b, (p - a - e * t).magnitude); } return b; }
                    var rnd = new System.Random(5);
                    float R(float a, float b) => a + (float)rnd.NextDouble() * (b - a);
                    int wrong = 0, seen = 0, empty = 0;
                    for (int round = 0; round < 400; round++)
                    {
                        var regions = new List<List<Vector2[]>>();
                        int n = rnd.Next(8, 30);
                        var ring = new Vector2[n];
                        for (int i = 0; i < n; i++) { float an = (i + R(0f, 0.8f)) * Mathf.PI * 2f / n, rad = R(5f, 7f); ring[i] = new Vector2(Mathf.Cos(an) * rad, Mathf.Sin(an) * rad); }
                        regions.Add(new List<Vector2[]> { ring });
                        for (int again = rnd.Next(1, 4); again > 0; again--)
                        {
                            // the same outline again: points moved by next to nothing, some gone, some added on its sides
                            float by = new[] { 0f, 1e-4f, 5e-4f, 1e-3f, 2e-3f, 1e-2f }[rnd.Next(6)];
                            var like = new List<Vector2>();
                            for (int i = 0; i < n; i++)
                            {
                                if (rnd.Next(12) == 0) continue;
                                like.Add(ring[i] + new Vector2(R(-by, by), R(-by, by)));
                                if (rnd.Next(4) == 0) like.Add(Vector2.Lerp(ring[i], ring[(i + 1) % n], R(0.1f, 0.9f)) + new Vector2(R(-by, by), R(-by, by)));
                                if (rnd.Next(12) == 0) { like.Add(ring[i] + new Vector2(R(-2f, 2f), R(-2f, 2f))); like.Add(ring[i] + new Vector2(R(-by, by), R(-by, by))); }
                            }
                            regions.Add(new List<Vector2[]> { like.ToArray() });
                        }
                        for (int c = rnd.Next(0, 5); c > 0; c--) { float x = R(-6f, 4f), y = rnd.Next(2) == 0 ? 4f : -11f; regions.Add(new List<Vector2[]> { Box(x, y, x + 2f, y + 7f) }); }
                        var whole = Unity360.Engine.Composites.Union(regions);
                        if (whole.Count == 0) empty++;
                        for (int k = 0; k < 120; k++)
                        {
                            var p = new Vector2(R(-9f, 9f), R(-12f, 12f));
                            bool any = false; float off = 1e9f;
                            foreach (var g in regions) { any |= In(g, p); off = Math.Min(off, Off(g, p)); }
                            if (off < 0.02f) continue;
                            seen++; if (In(whole, p) != any) wrong++;
                        }
                    }
                    Check(wrong == 0 && empty == 0 && seen > 30000, "unions of near-alike shapes: " + wrong + " of " + seen + " points wrong, " + empty + " without an outline");
                }

                {   // what a layout sets, known to the animations while it is on (Cult360.Fixes.LayoutDriven)
                    var row = new GameObject("Layout row", typeof(RectTransform)); var cell = new GameObject("Layout cell", typeof(RectTransform));
                    cell.transform.SetParent(row.transform, false);
                    var group = row.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
                    UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)row.transform);
                    var nr = (NRectTransform)Objects.Of(cell.transform);
                    bool on = nr.Driven(DrivenTransformProperties.AnchoredPositionX) && nr.Driven(DrivenTransformProperties.AnchoredPositionY), turn = nr.Driven(DrivenTransformProperties.Rotation);
                    group.enabled = false; bool off = nr.Driven(DrivenTransformProperties.AnchoredPositionX); group.enabled = true;
                    cell.transform.SetParent(null, false); bool away = nr.Driven(DrivenTransformProperties.AnchoredPositionX);
                    Check(on && !turn && !off && !away, "a layout's rects: placed by it " + on + ", turned " + turn + ", when off " + off + ", out of it " + away);
                    UnityEngine.Object.DestroyImmediate(cell); UnityEngine.Object.DestroyImmediate(row);
                }

                var room = new GameObject("Room");
                var rb = room.AddComponent<Rigidbody2D>(); rb.bodyType = RigidbodyType2D.Static;
                var comp = room.AddComponent<CompositeCollider2D>();
                comp.generationType = CompositeCollider2D.GenerationType.Manual;
                foreach (float x in new[] { 100f, 104f })
                {
                    var piece = new GameObject("Piece"); piece.transform.SetParent(room.transform, false); piece.transform.localPosition = new Vector3(x, 100f, 0f);
                    var pc = piece.AddComponent<PolygonCollider2D>(); pc.pathCount = 1; pc.SetPath(0, Box(-2, -2, 2, 2)); pc.usedByComposite = true;
                }
                comp.geometryType = CompositeCollider2D.GeometryType.Polygons;
                comp.GenerateGeometry();
                Check(comp.pathCount == 1 && comp.GetPathPointCount(0) == 4, "a room of two pieces has one path of four points: " + comp.pathCount + ", " + comp.GetPathPointCount(0));
                Check(Physics2D.OverlapCircle(new Vector2(102, 100), 0.1f) == comp && comp.ClosestPoint(new Vector2(102, 100)) == new Vector2(102, 100), "inside a solid composite: the composite, not its pieces");
                comp.geometryType = CompositeCollider2D.GeometryType.Outlines;
                Check(Physics2D.OverlapCircle(new Vector2(102, 100), 0.1f) == null, "an outline's inside is empty");
                var hit = Physics2D.Raycast(new Vector2(102, 100), Vector2.right, 50f);
                Check(hit.collider == comp && Math.Abs(hit.distance - 4f) < 1e-3f, "a ray from inside meets the outline: " + (hit.collider == null ? "nothing" : hit.collider.name) + " at " + hit.distance);
                Check((comp.ClosestPoint(new Vector2(110, 100)) - new Vector2(106, 100)).magnitude < 1e-3f, "closest point on the outline: " + comp.ClosestPoint(new Vector2(110, 100)));

                // the outline holds a dynamic body in
                var ball = new GameObject("Ball"); ball.transform.position = new Vector3(104, 100, 0);
                var brb = ball.AddComponent<Rigidbody2D>(); brb.gravityScale = 0f; ball.AddComponent<CircleCollider2D>().radius = 0.5f; var touched = ball.AddComponent<ContactBehaviour>();
                for (int i = 0; i < 90; i++) { brb.velocity = new Vector2(8, 0); Frames(1); }
                Check(ball.transform.position.x > 105f && ball.transform.position.x < 105.6f, "the outline holds a moving body in: x " + ball.transform.position.x);
                Check(touched.Entered >= 1 && (touched.First.point - new Vector2(106, 100)).magnitude < 0.05f && touched.First.normal.x < -0.99f,
                    "a collision tells where and which way: " + touched.First.point + " normal " + touched.First.normal);

                var mpb = new MaterialPropertyBlock(); mpb.SetColor("_Color", new Color(1, 0, 0, 1)); mpb.SetFloat("_X", 2f);
                var mr = ball.AddComponent<MeshRenderer>(); mr.SetPropertyBlock(mpb);
                var back = new MaterialPropertyBlock(); mr.GetPropertyBlock(back);
                Check(mr.HasPropertyBlock() && back.GetColor("_Color") == new Color(1, 0, 0, 1) && back.GetFloat("_X") == 2f, "a renderer keeps its property block");
                UnityEngine.Object.Destroy(ball); UnityEngine.Object.Destroy(room);
                Frames(1);
            }
            {
                // the *All queries (null before: every explosion's foreach), layers a collider leaves out, sprites set by script
                var a1 = new GameObject("a1"); a1.transform.position = new Vector3(300, 300, 0); var c1 = a1.AddComponent<CircleCollider2D>(); c1.radius = 0.5f;
                var a2 = new GameObject("a2"); a2.transform.position = new Vector3(303, 300, 0); a2.AddComponent<BoxCollider2D>().size = Vector2.one;
                Frames(1);
                Check(Physics2D.OverlapCircleAll(new Vector2(301, 300), 3f).Length == 2 && Physics2D.OverlapCircleAll(new Vector2(301, 300), 0.7f).Length == 1
                    && Physics2D.OverlapCircleAll(new Vector2(350, 350), 1f).Length == 0 && Physics2D.OverlapBoxAll(new Vector2(303, 300), Vector2.one, 0f).Length == 1,
                    "OverlapCircleAll and OverlapBoxAll find the colliders there");
                var ray = Physics2D.RaycastAll(new Vector2(298, 300), Vector2.right, 10f); var cast = Physics2D.CircleCastAll(new Vector2(298, 300), 0.2f, Vector2.right, 3f);
                Check(ray.Length == 2 && ray[0].collider == c1 && Mathf.Abs(ray[0].point.x - 299.5f) < 0.01f && cast.Length == 1, "RaycastAll and CircleCastAll list their hits: " + ray.Length + ", " + cast.Length);
                var mover = new GameObject("mover"); mover.transform.position = new Vector3(300.2f, 300, 0); var mb = mover.AddComponent<Rigidbody2D>(); mb.gravityScale = 0f;
                var mc = mover.AddComponent<CircleCollider2D>(); mc.radius = 0.5f; mc.excludeLayers = 1; var hit = mover.AddComponent<ContactBehaviour>();
                Frames(5); bool left = hit.Entered == 0;
                mc.excludeLayers = 0; Frames(5);
                Check(left && hit.Entered >= 1, "a collider's excludeLayers holds and lifts: " + left + ", " + hit.Entered);
                var tex = new Texture2D(4, 4); var sp1 = Sprite.Create(tex, new Rect(0, 0, 4, 4), Vector2.zero); var sr = a1.AddComponent<SpriteRenderer>();
                sr.sprite = sp1; bool set = sr.sprite == sp1; sr.sprite = null;
                Check(sp1 == null || (set && sr.sprite == null), "a sprite set by script is the renderer's");
                // 1 x 1 units with a quarter's border all round, 3 x 2 units large: 3 x 3 stretches sliced; tiled, the middle
                // (half a unit) 5 x 3 times inside the borders
                var sp9 = Sprite.Create(tex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0f), 4f, 0, SpriteMeshType.FullRect, new Vector4(1, 1, 1, 1));
                sr.sprite = sp9; sr.drawMode = SpriteDrawMode.Sliced; sr.size = new Vector2(3f, 2f);
                int sliced = Unity360.Engine.Scene3D.SizedQuads(sr, out var sbox);
                sr.drawMode = SpriteDrawMode.Tiled; int tiled = Unity360.Engine.Scene3D.SizedQuads(sr, out var tbox);
                Check(sliced == 9 && tiled == 35 && sbox == tbox && Mathf.Abs(sbox.min.x + 1.5f) < 1e-4f && Mathf.Abs(sbox.max.y - 2f) < 1e-4f && Mathf.Abs(sbox.min.y) < 1e-4f,
                    "sliced and tiled sprites fill their size: " + sliced + ", " + tiled + ", " + sbox);
                sr.sprite = null;
                UnityEngine.Object.Destroy(a1); UnityEngine.Object.Destroy(a2); UnityEngine.Object.Destroy(mover);
            }
            {
                var lg = new GameObject("line"); var lr = lg.AddComponent<LineRenderer>();
                lr.positionCount = 3; lr.SetPosition(1, new Vector3(1, 2, 3)); lr.SetPositions(new[] { new Vector3(5, 0, 0) });
                lr.startWidth = 0.5f; lr.endWidth = 0.25f; lr.startColor = Color.red; lr.endColor = Color.blue; lr.loop = true;
                Check(lr.positionCount == 3 && lr.GetPosition(1) == new Vector3(1, 2, 3) && lr.GetPosition(0) == new Vector3(5, 0, 0) && lr.startWidth == 0.5f && lr.endWidth == 0.25f
                    && lr.startColor == Color.red && lr.endColor == Color.blue && lr.loop && lr.widthCurve.length == 2, "a line keeps what scripts set");
                var tg = new GameObject("trail"); var tr = tg.AddComponent<TrailRenderer>(); tr.time = 0.5f; tr.minVertexDistance = 0.1f;
                for (int i = 0; i < 20; i++) { tg.transform.position += new Vector3(0.2f, 0, 0); Frames(1); }
                int grown = tr.positionCount;
                tr.emitting = false; Frames(60);
                Check(grown >= 18 && tr.positionCount == 0, "a trail keeps the places passed and lets them go: " + grown + ", then " + tr.positionCount);
                var st = new GameObject("stops"); var sps = st.AddComponent<ParticleSystem>(); var stopped = st.AddComponent<StopBehaviour>(); var sm = sps.main;
                sm.loop = false; sm.duration = 0.1f; sm.startLifetime = 0.1f; sm.cullingMode = ParticleSystemCullingMode.AlwaysSimulate; sm.stopAction = ParticleSystemStopAction.Callback;
                sps.Play(); Frames(40);
                Check(stopped.Stopped == 1, "a particle system tells its scripts once when it ends: " + stopped.Stopped);
                var half = Vector3.Slerp(new Vector3(2, 0, 0), new Vector3(0, 4, 0), 0.5f);
                Check(Mathf.Abs(half.magnitude - 3f) < 1e-3f && Mathf.Abs(half.x - half.y) < 1e-3f, "Vector3.Slerp turns: " + half);
                var tri = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } }; var both = new Mesh();
                both.CombineMeshes(new[] { new CombineInstance { mesh = tri, transform = Matrix4x4.identity }, new CombineInstance { mesh = tri, transform = Matrix4x4.Translate(Vector3.forward) } });
                Check(both.vertexCount == 6 && both.triangles.Length == 6 && both.triangles[4] == 4 && both.vertices[3] == Vector3.forward, "CombineMeshes joins meshes: " + both.vertexCount);
                UnityEngine.Object.Destroy(lg); UnityEngine.Object.Destroy(tg); UnityEngine.Object.Destroy(st); Frames(1);
            }
            {
                var bare = new GameObject("bare").AddComponent<MeshRenderer>();
                Check(bare.sharedMaterial == null && bare.material != null && bare.sharedMaterials.Length == 1, "a renderer without materials gets the default one when a script asks for its material");
                UnityEngine.Object.Destroy(bare.gameObject);
                // particle modules set by script; Emit with the script's own values; the particles read and written back
                var pg = new GameObject("particles"); var ps = pg.AddComponent<ParticleSystem>();
                var main = ps.main; main.duration = 2f; main.startLifetime = new ParticleSystem.MinMaxCurve(1f, 3f); main.maxParticles = 50; main.loop = true;
                main.simulationSpace = ParticleSystemSimulationSpace.World; main.startSpeed = 0f; main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;   // no camera here
                var em = ps.emission; em.enabled = false; em.rateOverTime = 40f;
                Check(ps.main.duration == 2f && ps.main.loop && !ps.emission.enabled && ps.emission.rateOverTime.constant == 40f
                    && ps.main.startLifetime.mode == ParticleSystemCurveMode.TwoConstants && ps.main.startLifetime.constantMin == 1f && ps.main.startLifetime.constantMax == 3f, "particle modules read back what a script set");
                ps.Play(); Frames(30);
                Check(ps.particleCount == 0, "emission off by script emits nothing: " + ps.particleCount);
                em.enabled = true; Frames(30);
                int emitted = ps.particleCount;
                Check(emitted >= 18 && emitted <= 22, "emission on again emits at its rate: " + emitted);
                em.enabled = false; ps.Clear();
                var ep = new ParticleSystem.EmitParams { position = new Vector3(3f, 4f, 5f), velocity = new Vector3(6f, 0f, 0f), startLifetime = 9f, startColor = Color.red };
                ps.Emit(ep, 3);
                var got = new ParticleSystem.Particle[8]; int gn = ps.GetParticles(got);
                Check(gn == 3 && got[0].position == new Vector3(3f, 4f, 5f) && got[2].velocity == new Vector3(6f, 0f, 0f) && Mathf.Abs(got[1].startLifetime - 9f) < 1e-4f && got[0].startColor.r == 255 && got[0].startColor.g == 0,
                    "Emit takes the script's values: " + gn + " at " + got[0].position);
                got[0].position = new Vector3(-1f, 0f, 0f); got[1].remainingLifetime = 0f; ps.SetParticles(got, 2);
                Check(ps.particleCount == 2, "SetParticles sets the count: " + ps.particleCount);
                Frames(1); gn = ps.GetParticles(got);
                Check(gn == 1 && Mathf.Abs(got[0].position.x - (-1f + 6f * Dt)) < 1e-3f, "written particles move on, the spent one goes: " + gn + " x " + got[0].position.x);
                var pcopy = UnityEngine.Object.Instantiate(pg).GetComponent<ParticleSystem>(); var cm = pcopy.main; cm.duration = 7f;
                Check(pcopy.main.duration == 7f && ps.main.duration == 2f, "a copy's modules are its own");
                var curve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 5f)); var keys = curve.keys;
                var vel = ps.velocityOverLifetime; vel.enabled = true; vel.x = new ParticleSystem.MinMaxCurve(2f, curve);
                Check(keys != null && keys.Length == 2 && keys[1].value == 5f && ps.velocityOverLifetime.x.curve.keys.Length == 2 && ps.velocityOverLifetime.x.curveMultiplier == 2f, "curves give their keys, a module keeps a curve");
                UnityEngine.Object.Destroy(pg); UnityEngine.Object.Destroy(pcopy.gameObject); Frames(1);
            }

            Console.WriteLine($"SELFTEST {(fails == 0 ? "PASS" : "FAIL")}: {passes} passed, {fails} failed; missing engine methods reached: {Icall.MissingCount}");
            foreach (var kv in Icall.Report()) Console.WriteLine("  missing " + kv.Key + " x" + kv.Value);
            return fails == 0 ? 0 : 1;
        }

        static bool Near(Vector3 a, Vector3 b) => (a - b).magnitude < 1e-3f;
    }
}
