using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>
    /// Asset bundles from GameData/objects/bundles/&lt;bundle&gt;/*.chob. The
    /// game asks for StreamingAssets/AssetBundles/&lt;name&gt;; the bundle's
    /// AssetBundle object lists its assets (m_Container) as in Unity.
    /// </summary>
    public static class Bundles
    {
        public sealed class NBundle : NObject
        {
            public string BundleName;
            public ChobFile Main;
            public ChobObject Manifest;   // the AssetBundle object
            public readonly List<(string path, PPtr asset)> Container = new List<(string, PPtr)>();
            /// <summary>A scene bundle's scenes (m_SceneHashes): each scene's path and the key of its file in the bundle.</summary>
            public bool SceneBundle;
            public readonly List<(string path, string file)> Scenes = new List<(string, string)>();
        }

        static readonly Dictionary<string, NBundle> loaded = new Dictionary<string, NBundle>(StringComparer.OrdinalIgnoreCase);
        // A request's result lives as long as the request: held by id they kept every asset ever loaded
        // asynchronously (atlases, music) alive for good.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetBundleCreateRequest, NBundle> createRequests = new System.Runtime.CompilerServices.ConditionalWeakTable<AssetBundleCreateRequest, NBundle>();
        // A request's assets: held until the result is first read, then weakly (Unity's request holds no asset alive). Held
        // strongly for good, each finished request Addressables kept (its operation cache) kept its prefab through every
        // unload pass: the main menu's Credits, Roadmap, Achievements and Comic menus the game let go (round 7).
        sealed class Held { public UObject[] Strong; public WeakReference[] Weak; }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssetBundleRequest, Held> assetRequests = new System.Runtime.CompilerServices.ConditionalWeakTable<AssetBundleRequest, Held>();

        public static AssetBundle Load(string path)
        {
            string name = Path.GetFileName((path ?? "").Replace('\\', '/'));
            if (loaded.TryGetValue(name, out var b) && !b.Destroyed)
            {
                Log.Line("The AssetBundle '" + name + "' can't be loaded because another AssetBundle with the same files is already loaded.");
                return null;
            }
            string dir = Path.Combine(AssetDb.Root, "objects", "bundles", name);
            if (!AssetDb.DirExists(dir)) { AssetDb.Problem("bundle not converted: " + name); return null; }
            ChobFile main = null; ChobObject manifest = null;
            foreach (var f in AssetDb.FilesIn(dir))
            {
                var cf = AssetDb.File(f);
                if (cf == null) continue;
                var ab = cf.OfType("AssetBundle").FirstOrDefault();
                if (ab != null) { main = cf; manifest = ab; }
            }
            if (manifest == null) { AssetDb.Problem("bundle without an AssetBundle object: " + name); return null; }
            var managed = (AssetBundle)Lifecycle.NewManaged(typeof(AssetBundle));
            var rec = new NBundle { BundleName = name, Main = main, Manifest = manifest };
            string own = ReadManifest(manifest, rec);
            bool direct = own != null;
            if (!direct || ChobObject.CheckEncoded)
            {
                var got = direct ? rec.Container.ToArray() : null;
                string ownWas = own; bool sceneWas = rec.SceneBundle;
                rec.Container.Clear();
                own = Tree.Str(manifest.Tree, "m_Name");
                foreach (var e in Tree.List(manifest.Tree, "m_Container"))
                    if (e is List<object> pair && pair.Count == 2 && pair[0] is string p)
                        rec.Container.Add((SharedStrings.Get(p), Tree.Ptr(pair[1], "asset")));
                rec.SceneBundle = Tree.Bool(manifest.Tree, "m_IsStreamedSceneAssetBundle");
                if (direct && (own != ownWas || sceneWas != rec.SceneBundle || !rec.Container.AsEnumerable().SequenceEqual(got))) Log.Line("ENCODED CHECK bundle differs: " + name);
            }
            Objects.Register(managed, rec, own, persistent: true);
            if (rec.SceneBundle)
            {
                // m_SceneHashes: scene path -> the scene's own file in the bundle (Addressables' builds: CAB-<hash>, its
                // objects' shared assets beside it as CAB-<hash>.sharedAssets)
                var files = AssetDb.FilesIn(dir);
                foreach (var e in Tree.List(manifest.Tree, "m_SceneHashes"))
                    if (e is List<object> pair && pair.Count == 2 && pair[0] is string sp)
                    {
                        string key = AssetDb.Normalize(pair[1] as string ?? "");
                        if (!files.Contains(key)) key = files.FirstOrDefault(f => !f.EndsWith(".sharedAssets", StringComparison.Ordinal));
                        if (key == null) { AssetDb.Problem("scene bundle " + name + ": no file for " + sp); continue; }
                        rec.Scenes.Add((sp, key));
                    }
            }
            loaded[name] = rec;
            return managed;
        }

        /// <summary>
        /// The manifest's name, assets and scene flag read in place (its name; null: it has a tree, read that): most of it is
        /// the preload table, which nothing here uses, and the trees of the title's 127 were ~50 MB of garbage in the boot.
        /// </summary>
        static string ReadManifest(ChobObject manifest, NBundle rec)
        {
            if (!manifest.Encoded(out var c, once: true)) return null;
            string own = "";
            for (int n = c.Map(); n > 0; n--)
                switch (c.Key())
                {
                    case "m_Name": own = c.Str() ?? ""; break;
                    case "m_IsStreamedSceneAssetBundle": rec.SceneBundle = c.Int() != 0; break;
                    case "m_Container":
                        for (int k = c.List(); k > 0; k--)
                        {
                            int two = c.List();
                            if (two != 2) { for (; two > 0; two--) c.Skip(); continue; }
                            string p = c.Str();
                            PPtr asset = default;
                            for (int q = c.Map(); q > 0; q--)
                                if (c.Key() == "asset") asset = c.Ptr(); else c.Skip();
                            if (p != null) rec.Container.Add((SharedStrings.Get(p), asset));
                        }
                        break;
                    default: c.Skip(); break;
                }
            return own;
        }

        /// <summary>A scene of a loaded scene bundle, by its path or name (as SceneManager finds bundle scenes).</summary>
        public static SceneLoader.SceneRef Scene(string nameOrPath)
        {
            if (string.IsNullOrEmpty(nameOrPath)) return null;
            foreach (var b in loaded.Values)
            {
                if (b.Destroyed) continue;
                foreach (var (p, f) in b.Scenes)
                    if (string.Equals(p, nameOrPath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Path.GetFileNameWithoutExtension(p), nameOrPath, StringComparison.OrdinalIgnoreCase))
                        return new SceneLoader.SceneRef { BuildIndex = -1, Path = p, FileKey = f };
            }
            return null;
        }

        static NBundle Of(AssetBundle b) => Objects.Of(b) as NBundle;

        static bool NameMatches(string containerPath, string name)
        {
            if (string.Equals(containerPath, name, StringComparison.OrdinalIgnoreCase)) return true;
            string file = Path.GetFileName(containerPath);
            return string.Equals(file, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase);
        }

        static UObject As(UObject o, Type t)
        {
            if (o == null || t == null || t.IsInstanceOfType(o)) return o;
            if (o is GameObject go && typeof(Component).IsAssignableFrom(t)) return Find.Component(Objects.GO(go), t);
            return null;
        }

        public static UObject LoadAsset(AssetBundle bundle, string name, Type type)
        {
            var b = Of(bundle);
            if (b == null || name == null) return null;
            foreach (var (p, ptr) in b.Container)
                if (NameMatches(p, name))
                {
                    var o = As(AssetDb.Resolve(b.Main, ptr), type);
                    if (o != null) return o;
                }
            return null;
        }

        public static UObject[] LoadWithSubAssets(AssetBundle bundle, string name, Type type)
        {
            var b = Of(bundle);
            var r = new List<UObject>();
            if (b != null)
                foreach (var (p, ptr) in b.Container)
                {
                    if (!NameMatches(p, name)) continue;
                    var o = As(AssetDb.Resolve(b.Main, ptr), type);
                    if (o != null && !r.Contains(o)) r.Add(o);
                }
            var arr = (UObject[])Array.CreateInstance(type ?? typeof(UObject), r.Count);
            for (int i = 0; i < r.Count; i++) arr[i] = r[i];
            return arr;
        }

        public static UObject[] LoadAll(AssetBundle bundle, Type type)
        {
            var b = Of(bundle);
            var r = new List<UObject>();
            if (b != null)
                foreach (var (p, ptr) in b.Container)
                {
                    var o = As(AssetDb.Resolve(b.Main, ptr), type);
                    if (o != null && !r.Contains(o)) r.Add(o);
                }
            var arr = (UObject[])Array.CreateInstance(type ?? typeof(UObject), r.Count);
            for (int i = 0; i < r.Count; i++) arr[i] = r[i];
            return arr;
        }

        public static void Unload(AssetBundle bundle, bool all)
        {
            var b = Of(bundle);
            if (b == null) return;
            loaded.Remove(b.BundleName);
            // Loaded assets stay alive unless all = true (then they are destroyed);
            // either way the next load of this bundle makes new objects.
            string dir = Path.Combine(AssetDb.Root, "objects", "bundles", b.BundleName);
            if (AssetDb.DirExists(dir))
                foreach (var fname in AssetDb.FilesIn(dir))
                {
                    var cf = AssetDb.File(fname);
                    if (cf == null) continue;
                    if (all)
                        foreach (var id in cf.PathIds())
                            if (AssetDb.TryBuilt(cf, id, out var obj) && Objects.Peek(obj) is NObject rec && !rec.Destroyed && !(rec is NComponent) && !(rec is NGameObject))
                                Lifecycle.DestroyNow(rec);
                    AssetDb.Forget(cf);
                }
            Objects.Release(b);
        }

        public static AssetBundleCreateRequest CreateRequest(AssetBundle bundle)
        {
            var req = new AssetBundleCreateRequest();
            var op = Scenes.NewOperation(new Scenes.Operation { Done = true, Progress = 1 });
            req.m_Ptr = op.m_Ptr;
            createRequests.AddOrUpdate(req, Of(bundle));
            return req;
        }

        public static AssetBundleRequest AssetRequest(UObject[] assets)
        {
            var req = new AssetBundleRequest();
            var op = Scenes.NewOperation(new Scenes.Operation { Done = true, Progress = 1 });
            req.m_Ptr = op.m_Ptr;
            assetRequests.AddOrUpdate(req, new Held { Strong = assets });
            return req;
        }

        public static AssetBundle RequestBundle(AssetBundleCreateRequest r) =>
            r != null && createRequests.TryGetValue(r, out var b) && b != null && !b.Destroyed ? (AssetBundle)b.Managed : null;
        public static UObject[] RequestAssets(AssetBundleRequest r)
        {
            if (r == null || !assetRequests.TryGetValue(r, out var h)) return new UObject[0];
            if (h.Strong != null)
            {
                var a = h.Strong;
                h.Weak = new WeakReference[a.Length];
                for (int i = 0; i < a.Length; i++) h.Weak[i] = a[i] == null ? null : new WeakReference(a[i]);
                h.Strong = null;
                return a;
            }
            var o = new UObject[h.Weak.Length];
            for (int i = 0; i < o.Length; i++) o[i] = h.Weak[i]?.Target as UObject;
            return o;
        }
        public static IEnumerable<NBundle> All => loaded.Values;
    }

    public static partial class Icalls
    {
        // A bundle's m_Container has one entry per asset object, sub-assets
        // under their main asset's path; an empty name (LoadAllAssets) means
        // every entry.
        public static void UnityEngine_AssetBundle__UnloadAllAssetBundles(bool unloadAllObjects) { foreach (var b in Bundles.All.ToArray()) Bundles.Unload((AssetBundle)b.Managed, unloadAllObjects); }

        public static int UnityEngine_QualitySettings__GetQualityLevel() => 0;
        public static void UnityEngine_QualitySettings__SetQualityLevel(int index, bool applyExpensiveChanges) { }
        public static string[] UnityEngine_QualitySettings__get_names() => new[] { "Default" };
        // the game's graphics presets set these; the shadows are the renderer's own (Scene3D.GatherCasters), whatever the preset
        public static ShadowQuality UnityEngine_QualitySettings__get_shadows() => Scene3D.Shadows ? ShadowQuality.All : ShadowQuality.Disable;
        public static void UnityEngine_QualitySettings__set_shadows(ShadowQuality value) { }
        static ShadowResolution shadowResolution = ShadowResolution.Medium; static float shadowDistance = 50f; static int pixelLights = 4;
        public static ShadowResolution UnityEngine_QualitySettings__get_shadowResolution() => shadowResolution;
        public static void UnityEngine_QualitySettings__set_shadowResolution(ShadowResolution value) => shadowResolution = value;
        public static float UnityEngine_QualitySettings__get_shadowDistance() => shadowDistance;
        public static void UnityEngine_QualitySettings__set_shadowDistance(float value) => shadowDistance = value;
        public static int UnityEngine_QualitySettings__get_pixelLightCount() => pixelLights;
        public static void UnityEngine_QualitySettings__set_pixelLightCount(int value) => pixelLights = value;
        public static int UnityEngine_QualitySettings__get_antiAliasing() => 0;
        public static int UnityEngine_QualitySettings__get_maxQueuedFrames() => 1;
        public static ColorSpace UnityEngine_QualitySettings__get_activeColorSpace() => ColorSpace.Gamma;
        public static ColorSpace UnityEngine_QualitySettings__get_desiredColorSpace() => ColorSpace.Gamma;
    }
}
