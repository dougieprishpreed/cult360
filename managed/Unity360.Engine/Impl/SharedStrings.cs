using System.Collections.Generic;

namespace Unity360.Engine
{
    /// <summary>
    /// Names many tables hold: one string each. The game's fixes add the Addressables catalog's internal ids (an asset's
    /// address), and an asset bundle's container paths, the same texts, take those strings (12,485 copies, 1.6 MB of
    /// the console's heap at the first gameplay scene, 2026-12-10).
    /// </summary>
    public static class SharedStrings
    {
        static readonly HashSet<string> set = new HashSet<string>(System.StringComparer.Ordinal);
        public static void Add(string s) { if (s != null) set.Add(s); }
        /// <summary>The shared string of this text, or s itself.</summary>
        public static string Get(string s) => s != null && set.TryGetValue(s, out var have) ? have : s;
        public static int Count => set.Count;
        /// <summary>The one copy of a GameObject's name (SceneBuild: the same names over every prefab, ~1 MB of copies at Game Biome Intro).</summary>
        public static string Name(string s)
        {
            if (s == null) return null;
            if (set.TryGetValue(s, out var have)) return have;
            set.Add(s);
            return s;
        }
    }
}
