using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Unity360.Engine;

namespace Cult360.Player
{
    // Cult's Assembly-CSharp has global Clock, Platform and Tree types: the engine's win inside this namespace
    using Clock = Unity360.Engine.Clock;
    using Platform = Unity360.Engine.Platform;
    using Tree = Unity360.Engine.Tree;

    internal static class Program
    {
        static int Main(string[] args)
        {
            string cmd = args.Length > 0 ? args[0] : "smoke";
            switch (cmd)
            {
                case "census": return Census(args.Skip(1).ToArray());
                case "smoke": return Smoke();
                case "selftest": return SelfTest.Run();
                case "run":
                    {
                        // Native input threads (Rewired) would keep the process alive.
                        int rc;
                        try { rc = Run(args.Skip(1).ToArray()); }
                        catch (Exception e)
                        {
                            // The console's log otherwise ends at a bare "Unhandled exception."
                            Test64.Line("CRASH " + Describe(e));
                            string where = null;
                            try { where = e.StackTrace; } catch { }
                            if (where != null) Test64.Line(where);
                            rc = 1001;
                        }
                        Console.Out.Flush();
                        Environment.Exit(rc);
                        return rc;
                    }
                case "play":
                    {
                        // The playable Windows build: Run's boot with a window, XInput and the keyboard.
                        int rc = Run(args.Skip(1).Concat(new[] { "--live", "1" }).ToArray());
                        Console.Out.Flush();
                        Environment.Exit(rc);
                        return rc;
                    }
                case "fields": return Fields(args.Skip(1).ToArray());
                case "resource": return Resource(args.Skip(1).ToArray());
            }
            Console.Error.WriteLine("usage: Cult360.Player census [assembly...] | smoke");
            return 2;
        }

        /// <summary>An exception's type and message, and its inner ones', each part guarded (formatting can
        /// itself fail when memory or the code that formats is what broke).</summary>
        internal static string Describe(Exception e)
        {
            var sb = new System.Text.StringBuilder();
            for (int depth = 0; e != null && depth < 4; e = e.InnerException, depth++)
            {
                if (depth > 0) sb.Append(" <- ");
                try { sb.Append(e.GetType().FullName); } catch { sb.Append("(type unknown)"); }
                try { sb.Append(": ").Append(e.Message); } catch { sb.Append(": (no message)"); }
            }
            return sb.ToString();
        }

        // Every type loads and every method body compiles against this
        // runtime: the game's 2017 references (mscorlib 2.0, System.Core 3.5)
        // bound to .NET's facades, and Unity's engine methods to the engine.
        static int Census(string[] names)
        {
            if (names.Length == 0)
                names = new[] { "Assembly-CSharp", "Assembly-CSharp-firstpass", "UnityEngine.CoreModule", "UnityEngine.UI",
                                "UnityEngine.AnimationModule", "UnityEngine.AudioModule", "UnityEngine.TextRenderingModule",
                                "UnityEngine.IMGUIModule", "UnityEngine.UIModule", "UnityEngine.JSONSerializeModule",
                                "UnityEngine.PhysicsModule", "UnityEngine.Physics2DModule", "UnityEngine.ParticleSystemModule",
                                "Unity.TextMeshPro", "Unity.Postprocessing.Runtime", "Unity.Addressables", "Unity.ResourceManager",
                                "spine-unity", "FMODUnity", "DOTween", "DOTweenPro", "Rewired_Core", "Rewired_Windows",
                                "Sirenix.Serialization", "MessagePack", "AstarPathfindingProject" };
            int typeFail = 0, methodFail = 0, methods = 0, types = 0;
            var reasons = new Dictionary<string, int>();
            foreach (var n in names)
            {
                Assembly asm = Assembly.Load(n);
                Type[] ts;
                try { ts = asm.GetTypes(); }
                catch (ReflectionTypeLoadException e)
                {
                    ts = e.Types.Where(t => t != null).ToArray();
                    foreach (var le in e.LoaderExceptions.Where(x => x != null))
                    {
                        typeFail++;
                        Count(reasons, "type: " + le.Message);
                        Console.WriteLine("  FAIL type " + le.Message + " " + (le as TypeLoadException)?.TypeName);
                    }
                }
                int asmFail = 0;
                foreach (var t in ts)
                {
                    types++;
                    if (t.IsGenericTypeDefinition) continue;
                    const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                    MethodBase[] ms;
                    try { ms = t.GetMethods(all).Cast<MethodBase>().Concat(t.GetConstructors(all)).ToArray(); }
                    catch (Exception e) { typeFail++; Count(reasons, "members: " + e.GetType().Name + ": " + e.Message); continue; }
                    foreach (var m in ms)
                    {
                        try { if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue; }
                        catch (Exception e) { methodFail++; asmFail++; Count(reasons, "body: " + e.GetType().Name + ": " + e.Message); Console.WriteLine($"  FAIL body {t.FullName}::{m.Name}"); continue; }
                        methods++;
                        try { RuntimeHelpers.PrepareMethod(m.MethodHandle); }
                        catch (Exception e)
                        {
                            if (CensusKnown.TryGetValue(t.FullName + "::" + m.Name, out var why))
                            {
                                Console.WriteLine($"  known {t.FullName}::{m.Name}: {e.GetType().Name} ({why})");
                                continue;
                            }
                            methodFail++; asmFail++;
                            Count(reasons, e.GetType().Name + ": " + e.Message);
                            Console.WriteLine($"  FAIL {t.FullName}::{m.Name}: {e.GetType().Name}");
                        }
                    }
                }
                Console.WriteLine($"CENSUS {n}: {ts.Length} types, method failures {asmFail}");
            }
            foreach (var kv in reasons.OrderByDescending(k => k.Value).Take(60))
                Console.WriteLine($"  {kv.Value,5}  {kv.Key}");
            Console.WriteLine($"CENSUS total: {types} types ({typeFail} failed), {methods} methods compiled ({methodFail} failed)");
            return typeFail + methodFail == 0 ? 0 : 1;
        }

        // Methods that can't compile on .NET and that nothing the game runs calls (each with why)
        static readonly Dictionary<string, string> CensusKnown = new()
        {
            ["MessagePack.Internal.DynamicAssembly::Save"] = "saves the dynamic assembly to disk, a .NET Framework debugging aid",
            ["Sirenix.Serialization.FormatterEmitter::EnsureRuntimeAssembly"] = "Odin's formatter emitter: reached only when EmitUtilities.CanEmit, false in the port (Cult360.Fixes)",
        };

        static void Count(Dictionary<string, int> d, string k) { d.TryGetValue(k, out int n); d[k] = n + 1; }

        /// <summary>
        /// Boot the original game from converted data: build scene 0, then the
        /// player loop for --frames frames at 60 Hz. Saves and settings go to
        /// --save (port-local; the installed game's saves are never touched).
        /// </summary>
        static int Run(string[] a)
        {
            string data = "work/GameData", save = "work/managed/save";
            // U360_TRACE_FIELDS=1: every decoded script field (a check that a decoder change reads the same values)
            if (Environment.GetEnvironmentVariable("U360_TRACE_FIELDS") == "1") FieldDecoder.Trace = Console.WriteLine;
            // U360_FREE_MB=n: a console's free memory for ChobFile's whole reads on the PC (the console host asks its own)
            if (int.TryParse(Environment.GetEnvironmentVariable("U360_FREE_MB"), out int freeMb))
            {
                ChobFile.FreeMemoryMB = () => freeMb;
                ChobFile.Trace ??= Console.WriteLine;
            }
            int frames = 600, report = 60, seed = 360;
            bool live = false, console = false, test64 = false;
            for (int i = 0; i + 1 < a.Length; i += 2)
                switch (a[i])
                {
                    case "--data": data = a[i + 1]; break;
                    case "--save": save = a[i + 1]; break;
                    case "--frames": frames = int.Parse(a[i + 1]); break;
                    case "--report": report = int.Parse(a[i + 1]); break;
                    case "--seed": seed = int.Parse(a[i + 1]); break;
                    case "--capture":
                        foreach (var f in a[i + 1].Split(',')) Capture.Frames.Add(int.Parse(f));
                        break;
                    case "--capture-every": Capture.Every = int.Parse(a[i + 1]); break;
                    case "--capture-out": Capture.Path = System.IO.Path.GetFullPath(a[i + 1]); break;
                    case "--gaps":   // --gaps N: build the render list every N frames and log what can't be drawn yet (GAP lines)
                        Gaps.Every = int.Parse(a[i + 1]);
                        Gaps.ConvertedDir = System.IO.Path.GetFullPath("work/GameData/ctex");
                        break;
                    case "--preview": foreach (var f in a[i + 1].Split(',')) Preview3D.Frames.Add(int.Parse(f)); break;
                    case "--preview-dir": Preview3D.Dir = System.IO.Path.GetFullPath(a[i + 1]); break;
                    case "--live": live = true; break;
                    case "--console": console = a[i + 1] != "0"; break;
                    case "--test64": test64 = a[i + 1] != "0"; break;   // the console's test build: Test64
                    case "--shot": foreach (var f in a[i + 1].Split(',')) LiveHost.Shots.Add(int.Parse(f)); break;
                    case "--shot-dir": LiveHost.ShotDir = a[i + 1]; break;
                    case "--max-frames": LiveHost.MaxFrames = int.Parse(a[i + 1]); break;
                    case "--unlocked": LiveHost.Unlocked = a[i + 1] != "0"; break;
                    case "--hidden": LiveHost.Hidden = a[i + 1] != "0"; break;
                    case "--audio-out": audioOut = a[i + 1]; break;
                    case "--mute": LiveHost.Muted = a[i + 1] != "0"; break;
                    case "--inspect": inspect = a[i + 1]; break;
                    case "--dump-at":
                        foreach (var f in a[i + 1].Split(',')) dumpAt.Add(int.Parse(f));
                        break;
                    case "--input":
                        {
                            var script = InputScript.Load(a[i + 1]);
                            Inputs.Source = script.At;
                            break;
                        }
                }
            TestBot.Wrap();
            if ((Capture.Frames.Count > 0 || Capture.Every > 0) && Capture.Path == null) Capture.Path = System.IO.Path.GetFullPath("work/preview/capture.jsonl");
            // U360_HOST_TRANSFORMS=1: sprites listed as the console lists them (their own vertices and a map,
            // large meshes in strips), for captures of the console's path
            if (Environment.GetEnvironmentVariable("U360_HOST_TRANSFORMS") == "1") RenderList.HostTransforms = true;
            if (Capture.Path != null)
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Capture.Path));
                System.IO.File.WriteAllText(Capture.Path, "");
            }
            // The boot's steps timed for the BOOT line (the console's boot took ~14 s to the first frame).
            var boot = System.Diagnostics.Stopwatch.StartNew();
            var bootSteps = new System.Text.StringBuilder();
            void BootStep(string name) { bootSteps.Append(bootSteps.Length > 0 ? ", " : "").Append(name).Append(' ').Append(boot.ElapsedMilliseconds); boot.Restart(); }
            // Unity seeds Random from the clock; runs here are reproducible.
            Icalls.SeedRandom(seed);
            Platform.SaveRoot = System.IO.Path.GetFullPath(save);
            Platform.Guard(Platform.SaveRoot);
            Platform.AssemblyDumpDir = System.IO.Path.GetFullPath("work/managed/dumped");
            // Post effects are drawn by the host: cameras render straight into their targets.
            Effects.Bypass = true;
            RenderList.WorldCanvasesIn3D = true;
            RenderList.RenderersIn3D = true;
            // The lighting decals: drawn by the game only into the colour grade's mask (StencilLighting_MaskEffect), never on screen
            // (Scene3D.GatherShapes takes the balls and the plain pools; the other kinds of pool are still left out).
            Scene3D.NotDrawn.Add("COTL/StencilLighting_");
            if (SceneLook.Off) Scene3D.NotDrawn.Add("Hidden/BlendModes/DecalSpriteLighting");
            // VolumetricFog: every material of it subtracts a _NoiseIntensity above 3 from its noise, so its alpha is 0 on the PC too;
            // the dummy writes no colour; the screen-space cloud shadows and sunlight multiply the whole screen (not run here).
            // Particles blended "overlay" with the screen behind them (the intro's PS_GodRays): ConsoleHost3D.OverlayBlended
            if (SceneLook.Off) Scene3D.NotDrawn.Add("Hidden/BlendModes/ParticlesAdditive");
            Scene3D.NotDrawn.Add("VolumetricFog"); Scene3D.NotDrawn.Add("Hidden/ScreenSpaceOverlayDummy"); Scene3D.NotDrawn.Add("COTL/ScreenSpaceOverlay_");
            if (console)
            {
                // The 64-bit check: failures only in play builds; the test build logs every result and stops
                // before the saves (Test64).
                Test64.HostLog = true;
                Test64.Run(test64);
                if (test64) Test64.Probes(data);
                Test64.Step("fonts");
            }
            // Unity's dynamic fonts fall back to an OS font for characters no game font has.
            // (the console has no OS fonts: the staging step copies the PC's Arial into GameData/fonts)
            try
            {
                foreach (var arial in new[] { System.IO.Path.Combine(data, "fonts", "arial.ttf"),
                                              System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf") })
                    if (System.IO.File.Exists(arial)) { FontState.OsFallback = new TrueType(System.IO.File.ReadAllBytes(arial)); break; }
            }
            catch (Exception e) when (test64)
            {
                Test64.Line("T64 fonts threw " + Describe(e));   // the test build goes on to its next steps
            }
            Test64.Step("ConsoleHost.SelfCheck");
            BootStep("set-up and fonts");
            if (console) ConsoleHost.SelfCheck();
            BootStep("self-check");
            Test64.Step("AssetDb.Init");
            AssetDb.ClassTable = ScriptTypes.Of;
            AssetDb.Init(System.IO.Path.GetFullPath(data));
            BootStep("asset index");
            if (test64)
            {
                Test64.Line("T64 done: the test build stops here, before the game reads the saves");
                return 0;
            }
            if (audioOut != null) Audio.StartCapture(audioOut);
            if (Environment.GetEnvironmentVariable("U360_PROBE_MESH") == "1")
            {
                var mesh = new UnityEngine.Mesh();
                mesh.SetVertices(new List<UnityEngine.Vector3> { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) });
                mesh.SetUVs(0, new List<UnityEngine.Vector4> { new(0.1f, 0.2f, 0, 0), new(0.3f, 0.4f, 0, 0), new(0.5f, 0.6f, 0, 0) });
                mesh.SetTriangles(new List<int> { 0, 1, 2 }, 0);
                var md = MeshData.Of(mesh);
                Console.WriteLine($"PROBE mesh verts {md.Vertices.Length} uv0 {(md.Uv[0] == null ? "null" : md.Uv[0].Length + " " + md.Uv[0][1])} tris {md.SubMeshes[0].Length}");
                var uvs = new List<UnityEngine.Vector2>(); mesh.GetUVs(0, uvs);
                Console.WriteLine($"PROBE GetUVs {uvs.Count} {(uvs.Count > 1 ? uvs[1].ToString() : "")}");
            }
            PlayerLoop.InstallSyncContext();
            CustomLoop.RuntimeInit(4, 2, 3, 1);
            BootStep("runtime inits");
            if (console) Icalls.MousePresent = false;   // no mouse on the console (UGUI's mouse events off)
            if (console) ConsoleHost.InputBeforeBoot();
            BootStep("pads");
            Unity360.Engine.SceneLoader.Load(0, false);
            BootStep("first scene");
            // Rewired's state once the first scene woke (the game's input manager starts it there)
            try
            {
                Console.WriteLine($"INPUT at boot: Rewired ready={Rewired.ReInput.isReady}" + (Rewired.ReInput.isReady ? $" joysticks={Rewired.ReInput.controllers.joystickCount}" : ""));
            }
            catch (Exception e) { Console.WriteLine("INPUT at boot: " + e.GetType().Name + ": " + e.Message); }
            CustomLoop.RuntimeInit(0);
            BootStep("after-scene inits");
            Console.WriteLine($"BOOT ms: {bootSteps} (the process's {Environment.TickCount64} ms clock at the first frame)");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (console)
            {
                // An exception no script call caught: logged, the rest of its frame left out, and the game goes on, as Unity's own
                // loop would (one in a camera's callback ended run 19 at the dashboard). Two seconds of nothing else: stop.
                int thrown = 0;
                int rc = ConsoleHost.Play(f =>
                {
                    try { PlayerLoop.Frame(ConsoleHost.Delta); thrown = 0; }
                    catch (Exception e) when (++thrown <= 60) { if (thrown <= 3) Exceptions.Report(e, null, "the frame"); }
                    return !Icalls.QuitRequested;
                });
                Audio.EndCapture();
                return rc;
            }
            if (live)
            {
                int rc = LiveHost.Play(f =>
                {
                    PlayerLoop.Frame(1f / 60f);
                    return !Icalls.QuitRequested;
                }, System.IO.Path.GetFullPath(data));
                Audio.EndCapture();
                return rc;
            }
            // U360_STEP=<seconds>[@frame]: a fixed frame step other than 1/60, from that frame on
            // (the console's frames run 1/60 to 1/30).
            var stepArg = (Environment.GetEnvironmentVariable("U360_STEP") ?? "").Split('@');
            float step = float.TryParse(stepArg[0], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var st) && st > 0 ? st : 1f / 60f;
            int stepFrom = stepArg.Length > 1 && int.TryParse(stepArg[1], out int sf) ? sf : 0;
            // U360_HEAP_CENSUS_AT=<frame>: what the heap holds then (HeapCensus).
            int censusAt = int.TryParse(Environment.GetEnvironmentVariable("U360_HEAP_CENSUS_AT"), out int ca) ? ca : -1;
            for (int f = 1; f <= frames && !Icalls.QuitRequested; f++)
            {
                if (tmpWatch != null && PlayerLoop.AnimationStep == null) PlayerLoop.AnimationStep = () => TmpWatch("after Update");
                PlayerLoop.Frame(f >= stepFrom ? step : 1f / 60f);
                // U360_TRACE_BUILD=1 (PC): the 3D views built every frame as the console host does, for Scene3D's BUILD3D lines
                if (traceBuild) { Scene3D.EveryFrame = true; if (Scene3D.CheckKept) Scene3D.SpritesAsMeshes = true; RenderList.Build(); Scene3D.Build(); int stale = Scene3D.StaleWorlds(); if (stale > 0) Console.WriteLine($"STALE frame {f}: {stale} mesh draws"); }
                if (tmpWatch != null) TmpWatch("after frame");
                if (f == censusAt) { if (Environment.GetEnvironmentVariable("U360_CENSUS_PATH") is string cp) HeapCensus.Paths(cp); HeapCensus.Run(f); Console.WriteLine($"LAZY prefabs {AssetDb.ShellsMade}, built when looked at {AssetDb.ShellsBuilt}, copies from their data {AssetDb.ShellCopies}; indexes on the drive {ChobFile.LazyFiles} files ({ChobFile.LazyRecords} records), {ChobFile.LazyRecordReads} records read"); }
                if (Preview3D.Frames.Contains(f)) { Preview3D.Dir ??= System.IO.Path.GetFullPath("work/preview3d"); Preview3D.Write(f); }
                if (dumpAt.Contains(f)) DumpState(f);
                // U360_DEBUG_OFF=name[;name...]: those GameObjects (GameObject.Find paths or names) switched off each frame
                if (Environment.GetEnvironmentVariable("U360_DEBUG_OFF") is string offs)
                    foreach (var nm in offs.Split(';'))
                        foreach (var g in Typed.GameObjects)
                            if (!g.IsAsset && g.ActiveSelf && (g.Name == nm || PathHas(g, nm)) && g.Managed is UnityEngine.GameObject ug) ug.SetActive(false);
                if (PlayerLoop.Profile && f % 600 == 0)
                {
                    Console.WriteLine($"frame {f} " + PlayerLoop.ProfileReport(600));
                    var ticks = new Dictionary<Type, long>();
                    var bytes = new Dictionary<Type, long>();
                    PlayerLoop.DrainScriptTicks(ticks, null, bytes);
                    Console.WriteLine($"TOP {f - 599}-{f} ms/frame:{PlayerLoop.TopOf(ticks, 600, 12, out _)}");
                    Console.WriteLine($"ALLOC {f - 599}-{f} KB/frame:{PlayerLoop.TopBytesOf(bytes, 600, 12)}");
                }
                // U360_TEST_LANGUAGE=Name@frame: the language set at that frame as the settings screen sets it (I2's
                // language cache test), and a title text read back in it.
                if (testLanguage != null && f == testLanguageFrame)
                {
                    I2.Loc.LocalizationManager.CurrentLanguage = testLanguage;
                    Console.WriteLine($"LANGUAGE {I2.Loc.LocalizationManager.CurrentLanguage}: UI/Settings = \"{I2.Loc.LocalizationManager.GetTranslation("UI/Settings")}\", UI/Quit Game = \"{I2.Loc.LocalizationManager.GetTranslation("UI/Quit Game")}\"");
                }
                // U360_REWIRED_REPORT=frame: each joystick Rewired sees and the controller definition it chose (its place in
                // ControllerDataFiles.hardwareJoystickMaps: the console data keeps only that one, tools/convert_objects.py).
                if (rewiredReportFrame > 0 && f == rewiredReportFrame) RewiredReport();
                if (report > 0 && f % report == 0)
                {
                    Console.WriteLine($"FRAME {f} t={UnityEngine.Time.time:0.00} scene={Unity360.Engine.Scenes.Active?.Name} objects={Objects.LiveCount} exceptions={Exceptions.Count} missing={Icall.MissingCount}");
                    if (Cult360.Fixes.SpineLazy.FromFile + Cult360.Fixes.SpineLazy.Kept > 0)
                        Console.WriteLine($"SPINE skeletons {Cult360.Fixes.SpineLazy.FromFile} read from their files, {Cult360.Fixes.SpineLazy.Kept} kept in memory, "
                            + $"{Cult360.Fixes.SpineLazy.StringsShared} string tables shared; skins read {Cult360.Fixes.SpineLazy.SkinsRead} of {Cult360.Fixes.SpineLazy.SkinsDeferred}, "
                            + $"animations {Cult360.Fixes.SpineLazy.AnimationsRead} of {Cult360.Fixes.SpineLazy.AnimationsDeferred}; part reads {Unity360.Engine.Blobs.ReadCount} ({Unity360.Engine.Blobs.ReadBytes >> 10} KB)");
                }
                    if (f % 300 == 0 && Environment.GetEnvironmentVariable("U360_TRACE_ANIM") == "1")
                    {
                        Console.WriteLine($"ANIM f{f}: animators updated {Animators.Updated / 300.0:0.#}, curves {Animators.Sampled / 300.0:0}, writes {Animators.Written / 300.0:0} a frame");
                        Animators.Updated = Animators.Sampled = Animators.Written = 0;
                    }
                    if (Environment.GetEnvironmentVariable("U360_OBJECTS_AT") == f.ToString())
                        foreach (var o in Objects.Live()) Console.WriteLine($"OBJ {o.GetType().Name} {o.Name}");
            }
            Audio.EndCapture();
            if (ChobObject.ParseStats != null)
                foreach (var kv in ChobObject.ParseStats.OrderByDescending(k => k.Value.bytes).Take(15))
                    Console.WriteLine($"PARSED {kv.Key}: {kv.Value.n} trees, {kv.Value.bytes >> 10} KB raw");
            Console.WriteLine($"RUN done: {frames} frames in {sw.Elapsed.TotalSeconds:0.0} s; scene loads {Unity360.Engine.SceneLoader.Loads}; active scene {Unity360.Engine.Scenes.Active?.Name}; "
                + $"exceptions {Exceptions.Count}; fields decoded {FieldDecoder.Decoded}, mismatched {FieldDecoder.Mismatched}; data problems {AssetDb.Problems.Count}; missing engine methods {Icall.MissingCount}");
            long peak = 0;
            try { peak = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 >> 20; } catch (Exception) { }
            Console.WriteLine($"MEMORY managed heap {GC.GetTotalMemory(false) >> 20} MB (after GC {GC.GetTotalMemory(true) >> 20} MB), process peak {peak} MB; audio voices {Audio.VoiceCount}; converted files read {ChobFile.LoadedFiles} ({ChobFile.LoadedBytes >> 20} MB)");
            try
            {
                Console.WriteLine($"INPUT Rewired ready={Rewired.ReInput.isReady}" + (Rewired.ReInput.isReady
                    ? $" joysticks={Rewired.ReInput.controllers.joystickCount} keyboard={Rewired.ReInput.controllers.Keyboard != null} players={Rewired.ReInput.players.playerCount}" : ""));
            }
            catch (Exception e) { Console.WriteLine("INPUT Rewired state: " + e.GetType().Name + ": " + e.Message); }
            foreach (var kv in Icall.Report()) Console.WriteLine("  missing " + kv.Key + " x" + kv.Value);
            Console.WriteLine($"PROPS: {Props.Count} property accessors served from the property bag (state only)");
            foreach (var kv in Props.Report()) Console.WriteLine("  props " + kv.Key + " (" + kv.Value + ")");
            foreach (var p in AssetDb.Problems) Console.WriteLine("  data " + p);
            return 0;
        }

        static readonly HashSet<int> dumpAt = new HashSet<int>();
        static string inspect;
        static readonly int rewiredReportFrame = int.TryParse(Environment.GetEnvironmentVariable("U360_REWIRED_REPORT"), out var rrf) ? rrf : 0;

        static void RewiredReport()
        {
            try
            {
                var files = UnityEngine.Resources.FindObjectsOfTypeAll<Rewired.Data.ControllerDataFiles>();
                var maps = files.Length > 0 ? files[0].HardwareJoystickMaps : null;
                int live = 0;
                if (maps != null) foreach (var m in maps) if (m != null) live++;
                Console.WriteLine($"REWIRED data files {files.Length}, maps {maps?.Length ?? 0} ({live} loaded), default {files.FirstOrDefault()?.DefaultHardwareJoystickMap?.ControllerName}");
                foreach (var j in Rewired.ReInput.controllers.Joysticks)
                {
                    int at = -1;
                    if (maps != null) for (int i = 0; i < maps.Length; i++) if (maps[i] != null && maps[i].Guid == j.hardwareTypeGuid) { at = i; break; }
                    Console.WriteLine($"REWIRED joystick \"{j.name}\" hardware \"{j.hardwareName}\" type {j.hardwareTypeGuid}: map index {at}");
                }
            }
            catch (Exception e) { Console.WriteLine("REWIRED report failed: " + e.Message); }
        }

        static readonly string testLanguage = Environment.GetEnvironmentVariable("U360_TEST_LANGUAGE")?.Split('@')[0];
        static readonly int testLanguageFrame = Environment.GetEnvironmentVariable("U360_TEST_LANGUAGE")?.Split('@') is string[] tl && tl.Length > 1 ? int.Parse(tl[1]) : 600;
        static bool PathHas(NGameObject g, string name) { for (var t = g.Transform; t != null; t = t.Parent) if (t.GameObject.Name == name) return true; return false; }

        // U360_DEBUG_TMPWATCH=name (PC): that TextMesh Pro object's dirty flags and inputs after Update and after the frame,
        // logged when one changes (what makes it regenerate every frame)
        static readonly string tmpWatch = Environment.GetEnvironmentVariable("U360_DEBUG_TMPWATCH");
        static readonly Dictionary<string, string> tmpWatchLast = new Dictionary<string, string>();
        static void TmpWatch(string when)
        {
            if (Unity360.Engine.Clock.FrameCount < 1200 || Unity360.Engine.Clock.FrameCount > 1210) return;
            foreach (var g in Typed.GameObjects)
            {
                if (g.IsAsset || !g.ActiveInHierarchy || g.Name != tmpWatch || !(g.Managed is UnityEngine.GameObject go)) continue;
                var t = go.GetComponent<TMPro.TextMeshProUGUI>();
                if (t == null) continue;
                var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.FlattenHierarchy;
                object F(string n) { for (var ty = t.GetType(); ty != null; ty = ty.BaseType) { var fi = ty.GetField(n, bf | System.Reflection.BindingFlags.DeclaredOnly); if (fi != null) return fi.GetValue(t); } return "?"; }
                var comps = string.Join(",", System.Linq.Enumerable.Select(go.GetComponents<UnityEngine.Component>(), c => c.GetType().Name));
                Console.WriteLine($"TMPWATCH f{Unity360.Engine.Clock.FrameCount} {when}: props={F("m_havePropertiesChanged")} layout={F("m_isLayoutDirty")} verts={F("m_VertsDirty")} mat={F("m_isMaterialDirty")} color={F("m_fontColor")} size={F("m_fontSize")} text='{F("m_text")}' rect={t.rectTransform.rect} lossy={t.rectTransform.lossyScale} prevLossy={F("m_previousLossyScaleY")} anim={F("m_isUsingLegacyAnimationComponent")} cr={t.canvasRenderer.GetAlpha()} v0={(t.mesh != null && t.mesh.colors32.Length > 0 ? t.mesh.colors32[0].ToString() + " " + t.mesh.colors32[t.mesh.colors32.Length - 1] : "-")} comps={comps}");
            }
        }

        static readonly bool traceBuild = Environment.GetEnvironmentVariable("U360_TRACE_BUILD") == "1";
        static string audioOut;

        /// <summary>Debug report: time scale and every live Animator's state.</summary>
        static void DumpState(int frame)
        {
            // several at once: --inspect one|another
            var all = inspect;
            foreach (var one in (all ?? "").Split('|')) { inspect = one.Length > 0 ? one : null; DumpOne(frame); }
            inspect = all;
        }
        static void DumpOne(int frame)
        {
            Console.WriteLine($"DUMP frame {frame} scene={Unity360.Engine.Scenes.Active?.Name} timeScale={UnityEngine.Time.timeScale} dt={UnityEngine.Time.deltaTime}");
            // Every live coroutine: owner, iterator, its state number and what it waits on.
            foreach (var c in Coroutines.Live)
            {
                if (c.Done) continue;
                var it = c.Routine;
                var st = it.GetType().GetField("<>1__state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                Console.WriteLine($"  COROUTINE {c.Owner?.Name} {it.GetType().FullName} state={st?.GetValue(it)} waiting={c.Waiting?.GetType().Name ?? "null"}");
            }
            if (inspect != null && inspect.StartsWith("ui:"))
            {
                string want = inspect.Substring(3);
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset || g.Name != want) continue;
                    var go = (UnityEngine.GameObject)g.Managed;
                    var img = go.GetComponent<UnityEngine.UI.Image>();
                    var raw = go.GetComponent<UnityEngine.UI.RawImage>();
                    if (img != null)
                        Console.WriteLine($"  UI {want}: Image sprite={(img.sprite == null ? "null" : img.sprite.name)} type={img.type} outer={(img.sprite != null ? UnityEngine.Sprites.DataUtility.GetOuterUV(img.sprite).ToString() : "-")} rect={(img.sprite != null ? img.sprite.rect.ToString() : "-")} texRect={(img.sprite != null ? img.sprite.textureRect.ToString() : "-")} tex={img.mainTexture?.name} {img.mainTexture?.width}x{img.mainTexture?.height} texel={img.mainTexture?.texelSize}");
                    if (raw != null)
                        Console.WriteLine($"  UI {want}: RawImage tex={raw.texture?.name} uvRect={raw.uvRect} texel={raw.texture?.texelSize} size={raw.texture?.width}x{raw.texture?.height}");
                }
            }
            if (inspect == "ppv2")
            {
                // Every post-process volume's profile: its effects, whether they're on, and their parameters' values.
                const BindingFlags all = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset) continue;
                    foreach (var c in g.Components)
                    {
                        if (!(c is NBehaviour nb && nb.Managed is UnityEngine.Rendering.PostProcessing.PostProcessVolume vol)) continue;
                        var prof = vol.sharedProfile;
                        Console.WriteLine($"  VOLUME {g.Name} active={g.ActiveInHierarchy} enabled={nb.Enabled} global={vol.isGlobal} weight={vol.weight} profile={prof?.name}");
                        if (prof == null) continue;
                        foreach (var st in prof.settings)
                        {
                            var sb = new System.Text.StringBuilder();
                            foreach (var fi in st.GetType().GetFields(all))
                            {
                                var v = fi.GetValue(st);
                                if (v is UnityEngine.Rendering.PostProcessing.ParameterOverride po)
                                {
                                    var val = po.GetType().GetField("value", all)?.GetValue(po);
                                    sb.Append($" {fi.Name}={(po.overrideState ? "" : "(default)")}{val}");
                                }
                            }
                            Console.WriteLine($"    {st.GetType().Name} active={st.active}:{sb}");
                        }
                    }
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("tmp:"))
            {
                // Every live TextMesh Pro text holding the given words: its path, text and sprite asset, and the
                // canvas renderers under it (the sprite sub-meshes): mesh, material, texture, alpha.
                string want = inspect.Substring(4);
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset) continue;
                    foreach (var c in g.Components)
                    {
                        if (!(c is NBehaviour nb && nb.Managed is TMPro.TMP_Text tx) || tx.text == null || !tx.text.Contains(want)) continue;
                        Console.WriteLine($"  TMP {PathOf(g)} {tx.GetType().Name} active={g.ActiveInHierarchy} text=\"{tx.text}\" font={tx.font?.name} spriteAsset={tx.spriteAsset?.name} size={tx.fontSize} color={tx.color}");
                        void Walk(NTransform t, string ind)
                        {
                            foreach (var cc in t.GameObject.Components)
                                if (cc is NCanvasRenderer cr)
                                    Console.WriteLine($"{ind}{t.GameObject.Name} active={t.GameObject.ActiveInHierarchy} CR mesh={(cr.Mesh == null ? "none" : cr.Mesh.Vertices.Length + " verts")} materials={cr.Materials.Length} mat0={(cr.Materials.Length > 0 ? cr.Materials[0]?.name : "-")} tex={cr.Texture?.name} alpha={cr.InheritedAlpha} color={cr.Color} pos={t.Position} local={t.LocalPosition} scale={t.LocalScale}"
                                        + (t is NRectTransform rt2 ? $" aMin={rt2.AnchorMin} aMax={rt2.AnchorMax} pivot={rt2.Pivot} size={rt2.SizeDelta} anch={rt2.AnchoredPosition} rect={rt2.Rect}" : " (Transform)"));
                                else if (cc is NBehaviour b2 && b2.Managed != null && !(b2.Managed is TMPro.TMP_Text))
                                    Console.WriteLine($"{ind}{t.GameObject.Name} {b2.Managed.GetType().Name}{(b2.Enabled ? "" : " (off)")}");
                            foreach (var ch in t.Children) Walk(ch, ind + "  ");
                        }
                        Walk(g.Transform, "    ");
                    }
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("tree:"))
            {
                // tree:NAME: the first live GameObject of that name and everything under it: active, layer, position and
                // what draws (images, raw images, texts, sprite renderers, canvases)
                string want = inspect.Substring(5);
                NGameObject root = null;
                foreach (var g in Typed.GameObjects) if (!g.IsAsset && g.Name == want) { root = g; if (g.ActiveInHierarchy) break; }
                void Node(NTransform t, string ind)
                {
                    var g = t.GameObject;
                    var sb = new System.Text.StringBuilder($"{ind}{g.Name} {(g.ActiveSelf ? "" : "(off) ")}layer={g.Layer} pos={t.Position} scale={t.LocalScale}");
                    foreach (var c in g.Components)
                    {
                        if (c.Managed is UnityEngine.UI.Image im) sb.Append($" [Image {(im.enabled ? "" : "off ")}sprite={(im.sprite == null ? "(null)" : "'" + im.sprite.name + "'")} type={im.type} color={im.color} mat={im.material?.name}]");
                        else if (c.Managed is UnityEngine.UI.RawImage ri) sb.Append($" [RawImage {(ri.enabled ? "" : "off ")}tex={ri.texture?.name} uv={ri.uvRect} color={ri.color}]");
                        else if (c.Managed is TMPro.TMP_Text tx) sb.Append($" [{tx.GetType().Name} {(tx.enabled ? "" : "off ")}\"{(tx.text ?? "").Replace('\n', ' ')}\" mat={tx.fontSharedMaterial?.name}]");
                        else if (c.Managed is UnityEngine.SpriteRenderer sr) sb.Append($" [SpriteRenderer {(sr.enabled ? "" : "off ")}sprite={(sr.sprite == null ? "(null)" : "'" + sr.sprite.name + "' " + (Objects.Of(sr.sprite) as NAsset)?.Source?.PathId)} color={sr.color} layer {sr.sortingLayerName}#{SortingLayers.Index(sr.sortingLayerID)} order={sr.sortingOrder} mat={sr.sharedMaterial?.name} shader={sr.sharedMaterial?.shader?.name}]");
                        else if (c.Managed is UnityEngine.Canvas cv) sb.Append($" [Canvas {cv.renderMode} layer {cv.sortingLayerName}#{SortingLayers.Index(cv.sortingLayerID)} order={cv.sortingOrder} override={cv.overrideSorting} camera={cv.worldCamera?.name} plane={cv.planeDistance}]");
                        else if (c.Managed is UnityEngine.UI.Mask mk) sb.Append($" [Mask show={mk.showMaskGraphic}]");
                        else if (c.Managed is UnityEngine.MeshRenderer mr) sb.Append($" [MeshRenderer {(mr.enabled ? "" : "off ")}mats={string.Join(",", System.Linq.Enumerable.Select(mr.sharedMaterials, m => m?.name + "/" + m?.renderQueue))}]");
                        else if (c.Managed is UnityEngine.MeshFilter mf) sb.Append($" [MeshFilter {mf.sharedMesh?.name} subs={mf.sharedMesh?.subMeshCount} verts={mf.sharedMesh?.vertexCount}]");
                        else if (c.Managed is UnityEngine.SkinnedMeshRenderer smr) sb.Append($" [Skinned {(smr.enabled ? "" : "off ")}mat={smr.sharedMaterial?.name}]");
                        else if (c.Managed is UnityEngine.Renderer orr) sb.Append($" [{orr.GetType().Name} {(orr.enabled ? "" : "off ")}mat={orr.sharedMaterial?.name}]");
                        else if (c.Managed != null && !(c.Managed is UnityEngine.Transform) && !(c.Managed is UnityEngine.CanvasRenderer)) sb.Append($" [{c.Managed.GetType().Name}]");
                    }
                    Console.WriteLine(sb.ToString());
                    foreach (var ch in t.Children) Node(ch, ind + "  ");
                }
                if (root == null) Console.WriteLine("  TREE no " + want); else Node(root.Transform, "  ");
                return;
            }
            if (inspect != null && inspect.StartsWith("path:"))
            {
                // path:Type.Member.Member: a static member, then members of what it holds (fields or properties), and the fields
                // of the last (a post effect's parameters by their values).
                const System.Reflection.BindingFlags every = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                var parts = inspect.Substring(5).Split('.');
                object at = null; System.Type ty = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) if ((ty = asm.GetType(parts[0])) != null) break;
                object Member(System.Type t, object o, string name)
                {
                    for (; t != null; t = t.BaseType)
                    {
                        var f = t.GetField(name, every); if (f != null) return f.GetValue(o);
                        var q = t.GetProperty(name, every); if (q != null) return q.GetValue(o);
                    }
                    return null;
                }
                for (int i = 1; i < parts.Length && ty != null; i++) { at = Member(ty, at, parts[i]); ty = at?.GetType(); }
                Console.WriteLine($"  PATH {inspect.Substring(5)} = {at ?? "null"}");
                if (at != null)
                    foreach (var fi in at.GetType().GetFields(every))
                    {
                        object v; try { v = fi.GetValue(at); } catch { v = "?"; }
                        if (v != null && fi.FieldType.Name.EndsWith("Parameter", StringComparison.Ordinal)) v = $"{Member(v.GetType(), v, "value") ?? "null"} (over {Member(v.GetType(), v, "overrideState")})";
                        Console.WriteLine($"    {fi.Name} = {v ?? "null"}");
                    }
                return;
            }
            if (inspect != null && inspect.StartsWith("so:"))
            {
                // so:TypeName: every loaded ScriptableObject of that type and its fields
                string sw = inspect.Substring(3);
                foreach (var o in Objects.Live())
                {
                    if (o.Managed == null || o.Managed.GetType().Name != sw) continue;
                    var sb = new System.Text.StringBuilder($"  SO {o.Name}:");
                    foreach (var fi in o.Managed.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                    {
                        object v; try { v = fi.GetValue(o.Managed); } catch { v = "?"; }
                        sb.Append(' ').Append(fi.Name).Append('=').Append(v?.ToString() ?? "null");
                    }
                    Console.WriteLine(sb.ToString());
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("comp:"))
            {
                // comp:TypeName: every live component of that script type and its fields (public and private)
                string want = inspect.Substring(5);
                const System.Reflection.BindingFlags anyf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset) continue;
                    foreach (var c in g.Components)
                    {
                        if (c.Managed == null || c.Managed.GetType().Name != want) continue;
                        string at = g.Name; for (var pt = g.Transform?.Parent; pt != null; pt = pt.Parent) at = pt.GameObject.Name + "/" + at;
                        var sb = new System.Text.StringBuilder($"  COMP {at} active={g.ActiveInHierarchy}:");
                        foreach (var fi in c.Managed.GetType().GetFields(anyf))
                        {
                            object v; try { v = fi.GetValue(c.Managed); } catch { v = "?"; }
                            string vs = v is System.Collections.IList l && !(v is string) ? $"[{l.Count}]" : v?.ToString() ?? "null";
                            if (vs.Length > 80) vs = vs.Substring(0, 80);
                            sb.Append(' ').Append(fi.Name).Append('=').Append(vs);
                        }
                        Console.WriteLine(sb.ToString());
                    }
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("mat:"))
            {
                string Facts(MaterialState st) { var sf = ShaderFacts.Of(st.Shader); return sf == null ? "unknown" : $"blend {sf.SrcBlend(st)}/{sf.DstBlend(st)} zwrite {sf.ZWrite(st)} cull {sf.Cull(st)}{(sf.Cutout ? " cutout" : "")}"; }
                // mat:WORD: every live renderer whose GameObject path contains WORD: its materials' shader, queue, keywords,
                // textures, colours and floats (why an object draws dark, flat or white on the console).
                string want = inspect.Substring(4);
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset) continue;
                    string path = PathOf(g);
                    if (path.IndexOf(want, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (var c in g.Components)
                    {
                        var gr = (c as NBehaviour)?.Managed as UnityEngine.UI.Graphic;
                        var r = c.Managed as UnityEngine.Renderer;
                        if (r == null && gr == null) continue;
                        var shown = r != null ? r.sharedMaterials : new[] { gr.material };
                        Console.WriteLine($"  RENDERER {path} {(r != null ? r.GetType().Name : gr.GetType().Name)} active={g.ActiveInHierarchy} enabled={c.Enabled} layer={g.Layer} materials={shown.Length}");
                        foreach (var m in shown)
                        {
                            if (m == null) { Console.WriteLine("    (null material)"); continue; }
                            var ms = MaterialState.Of(m);
                            var sb = new System.Text.StringBuilder($"    MATERIAL {m.name} shader={m.shader?.name} queue={Scene3D.QueueFor(ms, m)}{(ms.RenderQueue >= 0 ? " (the material's)" : "")} state={Facts(ms)} keywords=[{string.Join(" ", ms.Keywords)}]");
                            foreach (var kv in ms.Textures) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value?.name}");
                            foreach (var kv in ms.Vectors) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value}");
                            foreach (var kv in ms.Floats) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value}");
                            foreach (var kv in ms.TexST) if (kv.Value != new UnityEngine.Vector4(1, 1, 0, 0)) sb.Append($" ST{ShaderProps.Name(kv.Key)}={kv.Value}");
                            Console.WriteLine(sb.ToString());
                        }
                    }
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("layer:"))
            {
                // layer:N: every live renderer on that layer: its place, size, axes, shader, material's values and its block's.
                int want = int.Parse(inspect.Substring(6));
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset || g.Layer != want || !g.ActiveInHierarchy) continue;
                    foreach (var c in g.Components)
                    {
                        if (!(c.Managed is UnityEngine.Renderer r) || !(c is NRenderer nr)) continue;
                        var w = g.Transform.WorldRef;
                        var m = r.sharedMaterial;
                        var sb = new System.Text.StringBuilder($"  LAYER {PathOf(g)} {r.GetType().Name} enabled={c.Enabled} shader={m?.shader?.name} material={m?.name} at=({w.m03:f2},{w.m13:f2},{w.m23:f2}) x=({w.m00:f2},{w.m10:f2},{w.m20:f2}) y=({w.m01:f2},{w.m11:f2},{w.m21:f2}) z=({w.m02:f2},{w.m12:f2},{w.m22:f2})");
                        void Values(string what, MaterialState ms)
                        {
                            if (ms == null) return;
                            sb.Append(" | ").Append(what).Append(" [").Append(string.Join(" ", ms.Keywords)).Append(']');
                            foreach (var kv in ms.Textures) if (kv.Value != null) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value.name} {kv.Value.width}x{kv.Value.height}");
                            foreach (var kv in ms.Vectors) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value}");
                            foreach (var kv in ms.Floats) sb.Append($" {ShaderProps.Name(kv.Key)}={kv.Value}");
                        }
                        if (m != null) Values("material", MaterialState.Of(m));
                        Values("block", nr.Block);
                        Console.WriteLine(sb.ToString());
                    }
                }
                return;
            }
            if (inspect == "bare")
            {
                // Every draw of the frame's scene lists with no picture though its material or sprite may have one: whose it is.
                foreach (var v in Scene3D.Build())
                    foreach (var l in new[] { v.Opaque, v.Transparent })
                        foreach (var d in l)
                        {
                            if (d.Texture != null || d.Mesh == null || d.Mesh.Vertices.Length <= 4) continue;
                            string p = d.Name;
                            if (d.Renderer != null && Objects.Of(d.Renderer) is NComponent oc && oc.GameObject != null) { p = oc.GameObject.Name; for (var t = oc.GameObject.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; }
                            var sp = (Objects.Of(d.Renderer) as NSpriteRenderer)?.Sprite;
                            Console.WriteLine($"  BARE {p}: kind {d.Kind} vertices {d.Mesh.Vertices.Length} shader={d.Mat?.Shader?.name} material={d.Material?.name} sprite={(sp != null ? sp.name + " texture " + (sp.texture != null ? sp.texture.name : "none") : "-")} colour {d.Color}");
                            if (d.Mat != null)
                                Console.WriteLine("    " + string.Join(" ", d.Mat.Textures.Where(kv => kv.Value != null).Select(kv => $"{ShaderProps.Name(kv.Key)}={kv.Value.name} {kv.Value.width}x{kv.Value.height} wrap {kv.Value.wrapMode}"))
                                    + " | " + string.Join(" ", d.Mat.Vectors.Select(kv => $"{ShaderProps.Name(kv.Key)}={kv.Value}")) + " | " + string.Join(" ", d.Mat.Floats.Select(kv => $"{ShaderProps.Name(kv.Key)}={kv.Value}")));
                        }
                return;
            }
            if (inspect == "paper")
            {
                // Every Stylizer (the title's and the white room's paper look): its palettes, pattern, grain and where their texels are.
                string Tx(UnityEngine.Texture t) { var s = (Objects.Of(t) as NAsset)?.Source; return t == null ? "none" : $"{t.name} {t.width}x{t.height} filter={t.filterMode} wrap={t.wrapMode} [{(s != null ? s.File.Path + " " + s.PathId : "made")}]"; }
                foreach (var o in Objects.Live())
                {
                    if (!(o is NBehaviour nb) || !(nb.Managed is Beffio.Dithering.Stylizer st) || nb.GameObject == null) continue;
                    var g = st.profile != null ? st.profile.grain : null;
                    Console.WriteLine($"  PAPER {nb.GameObject.Name} asset={nb.GameObject.IsAsset} active={nb.GameObject.ActiveInHierarchy} enabled={nb.Enabled} intensity={st.EffectIntensity} dither={st.Dither} grain={st.Grain}/{st.Grain_Old}/{st.Grain_New} second={st.UseSecondPalette} lerp={st.LerpPalette} mask={st.UseColorMask}");
                    if (st.Palette != null) Console.WriteLine($"    palette {st.Palette.name} count={st.Palette.MixedColorCount} {Tx(st.Palette.Texture)}");
                    if (st.Palette2 != null) Console.WriteLine($"    palette2 {st.Palette2.name} count={st.Palette2.MixedColorCount} {Tx(st.Palette2.Texture)}");
                    if (st.Pattern != null) Console.WriteLine($"    pattern {st.Pattern.name} {Tx(st.Pattern.Texture)}");
                    if (g != null) Console.WriteLine($"    grain {st.profile.name} enabled={g.enabled} colored={g.settings.colored} intensity={g.settings.intensity} size={g.settings.size} luminance={g.settings.luminanceContribution} animated={g.settings.animated}");
                }
                return;
            }
            if (inspect == "wind")
            {
                // Every sprite whose shader moves its vertices: its sprite's second textures (the wind map), place and size.
                var told = new HashSet<string>();
                foreach (var o in Objects.Live())
                {
                    if (!(o is NSpriteRenderer sr) || sr.Destroyed || sr.GameObject == null || sr.GameObject.IsAsset || !sr.GameObject.ActiveInHierarchy || sr.Sprite == null || sr.Materials.Length == 0) continue;
                    var wms = MaterialState.Of(sr.Materials[0]);
                    if (wms == null || !wms.Keywords.Contains("_ANIMATEVERTEX_ON")) continue;
                    var ns = Objects.Of(sr.Sprite) as NAsset; var info = Sprites.Of(sr.Sprite);
                    if (!told.Add(info.Name + sr.Materials[0].name)) continue;
                    string second = "";
                    if (ns?.Source != null)
                        foreach (var s2 in Tree.List(Tree.Get(ns.Source.Tree, "m_RD"), "secondaryTextures")) second += " own:" + Tree.Str(s2, "name") + "=" + Tree.Ptr(s2, "texture").PathId;
                    if (info.IncludedAtlas != null && (Objects.Of(info.IncludedAtlas) as NAsset)?.Source is ChobObject ac)
                    {
                        foreach (var e in Tree.List(ac.Tree, "m_RenderDataMap"))
                        {
                            var sec = Tree.List(Tree.Get(e, "second"), "secondaryTextures");
                            if (sec.Count == 0 && e is System.Collections.Generic.List<object> le && le.Count > 1) sec = Tree.List(le[1], "secondaryTextures");
                            if (sec.Count > 0) { second += $" atlas {ac.File.Path} {ac.PathId}: {sec.Count} " + Tree.Str(sec[0], "name") + "=" + Tree.Ptr(sec[0], "texture").PathId; break; }
                        }
                    }
                    var w = sr.GameObject.Transform.LocalToWorld; var bx = info.LocalBounds;
                    Console.WriteLine($"  WIND {sr.Name} sprite={info.Name} material={sr.Materials[0].name} box=({bx.x:0.00},{bx.y:0.00})..({bx.z:0.00},{bx.w:0.00}) verts={info.Vertices.Length} at=({w.m03:0.0},{w.m13:0.0},{w.m23:0.0}) x=({w.m00:0.00},{w.m10:0.00},{w.m20:0.00}) y=({w.m01:0.00},{w.m11:0.00},{w.m21:0.00}) atlas={(info.IncludedAtlas != null)} second:{second}");
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("key:"))
            {
                // key:NAME: every loaded texture whose name has NAME in it, with its key in the console's texture pack.
                foreach (var o in Objects.Live())
                    if (o is NAsset na && na.Source != null && na.Managed is UnityEngine.Texture kt && kt.name.Contains(inspect.Substring(4), StringComparison.Ordinal))
                        Console.WriteLine($"  KEY {kt.name} {kt.width}x{kt.height} filter={kt.filterMode} wrap={kt.wrapMode} {na.Source.File.Path} {na.Source.PathId}");
                return;
            }
            if (inspect == "casters")
            {
                // Every live renderer that casts a shadow, by shader and size; the big ones and the moving ones by name.
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var o in Objects.Live())
                {
                    if (!(o is NRenderer nr) || nr.GameObject == null || nr.GameObject.IsAsset || !nr.GameObject.ActiveInHierarchy || !nr.Enabled || nr.CastShadows == 0) continue;
                    var b = ((UnityEngine.Renderer)nr.Managed).bounds;
                    var m = nr.Materials.Length > 0 ? nr.Materials[0] : null;
                    Console.WriteLine($"  CASTER {nr.CastShadows} {nr.Managed.GetType().Name} layer={nr.GameObject.Layer} at=({b.center.x:f1},{b.center.y:f1},{b.center.z:f1}) size=({b.size.x:f1},{b.size.y:f1},{b.size.z:f1}) shader={m?.shader?.name} material={m?.name} {PathOf(nr.GameObject)}");
                }
                return;
            }
            if (inspect != null && inspect.StartsWith("tex:"))
            {
                // Every live UI graphic and renderer that draws the named texture: its path, colour and material.
                string want = inspect.Substring(4);
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var g in Typed.GameObjects)
                {
                    if (g.IsAsset) continue;
                    foreach (var c in g.Components)
                    {
                        if (c is NBehaviour nb && nb.Managed is UnityEngine.UI.Graphic gr && gr.mainTexture != null && gr.mainTexture.name == want)
                            Console.WriteLine($"  GRAPHIC {PathOf(g)} {gr.GetType().Name} active={g.ActiveInHierarchy} enabled={nb.Enabled} color={gr.color} material={gr.material?.name} shader={gr.material?.shader?.name} canvas={gr.canvas?.renderMode} raycast={gr.raycastTarget}" + (gr is UnityEngine.UI.RawImage ri ? $" uv={ri.uvRect}" : ""));
                        if (c.Managed is UnityEngine.Renderer r)
                            foreach (var m in r.sharedMaterials)
                                if (m != null && m.mainTexture != null && m.mainTexture.name == want)
                                    Console.WriteLine($"  RENDERER {PathOf(g)} {r.GetType().Name} active={g.ActiveInHierarchy} material={m.name} shader={m.shader?.name} color={(m.HasProperty("_Color") ? m.color.ToString() : "-")} keywords={string.Join(" ", m.shaderKeywords)}");
                    }
                }
                return;
            }
            if (inspect == "canvases")
            {
                // Every root canvas: its path, mode, camera, and the objects (active, with CanvasRenderers) below it
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                foreach (var cv in Typed.Canvases)
                {
                    if (cv.GameObject == null || cv.GameObject.IsAsset || !cv.IsRoot) continue;
                    int all = 0, active = 0, crs = 0, crActive = 0;
                    void Count(NTransform t, bool act)
                    {
                        all++; act &= t.GameObject.ActiveSelf; if (act) active++;
                        foreach (var c in t.GameObject.Components) if (c is NCanvasRenderer) { crs++; if (act) crActive++; }
                        foreach (var ch in t.Children) Count(ch, act);
                    }
                    Count(cv.GameObject.Transform, true);
                    Console.WriteLine($"  CANVAS {PathOf(cv.GameObject)} mode={cv.Mode} active={cv.GameObject.ActiveInHierarchy} enabled={cv.Enabled} cam={(cv.WorldCamera == null ? "-" : cv.WorldCamera.name)} objects {all} ({active} active), canvas renderers {crs} ({crActive} active)");
                }
                return;
            }
            if (inspect == "globals")
            {
                // The shaders' global values (Shader.SetGlobal*): what the scene's fades, wind and lights are driven by.
                foreach (var kv in ShaderProps.Globals.Vectors) Console.WriteLine($"  GLOBAL {ShaderProps.Name(kv.Key)} = {kv.Value}");
                foreach (var kv in ShaderProps.Globals.Floats) Console.WriteLine($"  GLOBAL {ShaderProps.Name(kv.Key)} = {kv.Value}");
                foreach (var kv in ShaderProps.Globals.Textures) Console.WriteLine($"  GLOBAL {ShaderProps.Name(kv.Key)} = {kv.Value?.name} {kv.Value?.width}x{kv.Value?.height}");
                return;
            }
            if (inspect == "cameras" || inspect == "lights")
            {
                // Every live camera (depth order) and light: what Scene3D and RenderList see.
                string PathOf(NGameObject g) { string p = g.Name; for (var t = g.Transform.Parent; t != null; t = t.Parent) p = t.GameObject.Name + "/" + p; return p; }
                var cams = new List<NCamera>();
                foreach (var o in Objects.Live()) if (o is NCamera c && c.GameObject != null && !c.GameObject.IsAsset) cams.Add(c);
                cams.Sort((x, y) => x.Depth.CompareTo(y.Depth));
                foreach (var c in cams)
                {
                    var rt = c.Target;
                    Console.WriteLine($"  CAMERA {PathOf(c.GameObject)} active={c.GameObject.ActiveInHierarchy} enabled={c.Enabled} depth={c.Depth} clear={c.ClearFlags} bg={c.Background} rect={c.Rect} ortho={c.Ortho} size={c.OrthoSize} fov={c.Fov} near={c.Near} far={c.Far} mask=0x{c.CullingMask:x} aspect={c.AspectOverride} target={(rt == null ? "screen" : rt.name + " " + rt.width + "x" + rt.height)} pos={c.GameObject.Transform.Position} rot={c.GameObject.Transform.Rotation.eulerAngles}");
                }
                foreach (var o in Objects.Live())
                {
                    if (!(o is NLight l) || l.GameObject == null || l.GameObject.IsAsset) continue;
                    var scripts = new List<string>();
                    foreach (var c in l.GameObject.Components) if (c is NBehaviour nb && nb.Managed != null) scripts.Add(nb.Managed.GetType().Name);
                    Console.WriteLine($"  LIGHT {PathOf(l.GameObject)} active={l.GameObject.ActiveInHierarchy} enabled={l.Enabled} type={l.Type} color={l.Color} intensity={l.Intensity} shadows={l.Shadows} strength={l.ShadowStrength} towards={l.GameObject.Transform.Rotation * UnityEngine.Vector3.forward} range={l.Range} spot={l.SpotAngle} mask=0x{l.CullingMask:x} pos={l.GameObject.Transform.Position} [{string.Join(",", scripts)}]");
                }
                Console.WriteLine($"  AMBIENT {Scene3D.Ambient} fog={Scene3D.FogOn} {Scene3D.FogMode} {Scene3D.FogStart}-{Scene3D.FogEnd} density={Scene3D.FogDensity} color={Scene3D.FogColor}");
                return;
            }
            if (inspect != null)
            {
                foreach (var g in Typed.GameObjects)
                {
                    if (g.Name != inspect) continue;
                    Console.WriteLine($"  active={g.ActiveInHierarchy}");
                    string path = g.Name;
                    for (var t = g.Transform.Parent; t != null; t = t.Parent) path = t.GameObject.Name + "/" + path;
                    var rt = g.Transform as NRectTransform;
                    Console.WriteLine($"  object {path} pos={g.Transform.Position} local={g.Transform.LocalPosition}" + (rt != null ? $" anchorMin={rt.AnchorMin} anchorMax={rt.AnchorMax} pivot={rt.Pivot} sizeDelta={rt.SizeDelta} rect={rt.Rect}" : ""));
                    void Tree(NTransform t, string ind)
                    {
                        foreach (var ch in t.Children)
                        {
                            var cg = ch.GameObject; var crt = ch as NRectTransform;
                            var names = new List<string>();
                            foreach (var c in cg.Components) names.Add(c.Managed?.GetType().Name + (c is NBehaviour nb && !nb.Enabled ? "(off)" : ""));
                            Console.WriteLine($"{ind}{cg.Name}{(cg.ActiveSelf ? "" : " [inactive]")} pos={ch.Position} scale={ch.LocalScale}" + (crt != null ? $" aMin={crt.AnchorMin} aMax={crt.AnchorMax} pivot={crt.Pivot} size={crt.SizeDelta} anch={crt.AnchoredPosition}" : "") + " {" + string.Join(",", names) + "}");
                            foreach (var c in cg.Components)
                                if (c is NBehaviour nb2 && (nb2.Managed is UnityEngine.UI.Text || nb2.Managed is UnityEngine.UI.LayoutElement || nb2.Managed is UnityEngine.UI.Image))
                                    foreach (var fi in Serialization.Fields(nb2.Managed.GetType()))
                                    {
                                        object v = fi.GetValue(nb2.Managed);
                                        if (v is UnityEngine.UI.FontData fd) v = $"font={fd.font} size={fd.fontSize} style={fd.fontStyle} bestFit={fd.bestFit} min={fd.minSize} max={fd.maxSize} align={fd.alignment} alignByGeom={fd.alignByGeometry} rich={fd.richText} hOverflow={fd.horizontalOverflow} vOverflow={fd.verticalOverflow} lineSpacing={fd.lineSpacing}";
                                        string vs = v?.ToString() ?? "null";
                                        if (vs.Length > 200) vs = vs.Substring(0, 200);
                                        Console.WriteLine($"{ind}    .{fi.Name} = {vs}");
                                    }
                            Tree(ch, ind + "  ");
                        }
                    }
                    for (var at = g.Transform.Parent; at != null; at = at.Parent)
                        Console.WriteLine($"    ^ {at.GameObject.Name} local={at.LocalPosition} scale={at.LocalScale}" + (at is NRectTransform art ? $" aMin={art.AnchorMin} aMax={art.AnchorMax} pivot={art.Pivot} size={art.SizeDelta} anch={art.AnchoredPosition} rect={art.Rect}" : " (Transform)"));
                    Tree(g.Transform, "    | ");
                    foreach (var c in g.Components)
                    {
                        if (c is NSpriteRenderer dsr) { Console.WriteLine($"    SpriteRenderer enabled={dsr.Enabled} sprite={(dsr.Sprite != null ? dsr.Sprite.name : "null")} visible={RenderList.IsVisible(dsr)}"); continue; }
                        if (c is NRigidbody2D drb) { Console.WriteLine($"    Rigidbody2D {drb.BodyType} simulated={drb.Simulated} gravity={drb.GravityScale} constraints={drb.Constraints} velocity={drb.Velocity}"); continue; }
                        if (c is NCollider2D dc) { Console.WriteLine($"    {dc.Kind} collider enabled={dc.Enabled} trigger={dc.IsTrigger} live={dc.Live}"); continue; }
                        if (!(c is NBehaviour b)) { Console.WriteLine("    " + c.Managed.GetType().Name); continue; }
                        Console.WriteLine("    " + b.Managed.GetType().FullName + (b.Enabled ? "" : " (disabled)"));
                        foreach (var fi in Serialization.Fields(b.Managed.GetType()))
                        {
                            object v = fi.GetValue(b.Managed);
                            string vs = v is UnityEngine.RectOffset ro ? $"RectOffset(l={ro.left} r={ro.right} t={ro.top} b={ro.bottom})" : v?.ToString() ?? "null";
                            if (vs.Length > 120) vs = vs.Substring(0, 120);
                            Console.WriteLine($"      {fi.Name} = {vs}");
                        }
                    }
                }
                return;
            }
            foreach (var o in Objects.Live())
            {
                if (!(o is NAnimator an) || an.GameObject == null) continue;
                string path = an.GameObject.Name;
                for (var t = an.GameObject.Transform.Parent; t != null; t = t.Parent) path = t.GameObject.Name + "/" + path;
                string st = "-";
                if (an.Data != null && an.Layers.Length > 0)
                {
                    var l = an.Layers[0];
                    var s0 = an.StateAt(0, l.Current.State);
                    st = (s0 == null ? "?" : an.Data.NameOf(s0.PathId)) + $" t={l.Current.Time:0.00} n={an.Normalized(0, l.Current):0.00}" + (l.Next != null ? " ->" + an.Data.NameOf(an.StateAt(0, l.Next.State)?.PathId ?? 0) : "");
                }
                Console.WriteLine($"  animator {path} active={an.GameObject.ActiveInHierarchy} enabled={an.Enabled} mode={an.UpdateMode} speed={an.Speed} init={an.Initialized} state={st}");
            }
        }

        /// <summary>Trace the field decode of one converted object: fields FILE PATHID [--data DIR].</summary>
        static int Fields(string[] a)
        {
            string data = a.Length > 3 && a[2] == "--data" ? a[3] : "work/GameData";
            Platform.SaveRoot = System.IO.Path.GetFullPath("work/managed/save");
            AssetDb.Init(System.IO.Path.GetFullPath(data));
            var f = AssetDb.File(a[0]);
            var co = f.Get(long.Parse(a[1]));
            var raw = Tree.Get(co.Tree, "_raw") as byte[];
            Console.WriteLine($"{co.Type} {Tree.Str(co.Tree, "m_Name")} raw={raw?.Length} script={AssetDb.ScriptType(co)}");
            FieldDecoder.Trace = Console.WriteLine;
            var t = AssetDb.ScriptType(co);
            var inst = typeof(UnityEngine.ScriptableObject).IsAssignableFrom(t) || typeof(UnityEngine.MonoBehaviour).IsAssignableFrom(t)
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t) : null;
            FieldDecoder.Apply(inst, co, null);
            Console.WriteLine($"decoded {FieldDecoder.Decoded} mismatched {FieldDecoder.Mismatched}");
            return 0;
        }

        /// <summary>resource PATH [TYPE]: what Resources.Load answers, outside a run.</summary>
        static int Resource(string[] a)
        {
            Platform.SaveRoot = System.IO.Path.GetFullPath("work/managed/save");
            AssetDb.Init(System.IO.Path.GetFullPath("work/GameData"));
            var t = a.Length > 1 ? Find.TypeByName(a[1]) : typeof(UnityEngine.Object);
            var o = UnityEngine.Resources.Load(a[0], t);
            Console.WriteLine($"Resources.Load(\"{a[0]}\", {t}) = {(o == null ? "null" : o.GetType().FullName + " '" + o.name + "'")}");
            foreach (var kv in Icall.Report()) Console.WriteLine("  missing " + kv.Key + " x" + kv.Value);
            foreach (var p in AssetDb.Problems) Console.WriteLine("  data " + p);
            return 0;
        }

        static int Smoke()
        {
            // Unity's own managed math, unchanged.
            var v = new UnityEngine.Vector3(3, 0, 4);
            Console.WriteLine("Vector3(3,0,4).magnitude = " + v.magnitude + ", normalized = " + v.normalized);
            Console.WriteLine("Mathf.Round(2.5f) = " + UnityEngine.Mathf.Round(2.5f) + ", Mathf.Round(3.5f) = " + UnityEngine.Mathf.Round(3.5f));
            Console.WriteLine("Engine methods reached but missing: " + Icall.MissingCount);
            return 0;
        }
    }
}
