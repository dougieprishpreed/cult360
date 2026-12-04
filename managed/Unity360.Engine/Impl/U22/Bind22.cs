using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine.Bindings;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>
    /// Unity 2022.3's binding conventions onto the engine's Unity 6 glue (the adapters in Adapters22.g.cs):
    /// 2022 passes objects, strings and arrays as themselves; the Unity 6 glue takes m_CachedPtrs and
    /// ManagedSpanWrappers and answers objects as GCHandles, strings and arrays as wrappers.
    /// </summary>
    public static unsafe class Bind22
    {
        /// <summary>An object argument as Unity 6 passes it: its m_CachedPtr (0 for null or destroyed).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr Ptr(UObject o) => (object)o == null ? IntPtr.Zero : o.m_CachedPtr;

        /// <summary>An object result of the Unity 6 glue (the record's GCHandle, Objects.Ret) as the object.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T Back<T>(IntPtr handle) where T : UObject => handle == IntPtr.Zero ? null : (T)GCHandle.FromIntPtr(handle).Target;

        /// <summary>An out string of the Unity 6 glue (Bind.OutStr: a copy the caller frees) as a string.</summary>
        public static string TakeStr(ref ManagedSpanWrapper w)
        {
            if (w.begin == null) return null;
            if (w.length == 0) return string.Empty;
            var s = new string((char*)w.begin, 0, w.length);
            if ((nuint)w.begin > 1) NativeMemory.Free(w.begin);
            w = default;
            return s;
        }

        /// <summary>An array result of the Unity 6 glue (Bind.OutArray's scratch block) as a new array.</summary>
        public static T[] TakeArray<T>(ref BlittableArrayWrapper w) where T : unmanaged
        {
            switch (w.updateFlags)
            {
                case BlittableArrayWrapper.UpdateFlags.DataIsNull: return null;
                case BlittableArrayWrapper.UpdateFlags.DataIsEmpty: return Array.Empty<T>();
            }
            if (w.data == null || w.size <= 0) return Array.Empty<T>();
            var a = new T[w.size];
            new ReadOnlySpan<T>(w.data, w.size).CopyTo(a);
            return a;
        }
    }
}
