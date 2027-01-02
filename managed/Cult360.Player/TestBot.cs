using System;
using Unity360.Engine;
using UnityEngine;

namespace Cult360.Player
{
    /// <summary>
    /// U360_TEST_BOT=frame: from that frame on a run plays itself, after its --input script (the PC's checks past the first
    /// fight): the Lamb goes to the nearest enemy and strikes, then to a door of the room it may leave by, and A answers what
    /// is on screen. It is kept from harm. BOT lines say what it is after as that changes. Nothing of it runs without the variable.
    /// </summary>
    static class TestBot
    {
        static readonly int from = int.TryParse(Environment.GetEnvironmentVariable("U360_TEST_BOT"), out int n) && n > 0 ? n : int.MaxValue;
        static readonly InputFrame frame = new InputFrame();
        static Vector2 lastAt;
        static int stillSince, sideUntil, askedAt = -1000, step;
        static System.Collections.Generic.List<Vector3> way;

        /// <summary>The way there by the game's own path finder (the enemies'), asked for again every second.</summary>
        static Vector2 Along(PlayerFarming p, Vector2 at, Vector2 goal, int f)
        {
            if (f - askedAt > 60)
            {
                askedAt = f;
                var seeker = p.GetComponent<Pathfinding.Seeker>();
                if (seeker != null) seeker.StartPath(p.transform.position, goal, q => { if (!q.error && q.vectorPath != null && q.vectorPath.Count > 1) { way = new System.Collections.Generic.List<Vector3>(q.vectorPath); step = 1; } });
            }
            if (way == null) return goal - at;
            while (step < way.Count && ((Vector2)way[step] - at).magnitude < 0.6f) step++;
            return step < way.Count ? (Vector2)way[step] - at : goal - at;
        }
        static string said;
        static Vector2Int room = new Vector2Int(-999, 0);
        static readonly System.Collections.Generic.Dictionary<Vector2Int, int> seen = new System.Collections.Generic.Dictionary<Vector2Int, int>();

        public static void Wrap()
        {
            if (from == int.MaxValue) return;
            var script = Inputs.Source;
            Inputs.Source = f => f < from ? script?.Invoke(f) : At(f);
        }

        static void Say(int f, string what)
        {
            if (what == said) return;
            said = what;
            Console.WriteLine($"BOT f{f}: {what}");
        }

        static InputFrame At(int f)
        {
            var pad = frame.Pads[0];
            pad.Connected = true; pad.Buttons = 0; pad.LX = pad.LY = 0f;
            try { Think(f, pad); }
            catch (Exception e) { Say(f, "threw " + e.GetType().Name); }
            return frame;
        }

        static void Think(int f, InputFrame.Pad pad)
        {
            var p = PlayerFarming.Instance;
            if (p == null || !p.gameObject.activeInHierarchy) { Say(f, "no Lamb"); if (f % 40 < 5) pad.Buttons = PadButton.A; return; }
            if (p.health != null) p.health.invincible = true;
            Vector2 at = p.transform.position;
            if ((at - lastAt).sqrMagnitude > 0.01f) { lastAt = at; stillSince = f; }

            if (f % 300 == 0) Console.WriteLine($"BOT f{f}: at {at}, {p.state?.CURRENT_STATE}, going along {step} of {way?.Count ?? 0}, time x{Time.timeScale}");

            // the game waits for the player (a tutorial's prompt, a menu): its menu button, then B out of what it opened
            if (p.state != null && p.state.CURRENT_STATE == StateMachine.State.InActive && f - stillSince > 240)
            {
                int k = (f - stillSince) % 360;
                pad.Buttons = k < 5 ? PadButton.Back : k >= 120 && k < 125 ? PadButton.B : k >= 180 && k < 185 ? PadButton.A : k >= 240 && k < 245 ? PadButton.Start : k >= 300 && k < 305 ? PadButton.B : 0;
                return;
            }

            Health foe = null; float best = float.MaxValue;
            foreach (var h in Health.team2)
            {
                if (h == null || !h.gameObject.activeInHierarchy || h.HP <= 0f) continue;
                float d = ((Vector2)h.transform.position - at).sqrMagnitude;
                if (d < best) { best = d; foe = h; }
            }
            Vector2 to;
            if (foe != null)
            {
                Say(f, $"after {foe.name}, {Health.team2.Count} foes");
                to = (Vector2)foe.transform.position - at;
                if (to.magnitude < 2f && f % 14 < 5) pad.Buttons = PadButton.X;
            }
            else
            {
                // the door to the room seen least, the nearest of those
                Door door = null; best = float.MaxValue;
                var biome = MMBiomeGeneration.BiomeGenerator.Instance;
                var here = biome == null ? default : new Vector2Int(biome.CurrentX, biome.CurrentY);
                if (here != room) { room = here; seen[here] = seen.TryGetValue(here, out int was) ? was + 1 : 1; way = null; askedAt = -1000; Say(f, "in room " + here); }
                foreach (var d in Door.Doors)
                {
                    if (d == null || !d.gameObject.activeInHierarchy || d.ConnectionType == MMRoomGeneration.GenerateRoom.ConnectionTypes.False || d.ConnectionType == MMRoomGeneration.GenerateRoom.ConnectionTypes.Entrance) continue;
                    float s = ((Vector2)d.transform.position - at).sqrMagnitude + (seen.TryGetValue(here + (d.direction switch { Door.Direction.North => Vector2Int.up, Door.Direction.East => Vector2Int.right, Door.Direction.South => Vector2Int.down, _ => Vector2Int.left }), out int times) ? times * 1e5f : 0f);
                    if (s < best) { best = s; door = d; }
                }
                Say(f, door == null ? "no foe, no door" : $"to the door {door.name} {door.ConnectionType} at {(Vector2)door.transform.position}");
                to = door == null ? Vector2.up : Along(p, at, door.transform.position, f);
                if (f % 40 < 5) pad.Buttons = PadButton.A;
            }
            // held up: strike at it (rubble across a path), then go round it
            if (foe == null && f - stillSince > 15 && f % 20 < 5) pad.Buttons |= PadButton.X;
            if (f - stillSince > 240 && f > sideUntil + 30) { sideUntil = f + 40; stillSince = f; }
            if (f < sideUntil) to = f / 41 % 2 == 0 ? new Vector2(-to.y, to.x) : new Vector2(to.y, -to.x);
            if (to.sqrMagnitude > 1e-4f) { to.Normalize(); pad.LX = to.x; pad.LY = to.y; }
        }
    }
}
