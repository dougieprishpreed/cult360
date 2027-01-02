using System;
using UnityEngine;

#pragma warning disable CS0162, CS0168, CS0219, CS8321
namespace Unity360.Engine
{
    public static unsafe partial class Icalls
    {
        public static void L_UnityEngine_Random__INTERNAL_get_state(out UnityEngine.Random.State value)
        {
            value = default;
            value.s0 = (int)rx; value.s1 = (int)ry; value.s2 = (int)rz; value.s3 = (int)rw;
        }

        public static void L_UnityEngine_Random__INTERNAL_set_state(ref UnityEngine.Random.State value)
        {
            rx = (uint)value.s0; ry = (uint)value.s1; rz = (uint)value.s2; rw = (uint)value.s3;
        }

        public static void L_UnityEngine_Random__INTERNAL_get_insideUnitSphere(out Vector3 value)
        {
            Vector3 v;
            do { v = new Vector3(RandomValue() * 2 - 1, RandomValue() * 2 - 1, RandomValue() * 2 - 1); } while (v.sqrMagnitude > 1f);
            value = v;
        }

        public static void L_UnityEngine_Random__INTERNAL_get_onUnitSphere(out Vector3 value)
        {
            L_UnityEngine_Random__INTERNAL_get_insideUnitSphere(out var v);
            value = v.sqrMagnitude > 1e-12f ? v.normalized : Vector3.up;
        }

        public static void L_UnityEngine_Random__INTERNAL_get_rotation(out Quaternion value)
            => value = MathX.Normalize(new Quaternion(RandomValue() * 2 - 1, RandomValue() * 2 - 1, RandomValue() * 2 - 1, RandomValue() * 2 - 1));

        public static void L_UnityEngine_Random__INTERNAL_get_rotationUniform(out Quaternion value) => L_UnityEngine_Random__INTERNAL_get_rotation(out value);

        public static void L_UnityEngine_Font__Internal_CreateFont(Font _font, string name)
        {
            if (Objects.Of(_font) == null) Objects.Register(_font, new NAsset(), name ?? "");
        }

        public static Array L_UnityEngine_NoAllocHelpers__ExtractArrayFromList(object list)
        {
            switch (list)
            {
                // UGUI's mesh channels, nine at every graphic's rebuild: no reflection for these.
                case System.Collections.Generic.List<Vector3> l3: return ListItems<Vector3>.Of(l3);
                case System.Collections.Generic.List<Vector2> l2: return ListItems<Vector2>.Of(l2);
                case System.Collections.Generic.List<Vector4> l4: return ListItems<Vector4>.Of(l4);
                case System.Collections.Generic.List<Color32> lc: return ListItems<Color32>.Of(lc);
                case System.Collections.Generic.List<int> li: return ListItems<int>.Of(li);
                case null: return null;
            }
            return Resized(list, -1, out var items) ? items : References(list) ? ListItems<object>.Of(AsObjects(list)) : null;
        }

        // (No reflection into List<T>: the compiled player has none of its private fields.)
        public static void L_UnityEngine_NoAllocHelpers__ResizeList(object list, int size)
        {
            if (list == null || size < 0 || Resized(list, size, out _)) return;
            if (!References(list)) { Log.Line("NoAllocHelpers.ResizeList: no case for " + list.GetType()); return; }
            var l = AsObjects(list);
            ref var items = ref ListItems<object>.Ref(l);
            if (items.Length < size)
            {
                var n = (object[])Array.CreateInstance(items.GetType().GetElementType(), size);   // (its own element type, not object)
                Array.Copy(items, n, l.Count);
                items = n;
            }
            System.Runtime.InteropServices.CollectionsMarshal.SetCount(l, size);
        }

        static bool References(object list) => list is System.Collections.Generic.IEnumerable<object>;

        // A list of references, its type put aside: every List of references has the one layout.
        static System.Collections.Generic.List<object> AsObjects(object list) => System.Runtime.CompilerServices.Unsafe.As<System.Collections.Generic.List<object>>(list);

        // A list of values: its array, its count set first (size -1: left as it is); false for another.
        static bool Resized(object list, int size, out Array items)
        {
            switch (list)
            {
                case System.Collections.Generic.List<Vector3> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Vector2> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Vector4> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Color32> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Color> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<int> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<ushort> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<float> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Matrix4x4> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<BoneWeight> l: items = Set(l, size); return true;
                case System.Collections.Generic.List<Plane> l: items = Set(l, size); return true;
            }
            items = null;
            return false;
        }

        static Array Set<T>(System.Collections.Generic.List<T> l, int size)
        {
            if (size >= 0) System.Runtime.InteropServices.CollectionsMarshal.SetCount(l, size);
            return ListItems<T>.Of(l);
        }

    }
}
