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
