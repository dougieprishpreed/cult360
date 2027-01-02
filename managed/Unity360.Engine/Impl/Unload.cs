using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>
    /// Unity's UnloadUnusedAssets: after a single scene load (and when the game asks), every loaded
    /// asset and run-time asset (sprite, texture, material, mesh) nothing references any more is let
    /// go, so the next load of it makes a new object. Without it every scene's prefabs, sprites,
    /// clips and textures stayed for good: the fifteenth console run's heap grew from 71 to 168 MB
    /// over nine scenes until the textures had no memory left and the characters went invisible.
    ///
    /// The GC decides what is referenced: for the pass the engine's own strong references to the
    /// candidates (their records, the built-object table) become weak, a full collection runs, and
    /// whatever died is released. A prefab is one asset: its GameObjects and components live or go
    /// together (each member keeps the whole set alive through a ConditionalWeakTable). Assets held
    /// only by other assets that went in this pass go at the next one.
    /// </summary>
    public static class AssetUnload
    {
        static readonly bool off = Environment.GetEnvironmentVariable("U360_NO_UNLOAD") == "1";
        public static int Released, Passes;
        static int lastFrame = -100000;
        /// <summary>The frame of the last pass.</summary>
        public static int LastFrame => lastFrame;
        static bool passedThisLoad, emptyScene;
        /// <summary>The loader's empty scene is the active one and has not asked for its pass yet.</summary>
        public static bool InEmptyScene => emptyScene;
        /// <summary>The heap after the last full collection a load, a pass or memory pressure took.</summary>
        public static long HeapAfterFull;
        const long SettleBytes = 24L << 20;
        const string EmptyScene = "BufferScene";

        /// <summary>
        /// A single scene load activated. The game's loader (SceneLoader.load_cr) goes through its
        /// loading scene first, which is what destroys the old scene: the pass runs then, with the
        /// screen black and the hourglass only starting to fade in (a full collection costs about half a
        /// second on the console). The target scene's own activation, with the hourglass up, is then
        /// skipped; a load without the loading scene gets its pass at the target's activation.
        /// </summary>
        public static void SceneActivated(string name)
        {
            // Animation data kept with a live controller (ControllerData.Retain) is for a level's restart: a scene
            // that isn't a level lets it go, so the maps and menus don't carry the player's (8 MB of heap over the
            // loader's empty scene after a level, against the map's; the map's load after Treetop Trouble peaked on
            // it and grew the console's player 135 -> 151 MB, the thirty-eighth run).
            ControllerData.KeepWithAsset = ControllerData.WarmScene(name);
            if (name == "scene_load_helper") { if (!LightHeap()) Run("after " + name); passedThisLoad = true; return; }
            // Cult of the Lamb's empty scene: its loader (MMTransition.LoadScene) destroys its pools, lets its UI assets go and
            // asks for the pass itself a few frames on (Requested), when the scene left is gone for good.
            if (name == EmptyScene) { emptyScene = passedThisLoad = true; return; }
            emptyScene = false;
            if (passedThisLoad) { passedThisLoad = false; if (!LightHeap()) Settle(name); return; }
            if (!LightHeap()) Run("after " + name);
        }

        /// <summary>
        /// A load with the heap this small has nothing worth a pass or a forced collection: from the title to the
        /// slots the heap is 32-37 MB, and the passes and collections of that load were its picture standing still
        /// four times (1.3 s, 0.4, 1.5 and 0.4 on the console's forty-first run, 3 to 5 full collections each
        /// time) where the game fades through black with nothing to load but a menu. The first load after a level
        /// is far above it, and so is the boot (its garbage: no pass yet, so never light). Light: under
        /// U360_LIGHT_HEAP_MB (44; 0: every load gets its pass) and grown by less than 16 MB since the last pass.
        /// </summary>
        public static readonly long LightHeapBytes =
            (long.TryParse(Environment.GetEnvironmentVariable("U360_LIGHT_HEAP_MB"), out var lh) ? lh : 44) << 20;
        /// <summary>The heap after the last pass or forced collection (0 before the first: the boot gets its pass).</summary>
        public static long HeapAfterPass;
        public static bool LightHeap()
        {
            if (LightHeapBytes <= 0 || HeapAfterPass == 0) return false;
            long h = GC.GetTotalMemory(false);
            return (h < LightHeapBytes && h - HeapAfterPass < (16L << 20)) || Roomy(h);
        }

        /// <summary>
        /// The console has U360_ROOMY_MB (120; 0: never) free and the heap grew less than 40 MB since the last pass or
        /// forced collection: nothing is worth stopping for. Paging the code left 170-230 MB free up to Game Biome
        /// Intro, and each scene on the way (the loader's empty ones too) still stopped 3 to 6 s for 3 or 4 full
        /// collections that let go 1 to 345 of 42,000 assets (run 15). Game Biome Intro's own load falls under the
        /// limit, and its pass lets go what the scenes before it left.
        /// </summary>
        public static readonly int RoomyMB = int.TryParse(Environment.GetEnvironmentVariable("U360_ROOMY_MB"), out var rm) ? rm : 120;
        public static bool Roomy(long heap) =>
            RoomyMB > 0 && HeapAfterPass != 0 && ChobFile.FreeMemoryMB != null && heap - HeapAfterPass < (40L << 20) && ChobFile.FreeMemoryMB() >= RoomyMB;

        /// <summary>
        /// Free memory (MB) from which the empty scene's pass is left out (U360_PLENTY_MB, 170: the way to the title has over
        /// 200, and the title's own load collects when it ends), and from which a pass takes one collection, not two
        /// (U360_ONE_ROUND_MB, 90): 1.2 and 1.8 s of run 18's loads.
        /// </summary>
        static readonly int PlentyMB = int.TryParse(Environment.GetEnvironmentVariable("U360_PLENTY_MB"), out var pm) ? pm : 170;
        static readonly int OneRoundMB = int.TryParse(Environment.GetEnvironmentVariable("U360_ONE_ROUND_MB"), out var om) ? om : 90;
        static bool Free(int mb) => mb > 0 && ChobFile.FreeMemoryMB != null && ChobFile.FreeMemoryMB() >= mb;

        /// <summary>A round that let go fewer than this leaves too little behind it for another full collection (1.2-1.7 s on the console).</summary>
        const int RoundWorth = 500;

        /// <summary>
        /// A scene coming from the loader's black just activated, the screen still black: a full, compacting
        /// collection, so play starts without the load's garbage (the build, the warm-up, the activation). Its
        /// first gen1 and gen2 collections came in play instead: the twenty-eighth quiet run's Frogs paused 2.3 s
        /// for 5 gen1 and 2 gen2 (60-90 and 300-600 ms each on the console). An unload pass first: the one when
        /// the loader's empty scene activated ran while the scene left was still being destroyed (its objects
        /// destroyed at that frame's end), so its assets outlived it, held by the built-asset table alone until
        /// the next load: the map after the Frogs kept 2,478 of their sprites (the heap census, 2026-11-09).
        /// </summary>
        static void Settle(string name)
        {
            if (!SceneLoader.Prepared(name)) return;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), heap0 = GC.GetTotalMemory(false);
            // (Cult of the Lamb's pass ran with the scene left already destroyed: a second one here held up Game Biome Intro's
            // load for 5.2 s, 2 of them this collection, and let go 217 of 68,635 assets, run 18)
            if (!PassedEmpty) Run("after " + name);
            PassedEmpty = false;
            lastFrame = Clock.FrameCount;   // (SceneLoader.CollectIfGrown takes none for this activation)
            // (a build collects on its way when memory asks for it: the one after Game Biome Intro's activation let go 2 of
            // 137 MB for a sixth of a second here, 2.5 s on the console)
            if (HeapAfterFull != 0 && heap0 - HeapAfterFull < SettleBytes)
            {
                Log.Line($"GC after {name}: none, the heap is {heap0 >> 20} MB, {HeapAfterFull >> 20} after the last full one");
                return;
            }
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            HeapAfterFull = GC.GetTotalMemory(false);
            HeapAfterPass = GC.GetTotalMemory(false);
            Log.Line($"GC after {name}: heap {heap0 >> 20} -> {GC.GetTotalMemory(false) >> 20} MB in "
                + $"{(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000 / System.Diagnostics.Stopwatch.Frequency} ms; {HeapSplit()}");
        }

        /// <summary>
        /// What the collector holds after a full collection: committed (what it took of the player's linear
        /// memory, which never shrinks), fragmented, and each generation's size. The player's linear memory
        /// reached 167 MB in levels against a heap of 70-90 MB (the twenty-ninth run): where the rest is decides
        /// how much more the textures can have.
        /// </summary>
        static string HeapSplit()
        {
            var info = GC.GetGCMemoryInfo(GCKind.FullBlocking);
            var g = info.GenerationInfo;
            string Mb(long b) => (b >> 20).ToString();
            return $"collector committed {Mb(info.TotalCommittedBytes)} MB, heap {Mb(info.HeapSizeBytes)}, fragmented {Mb(info.FragmentedBytes)}; "
                + $"after it gen0 {Mb(g.Length > 0 ? g[0].SizeAfterBytes : 0)}, gen1 {Mb(g.Length > 1 ? g[1].SizeAfterBytes : 0)}, "
                + $"gen2 {Mb(g.Length > 2 ? g[2].SizeAfterBytes : 0)}, large {Mb(g.Length > 3 ? g[3].SizeAfterBytes : 0)}, "
                + $"pinned {Mb(g.Length > 4 ? g[4].SizeAfterBytes : 0)} MB";
        }

        static bool PassedEmpty;

        /// <summary>The game's loading screen is about to lift (its black still whole): the last moment a collection
        /// shows as nothing but a longer load. The host's PressureGc takes it, and clears it.</summary>
        public static bool CoverLifting;

        /// <summary>
        /// The game's own Resources.UnloadUnusedAssets right after each load (SceneLoader.loop_cr, the
        /// hourglass on screen): the pass of this load already did it. Cult of the Lamb's comes between its empty scene and
        /// the one it loads: this load's pass.
        /// </summary>
        public static void Requested()
        {
            if (emptyScene)
            {
                emptyScene = false;
                PassedEmpty = true;
                if (!LightHeap() && !Free(PlentyMB)) Run("in the empty scene");
                return;
            }
            if (Clock.FrameCount - lastFrame < 1800) return;
            Run("Resources.UnloadUnusedAssets");
        }

        static bool Candidate(NObject r)
        {
            if (r.Destroyed || r.PendingDestroy || r.Managed == null) return false;
            if ((r.Flags & HideFlags.DontUnloadUnusedAsset) != 0) return false;
            var m = r.Managed;
            // Fonts stay: few, and each keeps its parsed outlines and rasterized glyph atlas (FontState),
            // which a reload would build again (glyph text was a second of a console activation).
            if (m is AssetBundle || m is Shader || m is Font) return false;
            if (r.Persistent)
            {
                // Engine-wide assets stay (settings, built-in resources).
                var file = (r as NAsset)?.Source?.File?.Name;
                if (file != null && (file.StartsWith("globalgamemanagers", StringComparison.Ordinal) || file.Contains("unity default resources") || file.Contains("unity_builtin_extra")))
                    return false;
                // Of GameObjects and components, the prefabs' alone: a scene file's own objects are live, whatever holds them.
                // (They counted too, which cost nothing while every pass ran between scenes; the one the game asks for as it
                // changes rooms took the main camera, and nothing of the next room worked: the first run past the first fight.)
                if (r is NGameObject g) return g.IsAsset && !g.DontDestroy;
                if (r is NComponent c) return c.GameObject != null && c.GameObject.IsAsset && !c.GameObject.DontDestroy;
                return true;
            }
            // Run-time assets (Sprite.Create, new Texture2D/Material/Mesh), as Unity unloads them too.
            return (m is Sprite || m is Material || m is Mesh || (m is Texture2D && !(m is RenderTexture)))
                && !(r is NGameObject) && !(r is NComponent);
        }

        static readonly string traceUnload = Environment.GetEnvironmentVariable("U360_TRACE_UNLOAD");

        /// <summary>U360_TRACE_UNLOAD=name: the pass's candidates and survivors in hierarchies of that root name, and its records that weren't candidates.</summary>
        static void TraceKept(List<NObject> cands, bool[] alive)
        {
            static string RootName(NObject r)
            {
                var go = r as NGameObject ?? (r as NComponent)?.GameObject;
                var t = go?.Transform;
                while (t?.Parent != null) t = t.Parent;
                return t?.GameObject?.Name ?? "";
            }
            int n = 0, kept = 0;
            string first = null;
            var inPass = new HashSet<NObject>();
            for (int i = 0; i < cands.Count; i++)
            {
                if (cands[i] == null || !RootName(cands[i]).Contains(traceUnload)) continue;
                n++; inPass.Add(cands[i]);
                if (alive[i]) { kept++; first ??= cands[i].GetType().Name + " " + cands[i].Name; }
            }
            int other = 0; string why = null;
            foreach (var r in Objects.Live())
            {
                if (inPass.Contains(r) || !(r is NGameObject || r is NComponent) || !RootName(r).Contains(traceUnload)) continue;
                other++;
                why ??= $"{r.GetType().Name} {r.Name}: destroyed {r.Destroyed} pending {r.PendingDestroy} managed {(r.Managed != null)} flags {r.Flags} persistent {r.Persistent}";
            }
            Log.Line($"UNLOAD trace {traceUnload}: {n} candidates still in the pass's list, {kept} kept (first {first}); {other} records not candidates (first {why})");
        }

        public static void Run(string why)
        {
            if (off) return;
            lastFrame = Clock.FrameCount;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            long heap0 = GC.GetTotalMemory(false);
            ControllerData.ForgetBuilt();
            RenderList.ForgetScene();
            Physics.ForgetScene();
            Physics3D.ForgetScene();
            Typed.CleanAll();   // destroyed records hold nothing through the collection
            DropDestroyedPauseHandlers();
            var cands = new List<NObject>();
            foreach (var r in Objects.Live())
                if (Candidate(r)) cands.Add(r);

            var units = Units(cands);

            // Animation data only live animators use stays cached (the rest is read again when needed).
            Animators.RetainLiveData();

            // (handles, not WeakReference objects: 50,000 to 70,000 of those to allocate, mark, move and finalize a pass)
            var weak = new System.Runtime.InteropServices.GCHandle[cands.Count];
            for (int i = 0; i < cands.Count; i++) { cands[i].UnloadCandidate = true; weak[i] = System.Runtime.InteropServices.GCHandle.Alloc(cands[i].Managed, System.Runtime.InteropServices.GCHandleType.Weak); }
            var aside = AssetDb.WeakenBuilt();
            var weakFiles = AssetDb.WeakenFiles();
            var held = LetGo(cands, weak);
            for (int i = 0; i < cands.Count; i++) cands[i].Managed = null;

            // Full collections: weak references clear as soon as their objects are unreachable. A released record still
            // held what it pointed at through the round (a prefab's animator its controller, a sprite renderer its sprite
            // and materials), so those went only at the next load's pass, a layer a load: the map after Forest Follies
            // kept 7 of its converted files (~10 MB). Up to three rounds, the released records dropped between them.
            int released = 0, rounds = 0;
            var alive = new bool[cands.Count];
            for (int i = 0; i < cands.Count; i++) alive[i] = true;
            while (rounds < 3)
            {
                rounds++;
                GC.Collect();
                GC.KeepAlive(units);
                int now = 0;
                for (int i = 0; i < cands.Count; i++)
                {
                    if (!alive[i] || weak[i].Target != null) continue;
                    var r = cands[i];
                    r.UnloadCandidate = false;
                    Objects.Unloaded(r);
                    alive[i] = false;
                    cands[i] = null;   // nothing here holds what it pointed at for the next round
                    now++;
                }
                released += now;
                // the records it released leave every list (the registries, the colliders' query index) before the next
                if (now > 0) { Typed.CleanAll(); Physics.ForgetScene(); Physics3D.ForgetScene(); }
                // (a second round frees what the released records held: with memory to spare the load's own collections do)
                if (now < RoundWorth || Free(OneRoundMB)) break;
            }
            if (traceUnload != null) TraceKept(cands, alive);
            int files = AssetDb.RestoreFiles(weakFiles);   // first: nothing may load a file while the table is empty
            for (int i = 0; i < cands.Count; i++)
            {
                if (!alive[i]) continue;
                var r = cands[i];
                r.UnloadCandidate = false;
                if (weak[i].Target is UObject o) { r.Managed = o; if (held.TryGetValue(o, out var h)) ((NComponent)r).TakeBack(h); }
                else { Objects.Unloaded(r); released++; }
            }
            for (int i = 0; i < weak.Length; i++) weak[i].Free();
            AssetDb.RestoreBuilt(aside);
            Audio.ReleaseUnloaded();   // the host mixer's copies of clips that went
            Atlases.Prune();
            Released += released;
            Passes++;
            long heap1 = GC.GetTotalMemory(false);
            HeapAfterPass = HeapAfterFull = GC.GetTotalMemory(false);
            Log.Line($"UNLOAD {why}: {released} of {cands.Count} assets let go ({rounds} collections) in {(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000 / System.Diagnostics.Stopwatch.Frequency} ms; "
                + $"heap {heap0 >> 20} -> {heap1 >> 20} MB, live objects {Objects.LiveCount}; {files} converted files no longer read let go");
        }

        /// <summary>
        /// What the candidates' records hold that can be their own prefab's (NComponent.LetGoForUnload), kept with each
        /// component's managed object as the key: alive only while that object is (in a method of its own, so no local
        /// holds one through the collections).
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        static ConditionalWeakTable<UObject, object> LetGo(List<NObject> cands, System.Runtime.InteropServices.GCHandle[] weak)
        {
            var held = new ConditionalWeakTable<UObject, object>();
            for (int i = 0; i < cands.Count; i++)
                if (cands[i] is NComponent c && weak[i].Target is UObject key && c.LetGoForUnload() is object h) held.AddOrUpdate(key, h);
            return held;
        }

        /// <summary>Prefabs: each member keeps the whole hierarchy alive (in a method of its own, so no local holds one).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        /// <summary>
        /// The game's own leak: LevelPlayerAnimationController subscribes to the static LevelPauseGUI.OnPauseEvent and
        /// never leaves it, so every level's player animation controller stayed alive with what its fields held (the
        /// player's effect prefabs and their sprites, and the converted files they came from: ~10 MB on the map after
        /// Forest Follies, the heap census). Its two handlers (OnGuiPause, OnGuiUnpause) are empty methods, so a destroyed
        /// controller's are taken out at the pass: nothing the game does changes.
        /// </summary>
        static void DropDestroyedPauseHandlers()
        {
            if (!pauseLooked)
            {
                pauseLooked = true;
                var t = Type.GetType("LevelPauseGUI, Assembly-CSharp");
                pauseEvent = t?.GetField("OnPauseEvent", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            }
            if (pauseEvent == null || !(pauseEvent.GetValue(null) is Delegate d)) return;
            Delegate keep = null;
            int dropped = 0;
            foreach (var h in d.GetInvocationList())
            {
                if (h.Target is UnityEngine.MonoBehaviour mb && mb.GetType().Name == "LevelPlayerAnimationController" && Objects.Of(mb) == null)
                {
                    dropped++;
                    continue;
                }
                keep = Delegate.Combine(keep, h);
            }
            if (dropped > 0) pauseEvent.SetValue(null, keep);
        }
        static bool pauseLooked;
        static System.Reflection.FieldInfo pauseEvent;

        static ConditionalWeakTable<UObject, object[]> Units(List<NObject> cands)
        {
            var units = new ConditionalWeakTable<UObject, object[]>();
            foreach (var r in cands)
            {
                if (!(r is NGameObject g) || g.Transform == null || g.Transform.Parent != null) continue;
                var members = new List<UObject>();
                Collect(g.Transform, members);
                var holder = members.ToArray();
                foreach (var m in holder) units.AddOrUpdate(m, holder);
            }
            return units;
        }

        static void Collect(NTransform t, List<UObject> into)
        {
            var go = t.GameObject;
            if (go?.Managed != null) into.Add(go.Managed);
            if (go != null)
                foreach (var c in go.Components)
                    if (c.Managed != null) into.Add(c.Managed);
            foreach (var child in t.Children) Collect(child, into);
        }
    }
}
