using System;

namespace Cult360.Player;

/// <summary>
/// The game's script classes by name (AssetDb.ClassTable): a switch over their hashes that
/// `Unity360.Patcher scripttable` writes from the patched assemblies (Generated/ScriptTypes.g.cs). Without that file
/// every class is found by the runtime's own search.
/// </summary>
static partial class ScriptTypes
{
    static partial void Find(ulong key, ref RuntimeTypeHandle h);

    public static Type Of(string assembly, string name)
    {
        ulong k = 14695981039346656037;
        foreach (char c in assembly) k = (k ^ c) * 1099511628211;
        k = (k ^ '|') * 1099511628211;
        foreach (char c in name) k = (k ^ c) * 1099511628211;
        RuntimeTypeHandle h = default;
        Find(k, ref h);
        return h.Value == IntPtr.Zero ? null : Type.GetTypeFromHandle(h);
    }
}
