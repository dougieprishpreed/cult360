using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using Unity360.Engine;

namespace Cult360.Fixes
{
    /// <summary>
    /// The Addressables catalog's locator, made as ContentCatalogData.CreateLocator makes it with less memory (it was
    /// ~9.4 MB of the console's 32-bit heap from the boot on, run 10's out-of-memory at the first gameplay scene, 2026-12-10):
    /// <list type="bullet">
    /// <item>A location's internal id is the same string as its primary key when the texts match (15,277 of the 19,775
    /// locations: an asset's id is its address), and one string for the locations sharing an id; each location had its
    /// own copy (1.7 MB).</item>
    /// <item>Every bundle depends on the same 104 bundles and one to eight of its own (2,989 dependency lists, 353,000
    /// slots): a list is its own bundles, in their order, then the shared 104 from one array (1.2 MB). The first bundle
    /// stays first (BundledAssetProvider loads its asset from the first); the others load in another order.</item>
    /// <item>A key with one location shares its one-entry list with the other keys of that location (an address and its
    /// GUID).</item>
    /// </list>
    /// U360_CATALOG_ORIGINAL=1 makes the original locator.
    /// </summary>
    public static class CatalogLocator
    {
        static readonly bool original = Environment.GetEnvironmentVariable("U360_CATALOG_ORIGINAL") == "1";

        static int I32(byte[] b, int p) => b[p] | b[p + 1] << 8 | b[p + 2] << 16 | b[p + 3] << 24;

        // ContentCatalogData's fields and SerializationUtilities are not public (Unity.Addressables is not publicized)
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static T F<T>(ContentCatalogData c, string name) => (T)typeof(ContentCatalogData).GetField(name, Any).GetValue(c);
        /// <summary>One of the catalog's four tables: base64 in its field, or the file it names ("@CATKEYS.BIN", beside the
        /// catalog: tools/split_catalog.py). They are 8.6 of catalog.json's 10 MB, and as text they passed through two
        /// strings of 20 MB and one each of their own before they were bytes: a fifth of the console's boot.</summary>
        static byte[] Table(ContentCatalogData c, string field)
        {
            string s = F<string>(c, field);
            return s != null && s.Length > 0 && s[0] == '@'
                ? System.IO.File.ReadAllBytes(System.IO.Path.Combine(UnityEngine.Application.streamingAssetsPath, "aa", s.Substring(1)))
                : Convert.FromBase64String(s);
        }

        static Func<byte[], int, object> readObject;
        static Func<string[], string, string> expandId;

        [Replaces("UnityEngine.AddressableAssets.ResourceLocators.ContentCatalogData", "CreateLocator", KeepOriginal = true)]
        public static ResourceLocationMap CreateLocator(ContentCatalogData self, string providerSuffix)
        {
            if (original)
                foreach (var n in new[] { "m_KeyDataString", "m_BucketDataString", "m_EntryDataString", "m_ExtraDataString" })
                    typeof(ContentCatalogData).GetField(n, Any).SetValue(self, Convert.ToBase64String(Table(self, n)));
            if (original)
                return (ResourceLocationMap)typeof(ContentCatalogData).GetMethod("CreateLocator__u360_original").Invoke(self, new object[] { providerSuffix });
            readObject ??= (Func<byte[], int, object>)Delegate.CreateDelegate(typeof(Func<byte[], int, object>),
                typeof(ContentCatalogData).Assembly.GetType("UnityEngine.AddressableAssets.Utility.SerializationUtilities").GetMethod("ReadObjectFromByteArray", Any));
            expandId ??= (Func<string[], string, string>)Delegate.CreateDelegate(typeof(Func<string[], string, string>),
                typeof(ContentCatalogData).GetMethod("ExpandInternalId", Any));
            string[] providerIds = F<string[]>(self, "m_ProviderIds"), internalIds = F<string[]>(self, "m_InternalIds"), prefixes = F<string[]>(self, "m_InternalIdPrefixes");
            var resourceTypes = (Array)typeof(ContentCatalogData).GetField("m_resourceTypes", Any).GetValue(self);
            var typeValue = resourceTypes.GetType().GetElementType().GetProperty("Value", Any);
            var types = new Type[resourceTypes.Length];
            for (int i = 0; i < types.Length; i++) types[i] = (Type)typeValue.GetValue(resourceTypes.GetValue(i));
            string locatorId = F<string>(self, "m_LocatorId");
            byte[] bucketData = Table(self, "m_BucketDataString");
            int nb = I32(bucketData, 0);
            var bucketOffs = new int[nb];
            var bucketEntries = new int[nb][];
            int p = 4;
            for (int i = 0; i < nb; i++)
            {
                bucketOffs[i] = I32(bucketData, p); p += 4;
                int n = I32(bucketData, p); p += 4;
                var e = new int[n];
                for (int j = 0; j < n; j++) { e[j] = I32(bucketData, p); p += 4; }
                bucketEntries[i] = e;
            }
            bucketData = null;
            if (!string.IsNullOrEmpty(providerSuffix))
                for (int k = 0; k < providerIds.Length; k++)
                    if (!providerIds[k].EndsWith(providerSuffix, StringComparison.Ordinal))
                        providerIds[k] += providerSuffix;
            byte[] extraData = Table(self, "m_ExtraDataString");
            byte[] keyData = Table(self, "m_KeyDataString");
            var keys = new object[I32(keyData, 0)];
            for (int l = 0; l < nb; l++) keys[l] = readObject(keyData, bucketOffs[l]);
            keyData = null;
            var map = new ResourceLocationMap(locatorId, nb);
            byte[] entryData = Table(self, "m_EntryDataString");
            int ne = I32(entryData, 0);
            var locations = new IResourceLocation[ne];
            var ids = new string[internalIds.Length];
            int shared = 0;
            for (int m = 0; m < ne; m++)
            {
                int q = 4 + m * 28;
                int idIndex = I32(entryData, q), provider = I32(entryData, q + 4), dep = I32(entryData, q + 8), depHash = I32(entryData, q + 12);
                int dataIndex = I32(entryData, q + 16), primary = I32(entryData, q + 20), type = I32(entryData, q + 24);
                object data = dataIndex < 0 ? null : readObject(extraData, dataIndex);
                string id = ids[idIndex] ??= Addressables.ResolveInternalId(expandId(prefixes, internalIds[idIndex]));
                string pk = keys[primary].ToString();
                if (!ReferenceEquals(id, pk) && string.Equals(id, pk, StringComparison.Ordinal)) { id = ids[idIndex] = pk; shared++; }
                if (data == null) SharedStrings.Add(id);   // an asset's id: its bundle's container path
                locations[m] = new Location(map, id, providerIds[provider], dep < 0 ? null : keys[dep], data, depHash, pk, types[type]);
            }
            entryData = null; extraData = null;
            // the entries every long list holds (the bundles every bundle depends on), in the first long list's order
            int[] core = null;
            int longLists = 0;
            {
                HashSet<int> inAll = null;
                for (int b = 0; b < nb; b++)
                {
                    var e = bucketEntries[b];
                    if (e.Length < 32) continue;
                    longLists++;
                    if (inAll == null) inAll = new HashSet<int>(e);
                    else inAll.IntersectWith(e);
                }
                if (inAll != null && inAll.Count >= 16 && longLists >= 16)
                {
                    var first = Array.Find(bucketEntries, e => e.Length >= 32);
                    var c = new List<int>(inAll.Count);
                    foreach (int x in first) if (inAll.Contains(x)) c.Add(x);
                    core = c.ToArray();
                }
            }
            IResourceLocation[] coreLocs = null;
            HashSet<int> coreSet = null;
            if (core != null)
            {
                coreLocs = new IResourceLocation[core.Length];
                for (int i = 0; i < core.Length; i++) coreLocs[i] = locations[core[i]];
                coreSet = new HashSet<int>(core);
            }
            var single = new Dictionary<int, IResourceLocation[]>();
            int coreLists = 0, singles = 0;
            for (int b = 0; b < nb; b++)
            {
                var e = bucketEntries[b];
                IList<IResourceLocation> list;
                if (coreSet != null && e.Length >= 32)
                {
                    // its own entries in order (the first one first, even when it is one of the shared), then the shared
                    var head = new List<IResourceLocation>(e.Length - core.Length + 1);
                    int skip = -1;
                    for (int j = 0; j < e.Length; j++)
                    {
                        if (j == 0 && coreSet.Contains(e[0])) { skip = Array.IndexOf(core, e[0]); head.Add(locations[e[0]]); continue; }
                        if (!coreSet.Contains(e[j])) head.Add(locations[e[j]]);
                    }
                    list = new CoreList(head.ToArray(), coreLocs, skip);
                    coreLists++;
                }
                else if (e.Length == 1)
                {
                    if (!single.TryGetValue(e[0], out var one)) single[e[0]] = one = new[] { locations[e[0]] };
                    else singles++;
                    list = one;
                }
                else
                {
                    var arr = new IResourceLocation[e.Length];
                    for (int j = 0; j < e.Length; j++) arr[j] = locations[e[j]];
                    list = arr;
                }
                map.Add(keys[b], list);
            }
            Log.Line($"catalog {locatorId}: {nb} keys, {ne} locations ({shared} ids shared with their keys); {coreLists} dependency lists share {core?.Length ?? 0} bundles; {singles} one-entry lists shared");
            return map;
        }

        /// <summary>ContentCatalogData.CompactLocation's double (that class is private): a catalog entry's location.</summary>
        sealed class Location : IResourceLocation
        {
            readonly ResourceLocationMap locator;
            readonly string internalId, providerId;
            readonly object dependency, data;
            readonly int hash, depHash;
            string primaryKey;
            readonly Type type;
            public Location(ResourceLocationMap locator, string internalId, string providerId, object dependencyKey, object data, int depHash, string primaryKey, Type type)
            {
                this.locator = locator; this.internalId = internalId; this.providerId = providerId; dependency = dependencyKey; this.data = data;
                hash = internalId.GetHashCode() * 31 + providerId.GetHashCode();
                this.depHash = depHash; this.primaryKey = primaryKey; this.type = type ?? typeof(object);
            }
            public string InternalId => internalId;
            public string ProviderId => providerId;
            public IList<IResourceLocation> Dependencies
            {
                get
                {
                    if (dependency == null) return null;
                    locator.Locate(dependency, typeof(object), out var locations);
                    return locations;
                }
            }
            public bool HasDependencies => dependency != null;
            public int DependencyHashCode => depHash;
            public object Data => data;
            public string PrimaryKey { get => primaryKey; set => primaryKey = value; }
            public Type ResourceType => type;
            public override string ToString() => internalId;
            public int Hash(Type t) => (hash * 31 + t.GetHashCode()) * 31 + depHash;
        }

        /// <summary>A dependency list: its own locations, then the shared ones (less the one its head already holds).</summary>
        sealed class CoreList : IList<IResourceLocation>, IReadOnlyList<IResourceLocation>
        {
            readonly IResourceLocation[] head, core;
            readonly int skip;   // the core's entry in head (its first), or -1
            public CoreList(IResourceLocation[] head, IResourceLocation[] core, int skip) { this.head = head; this.core = core; this.skip = skip; }
            public int Count => head.Length + core.Length - (skip >= 0 ? 1 : 0);
            public bool IsReadOnly => true;
            public IResourceLocation this[int i]
            {
                get
                {
                    if ((uint)i >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(i));
                    if (i < head.Length) return head[i];
                    int j = i - head.Length;
                    if (skip >= 0 && j >= skip) j++;
                    return core[j];
                }
                set => throw new NotSupportedException();
            }
            public int IndexOf(IResourceLocation item)
            {
                for (int i = 0, n = Count; i < n; i++) if (Equals(this[i], item)) return i;
                return -1;
            }
            public bool Contains(IResourceLocation item) => IndexOf(item) >= 0;
            public void CopyTo(IResourceLocation[] array, int at) { for (int i = 0, n = Count; i < n; i++) array[at + i] = this[i]; }
            public IEnumerator<IResourceLocation> GetEnumerator() { for (int i = 0, n = Count; i < n; i++) yield return this[i]; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            public void Add(IResourceLocation item) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public void Insert(int index, IResourceLocation item) => throw new NotSupportedException();
            public bool Remove(IResourceLocation item) => throw new NotSupportedException();
            public void RemoveAt(int index) => throw new NotSupportedException();
        }
    }
}
