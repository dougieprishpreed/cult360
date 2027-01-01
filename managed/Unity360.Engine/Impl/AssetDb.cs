using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>Engine record of a loaded asset (Sprite, Material, AudioClip, ...): its converted fields.</summary>
    public sealed class NAsset : NObject
    {
        public ChobObject Source;
    }

    /// <summary>
    /// The converted game data (GameData/objects/*.chob) and the managed objects
    /// made from it. Assets are built on first reference, as Unity loads them.
    /// </summary>
    public static class AssetDb
    {
        public static string Root;
        static readonly Dictionary<string, ChobFile> files = new Dictionary<string, ChobFile>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<(ChobFile, long), UObject> built = new Dictionary<(ChobFile, long), UObject>();
        /// <summary>The converted files loaded so far (the memory census walks them).</summary>
        public static IEnumerable<ChobFile> LoadedFiles => files.Values.Where(f => f != null);
        public static readonly List<string> Problems = new List<string>();
        /// <summary>
        /// Scene loads read the animator controllers they built (ControllerData.WarmNext), their clips and
        /// sprites, under the loading screen (U360_WARM_ANIMATION=0: when an animator first plays). Off, a
        /// prefab's first spawn read them in the frame: the twenty-sixth run's Frogs fight read 466 objects
        /// from the drive in play (each a block read, some a file opened again: 100-450 ms hitches), with it
        /// 34; Forest Follies on PC 479 against 64, the heap the same (68-69 MB, the census at frame 4300).
        /// </summary>
        public static readonly bool WarmAnimation = Environment.GetEnvironmentVariable("U360_WARM_ANIMATION") != "0";

        public static string[] BuildScenes = new string[0];
        public static readonly Dictionary<int, string> Tags = new Dictionary<int, string>
        {
            [0] = "Untagged", [1] = "Respawn", [2] = "Finish", [3] = "EditorOnly", [5] = "MainCamera", [6] = "Player", [7] = "GameController",
        };
        public static readonly string[] Layers = new string[32];
        public static readonly Dictionary<string, PPtr> ResourcePaths = new Dictionary<string, PPtr>(StringComparer.OrdinalIgnoreCase);
        public static readonly List<KeyValuePair<string, PPtr>> ResourceList = new List<KeyValuePair<string, PPtr>>();
        public static object PlayerSettings;
        /// <summary>Non-zero while objects are being built from data.</summary>
        public static int Loading;

        public static void Init(string gameData)
        {
            Root = gameData;
            // Load every assembly the game references, so type lookups by name
            // see all Unity modules (the runtime loads them lazily otherwise).
            var seen = new HashSet<string>();
            void Walk(Assembly asm)
            {
                AssemblyName[] refs;
                // (NativeAOT has no references to list: every assembly is compiled in and loaded)
                try { refs = asm.GetReferencedAssemblies(); }
                catch (PlatformNotSupportedException) { foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) seen.Add(a.GetName().Name); return; }
                foreach (var r in refs)
                    if (seen.Add(r.Name))
                        try { Walk(Assembly.Load(r)); } catch (Exception) { }
            }
            Walk(Assembly.Load("Assembly-CSharp"));
            // Unity loads every assembly of the player's Managed folder at
            // startup; Rewired looks for its platform library among them.
            // (An AOT build has no DLL files: the player's own list of them.)
            string[] dlls;
            try { dlls = Directory.GetFiles(AppContext.BaseDirectory, "*.dll"); } catch (Exception) { dlls = new string[0]; }
            if (!Array.Exists(dlls, d => Path.GetFileName(d).StartsWith("Rewired_Core")))
                dlls = new[] { "Rewired_Core", "Rewired_Windows", "Rewired_Windows_Lib", "Rewired_Config_Manager", "Rewired_Config_ManagerA", "GalaxyCSharp", "Assembly-CSharp-firstpass" };
            foreach (var dll in dlls)
            {
                string an = Path.GetFileNameWithoutExtension(dll);
                if (!(an.StartsWith("Rewired") || an.StartsWith("UnityEngine") || an.StartsWith("Assembly-CSharp") || an.StartsWith("Galaxy"))) continue;
                if (seen.Add(an)) try { Walk(Assembly.Load(an)); } catch (Exception) { }
            }
            string objects = Path.Combine(gameData, "objects");
            if (!ReadFileIndex(objects))
                foreach (var f in Directory.GetFiles(objects, "*.chob", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    paths[name] = f;
                }
            ReadLongNames(objects);
            ShaderFacts.Load(objects);
            var ggm = File("globalgamemanagers");
            foreach (var o in ggm.All())
            {
                switch (o.Type)
                {
                    case "TimeManager":
                        Clock.FixedDeltaTime = Tree.Float(o.Tree, "Fixed Timestep", 0.02f);
                        Clock.MaximumDeltaTime = Tree.Float(o.Tree, "Maximum Allowed Timestep", 1f / 3f);
                        Clock.TimeScale = Tree.Float(o.Tree, "m_TimeScale", 1f);
                        break;
                    case "BuildSettings":
                        BuildScenes = Tree.List(o.Tree, "scenes").Select(x => x as string ?? "").ToArray();
                        break;
                    case "TagManager":
                        {
                            var tags = Tree.List(o.Tree, "tags");
                            for (int i = 0; i < tags.Count; i++) Tags[20000 + i] = tags[i] as string ?? "";
                            var layers = Tree.List(o.Tree, "layers");
                            for (int i = 0; i < layers.Count && i < 32; i++) Layers[i] = layers[i] as string ?? "";
                            SortingLayers.Layers.Clear();
                            foreach (var l in Tree.List(o.Tree, "m_SortingLayers"))
                                SortingLayers.Layers.Add((Tree.Str(l, "name"), (int)(uint)Tree.Int(l, "uniqueID")));
                            if (SortingLayers.Layers.Count == 0) SortingLayers.Layers.Add(("Default", 0));
                            break;
                        }
                    case "ResourceManager":
                        if (o.Encoded(out var rc, once: true))
                        {
                            // (2 MB, most of it the assets each resource depends on: read in place)
                            for (int n = rc.Map(); n > 0; n--)
                            {
                                if (rc.Key() != "m_Container") { rc.Skip(); continue; }
                                for (int k = rc.List(); k > 0; k--)
                                {
                                    int two = rc.List();
                                    if (two != 2) { for (; two > 0; two--) rc.Skip(); continue; }
                                    string p = rc.Str();
                                    bool isPtr = rc.Tag == 10;
                                    var ptr = rc.Ptr();
                                    if (p == null || !isPtr) continue;
                                    ResourceList.Add(new KeyValuePair<string, PPtr>(p, ptr));
                                    if (!ResourcePaths.ContainsKey(p)) ResourcePaths[p] = ptr;
                                }
                            }
                            if (ChobObject.CheckEncoded)
                            {
                                var l = Tree.List(o.Tree, "m_Container").Where(e => e is List<object> q && q.Count == 2 && q[0] is string && q[1] is PPtr).Select(e => (List<object>)e).ToList();
                                bool same = l.Count == ResourceList.Count;
                                for (int k = 0; same && k < l.Count; k++) same = ResourceList[k].Key == (string)l[k][0] && ResourceList[k].Value.Equals((PPtr)l[k][1]);
                                Log.Line($"ENCODED CHECK resources: {l.Count}, {(same ? "the same" : "DIFFERENT")}");
                            }
                        }
                        else foreach (var e in Tree.List(o.Tree, "m_Container"))
                        {
                            // (path, PPtr) pairs; several objects may share a path.
                            if (e is List<object> pair && pair.Count == 2 && pair[0] is string p && pair[1] is PPtr ptr)
                            {
                                ResourceList.Add(new KeyValuePair<string, PPtr>(p, ptr));
                                if (!ResourcePaths.ContainsKey(p)) ResourcePaths[p] = ptr;
                            }
                        }
                        break;
                    case "PlayerSettings":
                        PlayerSettings = o.Tree;
                        break;
                    case "InputManager":
                        Inputs.LoadAxes(o.Tree);
                        break;
                    case "Physics2DSettings":
                        Physics.LoadSettings(o.Tree);
                        break;
                }
            }
            Log.Line($"AssetDb: {paths.Count} files, {BuildScenes.Length} build scenes, fixed step {Clock.FixedDeltaTime:0.######}, {ResourcePaths.Count} resource paths");
        }

        /// <summary>
        /// The staged folder's shortened file names (tools/stage_console.py): the console's hard drive (FATX) takes names
        /// of 42 characters at most, and Addressables bundles hold files named CAB-&lt;32 hex&gt;.sharedAssets (54 with
        /// .chob). objects/LONGNAME.TXT lists each shortened name and its own, tab-separated; the files are found by their
        /// own names, as the converted data names them.
        /// </summary>
        static readonly Dictionary<string, string> longNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static void ReadLongNames(string objects)
        {
            string fn = Path.Combine(objects, "LONGNAME.TXT");
            if (!System.IO.File.Exists(fn)) return;
            foreach (var line in Platform.ReadLines(fn))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string shortName = line.Substring(0, tab), own = line.Substring(tab + 1);
                longNames[shortName] = own;
                if (paths.TryGetValue(shortName, out var f)) { paths.Remove(shortName); paths[own] = f; }
            }
            Log.Line($"AssetDb: {longNames.Count} shortened file names");
        }

        /// <summary>
        /// A file's name as the stager writes it when the name is past FATX's 42 characters: its first 28 characters,
        /// "_" and the FNV-1a of the whole name (without the extension, as UTF-8), then the extension (stage_console.py
        /// shorten_objects / shorten_videos). Names that fit are as they are.
        /// </summary>
        public static string DriveName(string own, string ext)
        {
            if (own.Length + ext.Length <= 42) return own + ext;
            uint h = 0x811c9dc5;
            foreach (byte c in System.Text.Encoding.UTF8.GetBytes(own)) h = (h ^ c) * 0x01000193;
            return own.Substring(0, 28) + "_" + h.ToString("x8") + ext;
        }

        /// <summary>A converted file's own name from its name on the drive (without .chob).</summary>
        public static string OwnName(string fileName) => longNames.TryGetValue(fileName, out var own) ? own : fileName;

        /// <summary>
        /// The staged folder's index of its converted files (tools/stage_console.py: objects/FILES.TXT, one path under
        /// objects a line, "/" between folders, as the drive names them). The console's first run never got past
        /// listing objects at boot: 3,421 bundle folders on the USB drive, and the runtime's fd_readdir opens a folder
        /// again and skips what it has returned at every call. With the index, boot reads one file and a bundle's
        /// load lists nothing. Null without one (the PC player's converted data): the folders are listed.
        /// </summary>
        static Dictionary<string, List<string>> dirFiles;

        static string DirKey(string dir) => dir.Replace('\\', '/').TrimEnd('/');

        static bool ReadFileIndex(string objects)
        {
            string fn = Path.Combine(objects, "FILES.TXT");
            if (!System.IO.File.Exists(fn)) return false;
            var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var text in Platform.ReadLines(fn))
            {
                if (text.Length == 0) continue;
                // "path" or, packed (PackFiles), "path\tpack\toffset\tlength"
                string line = text;
                int tab = text.IndexOf('\t');
                if (tab > 0) line = text.Substring(0, tab);
                string full = DirKey(Path.Combine(objects, line));
                if (tab > 0)
                {
                    var f = text.Split('\t');
                    if (f.Length >= 4 && long.TryParse(f[2], out long at) && long.TryParse(f[3], out long len))
                        PackFiles.Add(full, PackFiles.PackOf(objects, f[1]), at, len);
                }
                int slash = full.LastIndexOf('/');
                string name = Path.GetFileNameWithoutExtension(full.Substring(slash + 1));
                paths[name] = full;
                string dir = full.Substring(0, slash);
                if (!index.TryGetValue(dir, out var list)) index[dir] = list = new List<string>();
                list.Add(name);
            }
            dirFiles = index;
            Log.Line($"AssetDb: {paths.Count} files in {index.Count} folders from FILES.TXT" + (PackFiles.Count > 0 ? $", {PackFiles.Count} of them packed" : ""));
            return true;
        }

        /// <summary>Whether the converted data has the folder (a bundle's): from the index when there is one.</summary>
        public static bool DirExists(string dir) => dirFiles != null ? dirFiles.ContainsKey(DirKey(dir)) : Directory.Exists(dir);

        /// <summary>The converted files in a folder (a bundle's), by their own names.</summary>
        public static List<string> FilesIn(string dir)
        {
            var list = new List<string>();
            if (dirFiles != null)
            {
                if (dirFiles.TryGetValue(DirKey(dir), out var names))
                    foreach (var n in names) list.Add(OwnName(n));
                return list;
            }
            foreach (var f in Directory.GetFiles(dir, "*.chob")) list.Add(OwnName(Path.GetFileNameWithoutExtension(f)));
            return list;
        }

        public static ChobFile File(string name)
        {
            string key = Normalize(name);
            if (files.TryGetValue(key, out var f)) return f;
            if (!paths.TryGetValue(key, out var path))
            {
                files[key] = null;
                Problem("missing converted file " + name);
                return null;
            }
            f = ChobFile.Load(path, key);
            // the file's own name (a staged copy's shortened one is the drive's only): textures, clips and videos are
            // keyed by it
            string rel = System.IO.Path.GetRelativePath(System.IO.Path.Combine(Root, "objects"), path).Replace('\\', '/');
            int cut = rel.LastIndexOf('/');
            f.Path = (cut >= 0 ? rel.Substring(0, cut + 1) : "") + key + ".chob";
            files[key] = f;
            return f;
        }

        /// <summary>An external reference as the converter stores it: "resources.assets", "archive:/CAB-x/CAB-x", ...</summary>
        public static string Normalize(string name)
        {
            name = name.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            return name;
        }

        public static ChobFile Target(ChobFile from, PPtr p)
        {
            if (p.FileId == 0) return from;
            if (p.FileId < 0 || p.FileId > from.Externals.Length) return null;
            return File(from.Externals[p.FileId - 1]);
        }

        public static ChobObject Lookup(ChobFile from, PPtr p)
        {
            if (p.IsNull) return null;
            var f = Target(from, p);
            if (f == null) return null;
            return f.Get(p.PathId);
        }

        public static void Problem(string what)
        {
            if (Problems.Contains(what)) return;
            Problems.Add(what);
            Log.Line("DATA " + what);
        }

        public static bool TryBuilt(ChobFile f, long pathId, out UObject o) => built.TryGetValue((f, pathId), out o);

        /// <summary>
        /// A bundle was unloaded: objects already loaded from it stay alive but
        /// are no longer its objects; loading from the bundle again makes new ones.
        /// </summary>
        public static void Forget(ChobFile f)
        {
            var keys = new List<(ChobFile, long)>();
            foreach (var k in built.Keys) if (k.Item1 == f) keys.Add(k);
            foreach (var k in keys) built.Remove(k);
        }
        public static void SetBuilt(ChobFile f, long pathId, UObject o) => built[(f, pathId)] = o;

        /// <summary>
        /// AssetUnload's pass: the converted files are held weakly through its collection, so a file no
        /// live object reaches any more (the scene just left, bundles the game unloaded whose assets all
        /// went) goes with its bytes, its objects' index and parsed trees in that same collection. Live
        /// assets and components reach theirs through their sources, sprites their atlases', loaded bundles
        /// and scenes being built theirs. The parsed-tree cache and the read blocks are let go first (they
        /// would hold every file). A file asked for again loads anew, as Unity loads a bundle or scene again.
        /// U360_KEEP_FILES=1 keeps every file as before.
        /// </summary>
        public static List<(string key, WeakReference file)> WeakenFiles()
        {
            var weak = new List<(string, WeakReference)>();
            if (keepFiles) return weak;
            ChobObject.DropTrees();
            ChobFile.DropBlocks();
            foreach (var kv in files) if (kv.Value != null) weak.Add((kv.Key, new WeakReference(kv.Value)));
            foreach (var w in weak) files.Remove(w.Item1);
            return weak;
        }

        /// <summary>After the collection: the files that stayed go back; the number that went.</summary>
        public static int RestoreFiles(List<(string key, WeakReference file)> weak)
        {
            int gone = 0;
            foreach (var (key, w) in weak)
            {
                if (w.Target is ChobFile f) files[key] = f;
                else gone++;
            }
            ChobFile.Reattach(files.Values);
            ChobObject.RecountAgain(files.Values);
            return gone;
        }

        static readonly bool keepFiles = Environment.GetEnvironmentVariable("U360_KEEP_FILES") == "1";

        /// <summary>AssetUnload's pass: the built entries of its candidates held weakly (taken out of the table).</summary>
        public static List<((ChobFile, long) key, WeakReference obj)> WeakenBuilt()
        {
            var aside = new List<((ChobFile, long), WeakReference)>();
            var dead = new List<(ChobFile, long)>();
            foreach (var kv in built)
            {
                var rec = Engine.Objects.Peek(kv.Value);
                // Destroyed (the record gone): Resolve builds it anew, so the entry only kept the object and
                // what it holds (prefabs' UI destroyed with their scene: their text meshes and glyphs, ~700
                // components a level, the heap after each unload 65 -> 100 MB over a route).
                if (rec == null) dead.Add(kv.Key);
                else if (rec.UnloadCandidate) aside.Add((kv.Key, new WeakReference(kv.Value)));
            }
            foreach (var k in dead) built.Remove(k);
            foreach (var e in aside) built.Remove(e.Item1);
            return aside;
        }

        /// <summary>The pass is over: the entries whose objects stayed go back.</summary>
        public static void RestoreBuilt(List<((ChobFile, long) key, WeakReference obj)> aside)
        {
            foreach (var e in aside)
                if (e.obj.Target is UObject o && Engine.Objects.Peek(o) is NObject rec && !rec.Destroyed && !built.ContainsKey(e.key)) built[e.key] = o;
        }

        /// <summary>The managed object for a PPtr (an asset is built on first use).</summary>
        public static UObject Resolve(ChobFile from, PPtr p, SceneBuild scene = null)
        {
            if (p.IsNull) return null;
            var f = Target(from, p);
            if (f == null) { Problem("unresolved external file " + p + " from " + from.Name); return null; }
            if (scene != null && f == scene.File && scene.Objects.TryGetValue(p.PathId, out var so)) return so;
            if (built.TryGetValue((f, p.PathId), out var o))
            {
                // A destroyed asset (an unloaded atlas, Resources.UnloadAsset) loads as a new object.
                if (!(Engine.Objects.Peek(o) is NObject rec) || !rec.Destroyed) return o;
                built.Remove((f, p.PathId));
            }
            if (!f.TryGet(p.PathId, out var co)) { Problem("missing object " + p.PathId + " in " + f.Name); return null; }
            return BuildAsset(co);
        }

        static UObject BuildAsset(ChobObject co)
        {
            switch (co.Type)
            {
                case "GameObject":
                    {
                        if (LazyPrefabs && SceneBuild.IsRoot(co)) return Shell(co);
                        var build = SceneBuild.Prefab(co);
                        return build.Objects.TryGetValue(co.PathId, out var go) ? go : null;
                    }
                case "MonoBehaviour":
                    {
                        var goPtr = co.Head("m_GameObject") is PPtr gp ? gp : default;
                        if (!goPtr.IsNull)
                        {
                            // A prefab component: build its hierarchy.
                            var goObj = Lookup(co.File, goPtr);
                            if (goObj != null) BuildWhole(goObj);
                            return built.TryGetValue((co.File, co.PathId), out var c) ? c : null;
                        }
                        var type = ScriptType(co);
                        if (type == null || !typeof(ScriptableObject).IsAssignableFrom(type))
                        {
                            Problem("asset MonoBehaviour without a ScriptableObject type: " + co.File.Name + " " + co.PathId + " " + type);
                            return null;
                        }
                        Loading++;
                        ScriptableObject so;
                        try { so = (ScriptableObject)Lifecycle.NewManaged(type); }
                        finally { Loading--; }
                        // The constructor registered it as a run-time object; it is an asset.
                        var rec = (NAsset)Objects.Of(so);
                        rec.Source = co; rec.Name = Tree.Str(co.Tree, "m_Name"); rec.Persistent = true;
                        built[(co.File, co.PathId)] = so;
                        FieldDecoder.Apply(so, co, null);
                        Icalls.ScriptableMessages(so);
                        return so;
                    }
                default:
                    {
                        if (IsComponentClass(co.Type))
                        {
                            var goObj = Lookup(co.File, co.Head("m_GameObject") is PPtr gp ? gp : default);
                            if (goObj != null) BuildWhole(goObj);
                            return built.TryGetValue((co.File, co.PathId), out var c) ? c : null;
                        }
                        var type = UnityType(co.Type);
                        if (type == null || !typeof(UObject).IsAssignableFrom(type) || type.IsAbstract)
                        {
                            Problem("no managed type for asset class " + co.Type);
                            return null;
                        }
                        var managed = Lifecycle.NewManaged(type);
                        // Named from its first bytes: its tree is parsed when its data is asked for (a mesh's vertices).
                        Objects.Register(managed, new NAsset { Source = co }, co.Head("m_Name") as string ?? "", persistent: true);
                        built[(co.File, co.PathId)] = managed;
                        Assets.OnBuilt?.Invoke(managed, co);
                        // Unity binds a sprite to its atlas when the sprite loads (or asks for a late-bound one).
                        if (managed is Sprite sprite) Atlases.Touch(sprite);
                        else if (managed is RuntimeAnimatorController rac && WarmAnimation) ControllerData.Built(rac);
                        // Its facts now, while its tree is parsed: read at its first play, the tree was often let
                        // go by then (the tree budget) and came back from the drive (60 of Forest Follies' 64
                        // reads in play with the warm-up).
                        else if (managed is AudioClip ac) Audio.ClipOf(ac);
                        // so is a material's state (read at its first draw: Forest Follies' first visit read four
                        // materials' trees from the drive in play)
                        else if (managed is Material mat) MaterialState.Of(mat);
                        return managed;
                    }
            }
        }

        /// <summary>
        /// Prefab assets built when first looked at (U360_LAZY_PREFABS=0: built whole when loaded, as before). A prefab root
        /// loaded as a GameObject (a field's reference, a bundle or Addressables load) is a shell first: its GameObject and
        /// Transform records, its name, layer, tag and active flag, no children or components. Whatever looks into it
        /// through the engine (GetComponent, transform, SetActive: Objects.Of / At) builds the hierarchy into the shell's
        /// own records, so the object stays the same one. Its first Instantiate builds the copy straight from the data
        /// (Clone.Instantiate, SceneBuild.Instance) and leaves the asset a shell; a second builds the asset and clones it.
        /// Game Biome Intro held 23,706 prefab GameObjects (54 MB of the heap census at frame 7400), its rooms and boss
        /// doors' 12,000 of them only ever instantiated, and the console's textures had 3-6 MB left (run 11's white screen).
        /// </summary>
        public static readonly bool LazyPrefabs = Environment.GetEnvironmentVariable("U360_LAZY_PREFABS") != "0";
        /// <summary>Shells made, built when looked at, and copies built straight from the data (the scene timing lines).</summary>
        public static int ShellsMade, ShellsBuilt, ShellCopies;
        static readonly string traceLazy = Environment.GetEnvironmentVariable("U360_TRACE_LAZY");

        static UObject Shell(ChobObject co)
        {
            var managed = (GameObject)Lifecycle.NewManaged(typeof(GameObject));
            var go = Lifecycle.CreateGameObject(managed, SharedStrings.Name(Tree.Str(co.Tree, "m_Name")), persistent: true);
            go.IsAsset = true;
            go.Scene = 0;
            go.Layer = (int)Tree.Int(co.Tree, "m_Layer");
            go.Tag = TagName(Tree.Int(co.Tree, "m_Tag"));
            go.ActiveSelf = Tree.Bool(co.Tree, "m_IsActive", true);
            go.LazySource = co;
            go.Lazy = true;
            built[(co.File, co.PathId)] = managed;
            ShellsMade++;
            return managed;
        }

        /// <summary>The prefab hierarchy holding a GameObject built whole (a lazy root's shell filled in).</summary>
        static void BuildWhole(ChobObject goObj)
        {
            var root = SceneBuild.RootOf(goObj);
            if (built.TryGetValue((root.File, root.PathId), out var o) && Engine.Objects.Peek(o) is NGameObject g && !g.Destroyed)
            {
                if (g.Lazy) Materialize(g);
                return;
            }
            SceneBuild.Prefab(goObj);
        }

        /// <summary>A lazy prefab asset looked at: its hierarchy built into the shell's records (Objects.Of / At).</summary>
        public static void Materialize(NObject r)
        {
            var g = (NGameObject)r;
            var src = g.LazySource;
            g.Lazy = false;
            g.LazySource = null;
            if (src == null || g.Destroyed) return;
            ShellsBuilt++;
            if (traceLazy != null && g.Name.Contains(traceLazy))
                Log.Line($"TRACE lazy prefab {g.Name} built at frame {Clock.FrameCount}\n{Environment.StackTrace}");
            SceneBuild.Prefab(src, g);
        }

        static readonly Dictionary<string, Type> unityTypes = new Dictionary<string, Type>();

        // Editor-side class names of assets whose player type has another name.
        static readonly Dictionary<string, string> playerClass = new Dictionary<string, string>
        {
            ["AudioMixerController"] = "AudioMixer",
            ["AudioMixerGroupController"] = "AudioMixerGroup",
            ["AudioMixerSnapshotController"] = "AudioMixerSnapshot",
            ["AnimatorController"] = "RuntimeAnimatorController",
        };

        static bool modulesLoaded;
        static readonly string[] classNamespaces = { "UnityEngine.", "UnityEngine.Audio.", "UnityEngine.U2D.", "UnityEngine.Video.", "UnityEngine.Rendering.",
                                                     "UnityEngine.AI.", "UnityEngine.Animations.", "UnityEngine.Tilemaps.", "UnityEngine.Playables.", "UnityEngine.VFX." };

        public static Type UnityType(string className)
        {
            if (unityTypes.TryGetValue(className, out var t)) return t;
            if (playerClass.TryGetValue(className, out var pc)) { t = UnityType(pc); unityTypes[className] = t; return t; }
            if (!modulesLoaded)
            {
                // modules nothing has touched yet aren't in the domain (JIT): load the ones scenes use
                modulesLoaded = true;
                foreach (var m in new[] { "UnityEngine.VideoModule", "UnityEngine.AIModule", "UnityEngine.ParticleSystemModule", "UnityEngine.PhysicsModule",
                                          "UnityEngine.AudioModule", "UnityEngine.AnimationModule", "UnityEngine.UIModule", "UnityEngine.TextRenderingModule",
                                          "UnityEngine.DirectorModule", "UnityEngine.TerrainModule", "UnityEngine.SpriteMaskModule", "UnityEngine.SpriteShapeModule",
                                          "UnityEngine.TilemapModule", "UnityEngine.Physics2DModule", "UnityEngine.VFXModule" })
                    try { System.Reflection.Assembly.Load(m); } catch (Exception) { }
            }
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (!asm.GetName().Name.StartsWith("UnityEngine")) continue;
                foreach (var ns in classNamespaces)
                {
                    t = asm.GetType(ns + className, false);
                    if (t != null) break;
                }
                if (t != null) break;
            }
            unityTypes[className] = t;
            return t;
        }

        static readonly HashSet<string> nonComponents = new HashSet<string> { "GameObject", "MonoBehaviour" };

        public static bool IsComponentClass(string className)
        {
            if (nonComponents.Contains(className)) return false;
            var t = UnityType(className);
            return t != null && typeof(Component).IsAssignableFrom(t);
        }


        /// <summary>
        /// The player's table of the game's script classes, by assembly and full name (null: not in it). The runtime finds
        /// a class by reading its namespace's definitions one after another: the game's thousands have no namespace, and
        /// that search was 7% of the intro's load.
        /// </summary>
        public static Func<string, string, Type> ClassTable;
        static readonly bool verifyTypes = Environment.GetEnvironmentVariable("U360_TYPES_VERIFY") == "1";
        static readonly Dictionary<(string, string), Type> classes = new Dictionary<(string, string), Type>();

        /// <summary>The managed class of a MonoBehaviour object, from its MonoScript.</summary>
        public static Type ScriptType(ChobObject mb)
        {
            var sp = mb.Head("m_Script") is PPtr hp ? hp : default;
            var script = Lookup(mb.File, sp);
            if (script == null) { Problem("MonoBehaviour without a MonoScript: " + mb.File.Name + " " + mb.PathId); return null; }
            var known = script.File.ScriptTypes ??= new Dictionary<long, Type>();   // (with the file: a table of files kept each one for good)
            if (known.TryGetValue(script.PathId, out var t)) return t;
            string asmName = Tree.Str(script.Tree, "m_AssemblyName");
            if (asmName.EndsWith(".dll")) asmName = asmName.Substring(0, asmName.Length - 4);
            string ns = Tree.Str(script.Tree, "m_Namespace"), cls = Tree.Str(script.Tree, "m_ClassName");
            string full = ns.Length > 0 ? ns + "." + cls : cls;
            // (every bundle has MonoScripts of its own for the same classes; the runtime's search by name is the slow part)
            if (!classes.TryGetValue((asmName, full), out t))
            {
                t = ClassTable?.Invoke(asmName, full);
                if (t == null || verifyTypes)
                {
                    var table = t;
                    try { t = Assembly.Load(asmName).GetType(full, false); }
                    catch (Exception) { t = null; }
                    if (verifyTypes) Log.Line($"TYPES verify {asmName} {full}: " + (table == null ? "not in the table" : table == t ? "the same" : "DIFFERENT"));
                }
                classes[(asmName, full)] = t;
            }
            if (t == null) Problem("script class not found: " + asmName + " " + full);
            known[script.PathId] = t;
            return t;
        }

        public static string TagName(long id) => Tags.TryGetValue((int)id, out var s) ? s : "Untagged";
    }

    public static class Assets
    {
        /// <summary>Engine modules fill in their state for a newly built asset (sprites, clips, ...).</summary>
        public static Action<UObject, ChobObject> OnBuilt;
    }

    /// <summary>
    /// Builds the GameObjects of one serialized file: a scene (live, activated)
    /// or a prefab hierarchy (an asset: never awake, never updated).
    /// </summary>
    public sealed class SceneBuild
    {
        public ChobFile File;
        public bool IsAsset;
        public int SceneHandle;
        public readonly Dictionary<long, UObject> Objects = new Dictionary<long, UObject>();
        public readonly List<NGameObject> GameObjects = new List<NGameObject>();
        public readonly List<(NComponent rec, ChobObject src)> Components = new List<(NComponent, ChobObject)>();

        public static SceneBuild Scene(ChobFile f, int sceneHandle)
        {
            var b = new SceneBuild { File = f, SceneHandle = sceneHandle };
            ChobObject.BatchBegin();
            try
            {
                var gos = f.OfType("GameObject").ToList();
                ChobObject.Prefetch(gos);
                ChobObject.Prefetch(ComponentsOf(gos));
                b.Create(gos);
                b.Finish();
            }
            finally { ChobObject.BatchEnd(); }
            return b;
        }

        /// <summary>The prefab hierarchy containing a GameObject asset.</summary>
        public static SceneBuild Prefab(ChobObject goObj, NGameObject shell = null)
        {
            ChobObject.BatchBegin();
            try
            {
                var root = RootOf(goObj);
                var b = new SceneBuild { File = goObj.File, IsAsset = true, shell = shell, shellPathId = root.PathId };
                b.Create(Hierarchy(root));
                b.Finish();
                return b;
            }
            finally { ChobObject.BatchEnd(); }
        }

        /// <summary>The components of the GameObjects (their records), for ChobObject.Prefetch.</summary>
        internal static List<ChobObject> ComponentsOf(List<ChobObject> gos)
        {
            var list = new List<ChobObject>();
            foreach (var g in gos)
                foreach (var c in Tree.List(g.Tree, "m_Component"))
                    if (AssetDb.Lookup(g.File, Tree.Ptr(c, "component")) is ChobObject co) list.Add(co);
            return list;
        }

        /// <summary>
        /// The hierarchy under root read ahead a level at a time, each level's GameObjects, then their components, then
        /// their children's Transforms in file order (ChobObject.Prefetch), so the walk and the build after it parse
        /// from memory.
        /// </summary>
        static void Warm(ChobObject root)
        {
            var f = root.File;
            var level = new List<ChobObject> { root };
            var childTransforms = new List<ChobObject>();
            for (int depth = 0; level.Count > 0 && depth < 256; depth++)
            {
                ChobObject.Prefetch(level);
                var comps = ComponentsOf(level);
                ChobObject.Prefetch(comps);
                childTransforms.Clear();
                foreach (var co in comps)
                    if (co.Type == "Transform" || co.Type == "RectTransform")
                        foreach (var c in Tree.List(co.Tree, "m_Children"))
                            if (c is PPtr cp && AssetDb.Lookup(f, cp) is ChobObject ct) childTransforms.Add(ct);
                ChobObject.Prefetch(childTransforms);
                var next = new List<ChobObject>();
                foreach (var ct in childTransforms)
                    if (AssetDb.Lookup(f, Tree.Ptr(ct.Tree, "m_GameObject")) is ChobObject cg) next.Add(cg);
                level = next;
            }
        }

        /// <summary>
        /// A copy of a prefab built straight from its data (Clone.Instantiate of a lazy prefab asset): run-time objects
        /// as Instantiate makes them (not persistent, not the file's built objects, no scene root: the caller places it).
        /// </summary>
        public static SceneBuild Instance(ChobObject root)
        {
            ChobObject.BatchBegin();
            try
            {
                var b = new SceneBuild { File = root.File, IsCopy = true, SceneHandle = Scenes.ActiveHandle };
                b.Create(Hierarchy(root));
                b.Finish();
                b.Root = b.Objects.TryGetValue(root.PathId, out var r) ? Engine.Objects.Peek(r) as NGameObject : null;
                return b;
            }
            finally { ChobObject.BatchEnd(); }
        }

        /// <summary>A copy built from the data (Instance): no persistent records, nothing registered as the file's.</summary>
        public bool IsCopy;
        public NGameObject Root;
        NGameObject shell;
        long shellPathId;

        /// <summary>A GameObject with no parent (a prefab's root).</summary>
        public static bool IsRoot(ChobObject go)
        {
            var tr = TransformOf(go);
            return tr == null || Tree.Ptr(tr.Tree, "m_Father").IsNull;
        }

        public static ChobObject RootOf(ChobObject goObj)
        {
            var f = goObj.File;
            var root = goObj;
            for (int guard = 0; guard < 256; guard++)
            {
                var tr = TransformOf(root);
                var father = tr == null ? null : AssetDb.Lookup(f, Tree.Ptr(tr.Tree, "m_Father"));
                if (father == null) break;
                var parentGo = AssetDb.Lookup(f, Tree.Ptr(father.Tree, "m_GameObject"));
                if (parentGo == null) break;
                root = parentGo;
            }
            return root;
        }

        static List<ChobObject> Hierarchy(ChobObject root)
        {
            var f = root.File;
            Warm(root);
            var list = new List<ChobObject>();
            void Collect(ChobObject g)
            {
                list.Add(g);
                var tr = TransformOf(g);
                if (tr == null) return;
                foreach (var c in Tree.List(tr.Tree, "m_Children"))
                    if (c is PPtr cp && AssetDb.Lookup(f, cp) is ChobObject ct && AssetDb.Lookup(f, Tree.Ptr(ct.Tree, "m_GameObject")) is ChobObject cg)
                        Collect(cg);
            }
            Collect(root);
            return list;
        }

        static ChobObject TransformOf(ChobObject go)
        {
            foreach (var c in Tree.List(go.Tree, "m_Component"))
            {
                var p = Tree.Ptr(c, "component");
                var co = AssetDb.Lookup(go.File, p);
                if (co != null && (co.Type == "Transform" || co.Type == "RectTransform")) return co;
            }
            return null;
        }

        /// <summary>
        /// A scene built a slice a frame (SceneLoader.SliceMs): its GameObjects are Building,
        /// inactive to everything (drawing, physics, finds) until Activate.
        /// </summary>
        public bool Building;

        void Create(List<ChobObject> gameObjects)
        {
            foreach (var g in gameObjects) CreateOne(g);
        }

        /// <summary>One GameObject of the file and its components (fields come in Finish).</summary>
        internal void CreateOne(ChobObject g)
        {
            {
                GameObject managed;
                NGameObject go;
                if (shell != null && g.PathId == shellPathId)
                {
                    // a lazy prefab's root: its shell's records (the object the game holds) get the hierarchy
                    go = shell;
                    managed = (GameObject)shell.Managed;
                    shell = null;
                }
                else
                {
                    managed = (GameObject)Lifecycle.NewManaged(typeof(GameObject));
                    go = Lifecycle.CreateGameObject(managed, SharedStrings.Name(Tree.Str(g.Tree, "m_Name")), persistent: !IsCopy);
                }
                go.IsAsset = IsAsset;
                go.Building = Building;
                go.Scene = IsAsset ? 0 : SceneHandle;
                go.Layer = (int)Tree.Int(g.Tree, "m_Layer");
                go.Tag = AssetDb.TagName(Tree.Int(g.Tree, "m_Tag"));
                go.ActiveSelf = Tree.Bool(g.Tree, "m_IsActive", true);
                Objects[g.PathId] = managed;
                if (!IsCopy) AssetDb.SetBuilt(File, g.PathId, managed);
                GameObjects.Add(go);
                bool firstTransform = true;
                foreach (var c in Tree.List(g.Tree, "m_Component"))
                {
                    var co = AssetDb.Lookup(File, Tree.Ptr(c, "component"));
                    if (co == null) continue;
                    if ((co.Type == "Transform" || co.Type == "RectTransform") && firstTransform)
                    {
                        firstTransform = false;
                        // CreateGameObject made a plain Transform; a RectTransform replaces it.
                        if (co.Type == "RectTransform" && !(go.Transform is NRectTransform)) ReplaceTransform(go, typeof(RectTransform), !IsCopy);
                        Objects[co.PathId] = go.Transform.Managed;
                        if (!IsCopy) AssetDb.SetBuilt(File, co.PathId, go.Transform.Managed);
                        Components.Add((go.Transform, co));
                        continue;
                    }
                    var rec = CreateComponent(go, co);
                    if (rec == null) continue;
                    Objects[co.PathId] = rec.Managed;
                    if (!IsCopy) AssetDb.SetBuilt(File, co.PathId, rec.Managed);
                    Components.Add((rec, co));
                }
            }
        }

        static void ReplaceTransform(NGameObject go, Type t, bool persistent)
        {
            var old = go.Transform;
            var managed = (Transform)Lifecycle.NewManaged(t);
            var rec = Engine.Objects.Register(managed, t == typeof(RectTransform) ? new NRectTransform() : new NTransform(), go.Name, persistent: persistent);
            rec.GameObject = go;
            go.Components[go.Components.IndexOf(old)] = rec;
            go.Transform = rec;
            Engine.Objects.Release(old);
        }

        NComponent CreateComponent(NGameObject go, ChobObject co)
        {
            if (co.Type == "MonoBehaviour")
            {
                var type = AssetDb.ScriptType(co);
                if (type == null || !typeof(MonoBehaviour).IsAssignableFrom(type))
                {
                    AssetDb.Problem("missing script on " + go.Name + " (" + File.Name + " " + co.PathId + ")");
                    return null;
                }
                var mb = (MonoBehaviour)Lifecycle.NewManaged(type);
                var b = Behaviours.Attach(mb, go);
                b.Persistent = !IsCopy;
                b.Enabled = co.Head("m_Enabled") switch { bool hb => hb, long hl => hl != 0, _ => true };
                return b;
            }
            var t = AssetDb.UnityType(co.Type);
            if (t == null || !typeof(Component).IsAssignableFrom(t) || t.IsAbstract)
            {
                AssetDb.Problem("no managed component type " + co.Type);
                return null;
            }
            var managed = (Component)Lifecycle.NewManaged(t);
            var rec = Engine.Objects.Register(managed, Builtins.Create(t), go.Name, persistent: !IsCopy);
            rec.GameObject = go;
            rec.Enabled = Enabled(co);
            rec.Data = co;
            go.Components.Add(rec);
            go.ComponentsVersion++;
            return rec;
        }

        // Whether a class serializes m_Enabled, from its first object parsed (Behaviours, Renderers and Colliders do;
        // a ParticleSystem doesn't): the room's 1,471 particle systems (27 MB, nothing the engine draws yet) were
        // parsed whole for a field they don't have.
        static readonly Dictionary<string, bool> hasEnabled = new Dictionary<string, bool>();

        static bool Enabled(ChobObject co)
        {
            if (hasEnabled.TryGetValue(co.Type, out bool has))
            {
                if (!has) return true;
                return co.Head("m_Enabled") switch { bool hb => hb, long hl => hl != 0, _ => true };
            }
            var t = co.Tree;
            if (t == null) return true;
            bool found = Tree.TryGet(t, "m_Enabled", out var v);
            hasEnabled[co.Type] = found;
            return !found ? true : v switch { bool b => b, long l => l != 0, _ => true };
        }

        void Finish()
        {
            FinishHierarchy();
            for (int i = 0; i < Components.Count; i++) ApplyFields(i);
        }

        /// <summary>The transforms' places and parents, the scene's roots, RectTransforms' anchors.</summary>
        internal void FinishHierarchy()
        {
            // Hierarchy. A RectTransform's layout fields are read in the same pass, from the same parse (a pass of
            // their own read the room's 551 again: the tree budget had let them go).
            var rects = new List<NRectTransform>();
            foreach (var (rec, co) in Components)
            {
                if (!(rec is NTransform t)) continue;
                t.LocalPosition = Tree.Vec3(co.Tree, "m_LocalPosition");
                t.LocalRotation = Tree.Quat(co.Tree, "m_LocalRotation");
                t.LocalScale = Tree.Vec3(co.Tree, "m_LocalScale");
                t.Data = co;
                foreach (var c in Tree.List(co.Tree, "m_Children"))
                    if (c is PPtr cp && Resolve(cp) is Transform ct && Engine.Objects.Tr(ct) is NTransform child)
                    {
                        child.Parent = t;
                        t.Children.Add(child);
                    }
                if (t is NRectTransform rt0) { rt0.Load(co, this); rects.Add(rt0); }
            }
            foreach (var go in GameObjects)
                if (go.Transform.Parent == null && !IsAsset && !IsCopy) Scenes.AddRoot(go);
            // RectTransforms: localPosition follows the saved anchoredPosition, parents first.
            int Depth(NTransform t) { int d = 0; for (var p = t.Parent; p != null; p = p.Parent) d++; return d; }
            rects.Sort((x, y) => Depth(x).CompareTo(Depth(y)));
            foreach (var rt in rects) rt.AnchoredPosition = rt.SerializedAnchored;
        }

        /// <summary>Component i's fields: scripts by Unity's rules, built-ins by their modules.</summary>
        internal void ApplyFields(int i)
        {
            var (rec, co) = Components[i];
            if (rec is NBehaviour) FieldDecoder.Apply(rec.Managed, co, this);
            else if (!(rec is NRectTransform)) Builtins.OnLoaded(rec, co, this);   // RectTransforms: FinishHierarchy's
        }

        public UObject Resolve(PPtr p) => AssetDb.Resolve(File, p, this);

        /// <summary>Unity's scene activation: Awake + OnEnable for every active object.</summary>
        public void Activate()
        {
            foreach (var go in GameObjects) go.Building = false;
            // one batch: Awake in script execution order across the scene's roots
            var roots = new List<NTransform>();
            foreach (var go in GameObjects)
                if (go.Transform.Parent == null && go.ActiveInHierarchy) roots.Add(go.Transform);
            Lifecycle.ActivateTreesNew(roots);
        }
    }
}
