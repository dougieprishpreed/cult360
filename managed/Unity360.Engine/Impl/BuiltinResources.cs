using System;
using System.Collections.Generic;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace Unity360.Engine
{
    /// <summary>
    /// The player's built-in resources by name ("unity default resources" and "unity_builtin_extra"): what
    /// Resources.GetBuiltinResource and GameObject.CreatePrimitive hand out (the primitive meshes Cube, Quad, Sphere,
    /// Capsule, Cylinder and Plane, Default-Material, the Arial/LegacyRuntime font).
    /// </summary>
    public static class BuiltinResources
    {
        static readonly string[] files = { "unity default resources", "unity_builtin_extra" };
        static Dictionary<(string type, string name), (ChobFile file, long pathId)> index;

        /// <summary>The built-in object of that class and name (a path's extension, Cube.fbx, is dropped).</summary>
        public static UObject Find(Type type, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            if (index == null)
            {
                index = new Dictionary<(string, string), (ChobFile, long)>();
                foreach (var fn in files)
                {
                    var f = AssetDb.File(fn);
                    if (f == null) continue;
                    foreach (var o in f.Ordered)
                    {
                        string n = o.Head("m_Name") as string;
                        if (!string.IsNullOrEmpty(n) && !index.ContainsKey((o.Type, n))) index[(o.Type, n)] = (f, o.PathId);
                    }
                }
            }
            string name = path;
            int dot = name.LastIndexOf('.');
            if (dot > 0) name = name.Substring(0, dot);
            // Unity 2022 renamed the built-in font Arial to LegacyRuntime: either name finds the one the build ships
            string[] names = name == "LegacyRuntime" ? new[] { name, "Arial" } : name == "Arial" ? new[] { name, "LegacyRuntime" } : new[] { name };
            foreach (var n in names)
                foreach (var kv in index)
                {
                    if (kv.Key.name != n) continue;
                    var o = AssetDb.Resolve(kv.Value.file, new PPtr(0, kv.Value.pathId));
                    if (o != null && (type == null || type.IsInstanceOfType(o))) return o;
                }
            return null;
        }

        /// <summary>GameObject.CreatePrimitive: the primitive's mesh, Default-Material and its collider, as in Unity.</summary>
        public static GameObject CreatePrimitive(PrimitiveType type)
        {
            var managed = Lifecycle.NewManaged<GameObject>();
            var go = Lifecycle.CreateGameObject(managed, type.ToString());
            Scenes.AddRoot(go);
            var mf = Lifecycle.AddComponent(go, typeof(MeshFilter)) as NMeshFilter;
            var mr = Lifecycle.AddComponent(go, typeof(MeshRenderer)) as NRenderer;
            var mesh = Find(typeof(Mesh), type.ToString()) as Mesh;
            if (mf != null) mf.Mesh = mesh;
            if (mr != null && Find(typeof(Material), "Default-Material") is Material m) { mr.Materials = new[] { m }; mr.Instanced = new bool[1]; }
            var col = type == PrimitiveType.Sphere ? typeof(SphereCollider) : type == PrimitiveType.Capsule ? typeof(CapsuleCollider)
                : type == PrimitiveType.Quad || type == PrimitiveType.Plane ? typeof(MeshCollider) : typeof(BoxCollider);
            Lifecycle.AddComponent(go, col);
            if (mesh == null) AssetDb.Problem("CreatePrimitive(" + type + "): the built-in mesh is not in the converted data");
            return managed;
        }
    }
}
