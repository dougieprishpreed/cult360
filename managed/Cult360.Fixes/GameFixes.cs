using System;
using System.Collections.Generic;

namespace Cult360.Fixes
{
    /// <summary>The game method this static method replaces (the patcher's fixes pass): its type's full name, its name.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ReplacesAttribute : Attribute
    {
        public ReplacesAttribute(string type, string method) { Type = type; Method = method; }
        public string Type { get; }
        public string Method { get; }
        /// <summary>The game's body stays as Method + "__u360_original" (public, found by reflection) for the fix to call.</summary>
        public bool KeepOriginal { get; set; }
    }

    /// <summary>
    /// Every read of a game field (ldfld, in the game's assemblies) becomes a call of this static method, which takes the
    /// object and gives the field's value (the patcher's fixes pass): a field filled when first read.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ReadsFieldAttribute : Attribute
    {
        public ReadsFieldAttribute(string type, string field) { Type = type; Field = field; }
        public string Type { get; }
        public string Field { get; }
    }

    /// <summary>
    /// A small edit inside a game method's IL (the patcher's fixes pass; for a coroutine, its MoveNext): at the instruction
    /// At of the first instruction run matching Pattern (after the run matching After, if given), a call of this static
    /// method. Kind: "Replace" (an ldc or a call: this method gives the same values; a conditional branch: this method
    /// takes its two values and says whether to branch), "InsertBefore" or "InsertAfter" (this method takes nothing, or
    /// takes the stack's top value and gives it back). The build fails if the pattern is not found.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class IlEditAttribute : Attribute
    {
        public IlEditAttribute(string type, string method, string pattern) { Type = type; Method = method; Pattern = pattern; }
        public string Type { get; }
        public string Method { get; }
        public string Pattern { get; }
        public int At { get; set; }
        public string Kind { get; set; }
        public string After { get; set; }
        public bool All { get; set; }
    }
    /// <summary>
    /// Cult of the Lamb's own methods as the port runs them: each fix keeps the game's rules and results and is
    /// written against the game's public API, so a game update that changes a replaced method fails the build loudly.
    /// </summary>
    public static class GameFixes
    {
        // ---- Runtime code generation: none under NativeAOT (the console), the answers Unity's IL2CPP builds give

        /// <summary>Odin Serializer's "can this runtime emit IL" (true in the Mono build): false makes it use its
        /// reflection formatters, as on IL2CPP. Its emitter calls .NET Framework's AssemblyBuilder members, which .NET lacks.</summary>
        [Replaces("Sirenix.Serialization.Utilities.EmitUtilities", "get_CanEmit")]
        public static bool SirenixCanEmit() => false;

        /// <summary>The Socket.IO client's Json.NET copy asks code-access security (System.Security.Permissions, not in .NET)
        /// whether it may generate code: no (no emit under NativeAOT), so it reflects instead.</summary>
        [Replaces("Socket.Newtonsoft.Json.Serialization.JsonTypeReflector", "get_DynamicCodeGeneration")]
        public static bool JsonDynamicCodeGeneration() => false;

        /// <summary>... and whether it runs fully trusted: yes, as under Mono.</summary>
        [Replaces("Socket.Newtonsoft.Json.Serialization.JsonTypeReflector", "get_FullyTrusted")]
        public static bool JsonFullyTrusted() => true;

        // ---- NativeAOT's limits (the console player: one thread, structure marshalling only for types it saw)

        /// <summary>FMOD's MarshalHelper.SizeOf(typeof(X)) (the cbSize of ADVANCEDSETTINGS, BANK_INFO, CREATESOUNDEXINFO):
        /// Marshal.SizeOf of a type passed through a helper has no marshalling data under NativeAOT, which threw in
        /// RuntimeManager.Initialize every frame. These structs are sequential ints, uints, enums, IntPtrs and
        /// delegates, so the value type's own size is the marshalled size.</summary>
        [Replaces("FMOD.MarshalHelper", "SizeOf")]
        public static int FmodSizeOf(Type t) =>
            t.IsValueType ? System.Runtime.CompilerServices.RuntimeHelpers.SizeOf(t.TypeHandle) : System.Runtime.InteropServices.Marshal.SizeOf(t);

        /// <summary>Spine's SkeletonAnimation.GlobalMultithread (true in the Steam build): off, the game's own path that
        /// updates each skeleton on the main thread (ProcessFrame at Update). On, skeletons are queued to
        /// DispatchThread's background thread, which the single-threaded console player can't start.</summary>
        [IlEdit("Spine.Unity.SkeletonAnimation", ".cctor", "ldc.i4.1; stsfld *::GlobalMultithread")]
        public static int SpineGlobalMultithread() => 0;

        /// <summary>The columns I2 may hold on disk instead of in memory: the fourteen translations, and the writers'
        /// Comments (724k characters) and (Asia Source) (523k) columns, read by no game code (I2 reads one back if it is
        /// ever chosen). English, VO (conversations read it by name) and the writers' small Description, Max Char Limit
        /// and Chara Count columns stay loaded: a column with no cache file is never unloaded.</summary>
        static readonly HashSet<string> I2OnDisk = new HashSet<string>(StringComparer.Ordinal)
        {
            "Japanese", "Russian", "French", "German", "Spanish", "Portuguese (Brazil)", "Chinese (Simplified)",
            "Chinese (Traditional)", "Korean", "Italian", "Dutch", "Turkish", "French (Canada)", "Arabic",
            "Comments", "(Asia Source)",
        };

        /// <summary>
        /// I2's languages held on disk, its device mode (LanguageSourceData.SaveLanguages, called when the term dictionary
        /// is built, then LoadLanguage/UnloadLanguage at each language change; the Steam build leaves it Never): every
        /// language column in memory was 20 MB of strings (11,253 terms x 21 columns), the biggest owner on the console's
        /// heap at the title screen. The languages not shown are written to the temporary cache once and let go; choosing
        /// one in the settings reads it back, as I2 does on devices. Unlike I2's own SaveLanguages the files are written
        /// only when missing or from another game build (a stamp), and only for I2OnDisk's languages.
        /// </summary>
        [Replaces("I2.Loc.LanguageSourceData", "SaveLanguages")]
        public static void I2SaveLanguages(I2.Loc.LanguageSourceData self, bool unloadAll, I2.Loc.PersistentStorage.eFileType fileLocation)
        {
            if (!I2.Loc.PersistentStorage.CanAccessFiles()) return;
            if (Environment.GetEnvironmentVariable("U360_MEM_TRACE") is string mt && mt != "0")
                Console.WriteLine($"MEM I2 SaveLanguages: heap {GC.GetTotalMemory(mt == "2") >> 20} MB{(mt == "2" ? " live" : "")}");
            self._AllowUnloadingLanguages = I2.Loc.LanguageSourceData.eAllowUnloadLanguages.OnlyInDevice;
            var temporal = I2.Loc.PersistentStorage.eFileType.Temporal;
            string stampName = "LangSource_" + I2SourceKey(self) + ".stamp";
            uint hash = 2166136261;
            foreach (var t in self.mTerms)
                foreach (char c in t.Term ?? "") hash = (hash ^ c) * 16777619;
            foreach (var name in I2OnDisk)
                foreach (char c in name) hash = (hash ^ c) * 16777619;   // the set changed: write the files again
            string stamp = UnityEngine.Application.version + " " + self.mTerms.Count + " " + self.mLanguages.Count + " " + hash.ToString("x8");
            if (I2.Loc.PersistentStorage.LoadFile(temporal, stampName, logExceptions: false) != stamp)
            {
                bool all = true;
                for (int i = 0; i < self.mLanguages.Count; i++)
                {
                    if (!I2OnDisk.Contains(self.mLanguages[i].Name)) continue;
                    string text = I2Export(self, i, self.IsCurrentLanguage(i));
                    if (string.IsNullOrEmpty(text) || !I2.Loc.PersistentStorage.SaveFile(temporal, I2FileName(self, i), text)) all = false;
                }
                if (all) I2.Loc.PersistentStorage.SaveFile(temporal, stampName, stamp);
                UnityEngine.Debug.Log("I2: " + I2OnDisk.Count + " languages written to the cache" + (all ? "" : " (not all: they stay loaded)"));
            }
            if (!unloadAll) return;
            for (int j = 0; j < self.mLanguages.Count; j++)
                if (I2OnDisk.Contains(self.mLanguages[j].Name) && !self.IsCurrentLanguage(j)) self.UnloadLanguage(j);
            // The columns just let go (most of the translations' strings) and the boot's garbage before them: one full
            // compacting collection now, so the collector's pages go back to the console before the first scene is
            // built on top of them. The console's boot ran out of memory in this phase (held 68 -> 172 MB on the PC).
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            if (Environment.GetEnvironmentVariable("U360_MEM_TRACE") is string mt2 && mt2 != "0")
                Console.WriteLine($"MEM I2 languages let go: heap {GC.GetTotalMemory(false) >> 20} MB");
        }

        /// <summary>I2's cache file of one language (its name was "LangSource_" + the source's player-pref name, here 51
        /// characters, + "_" + the language's name: up to 85, over the console drive's 42): "LangSource_" + a hash of that
        /// pref name + "_" + the language's place in the source, at most 26.</summary>
        [Replaces("I2.Loc.LanguageSourceData", "GetSavedLanguageFileName")]
        public static string I2SavedLanguageFileName(I2.Loc.LanguageSourceData self, int languageIndex) =>
            languageIndex < 0 ? null : "LangSource_" + I2SourceKey(self) + "_" + languageIndex.ToString("00") + ".loc";

        static string I2SourceKey(I2.Loc.LanguageSourceData self)
        {
            uint h = 2166136261;
            foreach (char c in I2PrefName(self) ?? "") h = (h ^ c) * 16777619;
            return h.ToString("x8");
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "GetSourcePlayerPrefName")]
        static extern string I2PrefName(I2.Loc.LanguageSourceData self);

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "Export_Language_to_Cache")]
        static extern string I2Export(I2.Loc.LanguageSourceData self, int langIndex, bool fillTermWithFallback);

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "GetSavedLanguageFileName")]
        static extern string I2FileName(I2.Loc.LanguageSourceData self, int languageIndex);

        /// <summary>Unify's shared save-serialization stream (InitUnifyGlobal.Startup: a MemoryStream made with 16 MB of
        /// capacity at boot and held for the whole run, used only when UnifyDataReadWriter writes a save): made with 64 KB,
        /// it grows as a save is written, as a MemoryStream does. 16 MB of the console's 512 at the title screen.</summary>
        [IlEdit("InitUnifyGlobal", "Startup", "ldc.i4 16777216; newobj *MemoryStream::.ctor")]
        public static int UnifySerializedCapacity() => 64 << 10;

        /// <summary>DispatchThread's constructor (its static instance, made when ManualSkeletonUpdater first asks for
        /// it): the queues, no thread. Thread.Start threw on the console, so DispatchThread's type initializer failed
        /// and every skeleton update with it.</summary>
        [Replaces("DispatchThread", ".ctor")]
        public static void DispatchThreadCreate(DispatchThread self)
        {
            BackgroundQueue(null) = new System.Collections.Concurrent.ConcurrentQueue<DispatchThread.DispatchEvent>();
            MainQueue(null) = new System.Collections.Concurrent.ConcurrentQueue<DispatchThread.DispatchEvent>();
            IsRunning(self) = true;
        }

        // DispatchThread's private fields (not in lib/public's publicized set)
        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.StaticField, Name = "_backgroundThreadQueue")]
        static extern ref System.Collections.Concurrent.ConcurrentQueue<DispatchThread.DispatchEvent> BackgroundQueue(DispatchThread? type);

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.StaticField, Name = "_mainThreadQueue")]
        static extern ref System.Collections.Concurrent.ConcurrentQueue<DispatchThread.DispatchEvent> MainQueue(DispatchThread? type);

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_isRunning")]
        static extern ref bool IsRunning(DispatchThread self);

        /// <summary>DispatchThread.Dispatch: the background work runs now (with GlobalMultithread off nothing queues any);
        /// its exception goes to the main thread's queue as the thread's did.</summary>
        [Replaces("DispatchThread", "Dispatch")]
        public static void DispatchNow(DispatchThread.DispatchEvent action)
        {
            try { action(); }
            catch (Exception e) { DispatchThread.DispatchMain(() => UnityEngine.Debug.LogError(e)); }
        }
    }
}
