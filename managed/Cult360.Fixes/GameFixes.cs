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
    }
}
