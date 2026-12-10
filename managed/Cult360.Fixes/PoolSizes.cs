using System;
using UnityEngine;

namespace Cult360.Fixes
{
    /// <summary>
    /// The game's object pools made smaller at the start (console memory). ObjectPool.CreatePool instantiates its
    /// initial copies up front, deactivated under the pool; ObjectPool.Spawn instantiates another whenever none is free,
    /// and Recycle hands copies back, so a pool started smaller grows to what play asks of it. BiomeConstants' pools
    /// at the first gameplay scene came to 8,099 GameObjects of the PC census's 46,557 (128 copies of the blood impact,
    /// a Spine skeleton of 26 objects each; 128 blocked-hit effects; 64 black souls and soul hits; 20 follower items of
    /// 81 objects each), about 10 MB of the console's heap in a scene that ran out of memory (run 10, build 42).
    /// U360_POOL_CAP=n: the most copies a pool starts with (default 8; 0: the game's own sizes).
    /// </summary>
    public static class PoolSizes
    {
        static readonly int cap = int.TryParse(Environment.GetEnvironmentVariable("U360_POOL_CAP"), out int c) ? c : 8;
        static Action<GameObject, int, bool, bool> original;
        public static int Created, Asked;

        [Replaces("ObjectPool", "CreatePool", KeepOriginal = true)]
        public static void CreatePool(GameObject prefab, int initialPoolSize, bool updateExisting, bool worldPositionStays)
        {
            original ??= (Action<GameObject, int, bool, bool>)Delegate.CreateDelegate(typeof(Action<GameObject, int, bool, bool>),
                typeof(ObjectPool).GetMethod("CreatePool__u360_original", new[] { typeof(GameObject), typeof(int), typeof(bool), typeof(bool) }));
            if (Asked == 0 && cap > 0) Unity360.Engine.Log.Line($"pools: each starts with at most {cap} copies (U360_POOL_CAP; Spawn makes more when asked)");
            Asked += Math.Max(0, initialPoolSize);
            if (cap > 0 && initialPoolSize > cap) initialPoolSize = cap;
            Created += Math.Max(0, initialPoolSize);
            original(prefab, initialPoolSize, updateExisting, worldPositionStays);
        }
    }
}
