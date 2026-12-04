using System;
using System.Linq;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    // Unity 2022.3's AssetBundle engine methods onto Bundles (converted bundles in GameData/objects/bundles/<file name>/):
    // what Addressables' AssetBundleProvider and BundledAssetProvider call. Loads finish at once; their requests are
    // operations like any other (Scenes.NewOperation), their completed events raised as 2022's native code does (Op22).
    public static unsafe partial class Icalls
    {
        public static AssetBundle UnityEngine_AssetBundle__LoadFromFile_Internal(string path, uint crc, ulong offset) => Bundles.Load(path);
        public static AssetBundleCreateRequest UnityEngine_AssetBundle__LoadFromFileAsync_Internal(string path, uint crc, ulong offset)
            => Op22(Bundles.CreateRequest(Bundles.Load(path)));
        public static AssetBundle UnityEngine_AssetBundleCreateRequest__get_assetBundle(AssetBundleCreateRequest self) => Bundles.RequestBundle(self);
        public static void UnityEngine_AssetBundleCreateRequest__SetEnableCompatibilityChecks(AssetBundleCreateRequest self, bool set) { }

        public static UObject UnityEngine_AssetBundle__LoadAsset_Internal(AssetBundle self, string name, Type type) => Bundles.LoadAsset(self, name, type);
        public static AssetBundleRequest UnityEngine_AssetBundle__LoadAssetAsync_Internal(AssetBundle self, string name, Type type)
        {
            var o = Bundles.LoadAsset(self, name, type);
            return Op22(Bundles.AssetRequest(o == null ? new UObject[0] : new[] { o }));
        }
        // A bundle's m_Container has one entry per asset object, sub-assets under their main asset's path; an empty name
        // (LoadAllAssets) means every entry.
        public static UObject[] UnityEngine_AssetBundle__LoadAssetWithSubAssets_Internal(AssetBundle self, string name, Type type)
            => string.IsNullOrEmpty(name) ? Bundles.LoadAll(self, type) : Bundles.LoadWithSubAssets(self, name, type);
        public static AssetBundleRequest UnityEngine_AssetBundle__LoadAssetWithSubAssetsAsync_Internal(AssetBundle self, string name, Type type)
            => Op22(Bundles.AssetRequest(UnityEngine_AssetBundle__LoadAssetWithSubAssets_Internal(self, name, type)));
        public static UObject UnityEngine_AssetBundleRequest__GetResult(AssetBundleRequest self) { var a = Bundles.RequestAssets(self); return a.Length > 0 ? a[0] : null; }
        public static UObject[] UnityEngine_AssetBundleRequest__get_allAssets(AssetBundleRequest self) => Bundles.RequestAssets(self);

        public static void UnityEngine_AssetBundle__Unload(AssetBundle self, bool unloadAllLoadedObjects) => Bundles.Unload(self, unloadAllLoadedObjects);
        public static AssetBundleUnloadOperation UnityEngine_AssetBundle__UnloadAsync(AssetBundle self, bool unloadAllLoadedObjects)
        {
            Bundles.Unload(self, unloadAllLoadedObjects);
            var op = new AssetBundleUnloadOperation();
            op.m_Ptr = Scenes.NewOperation(new Scenes.Operation { Done = true, Progress = 1 }).m_Ptr;
            return Op22(op);
        }
        public static void UnityEngine_AssetBundleUnloadOperation__WaitForCompletion(AssetBundleUnloadOperation self) { }
        public static AssetBundle[] UnityEngine_AssetBundle__GetAllLoadedAssetBundles_Native() => Bundles.All.Where(b => !b.Destroyed).Select(b => (AssetBundle)b.Managed).ToArray();

        public static bool UnityEngine_AssetBundle__Contains(AssetBundle self, string name)
            => (Objects.Of(self) as Bundles.NBundle)?.Container.Any(c => string.Equals(c.path, name, StringComparison.OrdinalIgnoreCase)) ?? false;
        public static string[] UnityEngine_AssetBundle__GetAllAssetNames(AssetBundle self)
            => (Objects.Of(self) as Bundles.NBundle)?.Container.Select(c => c.path).Distinct().ToArray() ?? new string[0];
        public static string[] UnityEngine_AssetBundle__GetAllScenePaths(AssetBundle self)
            => (Objects.Of(self) as Bundles.NBundle)?.Scenes.Select(s => s.path).ToArray() ?? new string[0];
        public static bool UnityEngine_AssetBundle__get_isStreamedSceneAssetBundle(AssetBundle self) => (Objects.Of(self) as Bundles.NBundle)?.SceneBundle ?? false;
        public static UObject UnityEngine_AssetBundle__returnMainAsset(AssetBundle bundle)
        {
            var b = Objects.Of(bundle) as Bundles.NBundle;
            return b == null ? null : AssetDb.Resolve(b.Main, Tree.Ptr(Tree.Get(b.Manifest.Tree, "m_MainAsset"), "asset"));
        }

        // Bundles from bytes or streams: none in Cult of the Lamb (Addressables loads its bundles from files)
        public static AssetBundle UnityEngine_AssetBundle__LoadFromMemory_Internal(byte[] binary, uint crc)
        {
            AssetDb.Problem("AssetBundle.LoadFromMemory: bundles from bytes aren't converted");
            return null;
        }
        public static AssetBundleCreateRequest UnityEngine_AssetBundle__LoadFromMemoryAsync_Internal(byte[] binary, uint crc)
            => Op22(Bundles.CreateRequest(UnityEngine_AssetBundle__LoadFromMemory_Internal(binary, crc)));
    }
}
