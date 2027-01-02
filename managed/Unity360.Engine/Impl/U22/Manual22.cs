using System;
using UnityEngine;
using UnityEngine.Bindings;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Unity360.Engine
{
    // Unity 2022.3 engine methods adapt22 can't map by their types alone (it writes the rest, Impl/U22/Adapters22.g.cs):
    // operations returned as objects, and arguments Unity 6 dropped, added or retyped. Each says which glue it reaches.
    public static unsafe partial class Icalls
    {
        /// <summary>A list filled from native code (Mesh.GetIndices into a list, as ProBuilder's planes do): its length.</summary>
        public static void UnityEngine_NoAllocHelpers__Internal_ResizeList(object list, int size) => L_UnityEngine_NoAllocHelpers__ResizeList(list, size);

        // ------------------------------------------------------------ async operations

        /// <summary>
        /// An operation as 2022's native code hands it to managed code: the object itself, its completed event raised when
        /// it finishes (Unity 6's InternalSetManagedObject hooks the same).
        /// </summary>
        static T Op22<T>(T op) where T : AsyncOperation
        {
            if (op != null) UnityEngine_AsyncOperation__InternalSetManagedObject(op.m_Ptr, op);
            return op;
        }

        /// <summary>SceneManager.LoadSceneAsync and LoadScene: a build scene, or a scene of a loaded scene bundle by its
        /// path (Addressables' SceneProvider).</summary>
        public static AsyncOperation UnityEngine_SceneManagement_SceneManagerAPIInternal__LoadSceneAsyncNameIndexInternal_Injected(string sceneName, int sceneBuildIndex, ref LoadSceneParameters parameters, bool mustCompleteNextFrame)
        {
            var r = SceneLoader.Find(sceneName, sceneBuildIndex);
            if (r == null)
            {
                Log.Line(sceneBuildIndex >= 0
                    ? "Scene with build index " + sceneBuildIndex + " couldn't be loaded because it has not been added to the build settings"
                    : "Scene '" + sceneName + "' couldn't be loaded because it has not been added to the build settings or the AssetBundle has not been loaded.");
                return null;
            }
            return Op22(SceneLoader.Request(r, parameters.loadSceneMode == LoadSceneMode.Additive, mustCompleteNextFrame));
        }

        /// <summary>SceneManager.UnloadSceneAsync: as the Unity 6 glue answers (U6Scene).</summary>
        public static AsyncOperation UnityEngine_SceneManagement_SceneManagerAPIInternal__UnloadSceneNameIndexInternal(string sceneName, int sceneBuildIndex, bool immediately, UnloadSceneOptions options, out bool outSuccess)
        {
            outSuccess = true;
            Log.Line("UnloadScene(" + sceneName + ", " + sceneBuildIndex + "): additive scenes are not unloaded yet");
            return Op22(Scenes.NewOperation(new Scenes.Operation { Done = true, Progress = 1f }));
        }

        /// <summary>Resources.LoadAsync: its asset is Resources.Load(m_Path, m_Type) (ResourceRequest.GetResult), done at once.</summary>
        public static ResourceRequest UnityEngine_ResourcesAPIInternal__LoadAsyncInternal(string path, Type type)
        {
            var req = new ResourceRequest { m_Path = path, m_Type = type };
            req.m_Ptr = Scenes.NewOperation(new Scenes.Operation { Done = true, Progress = 1 }).m_Ptr;
            return Op22(req);
        }

        /// <summary>Resources.GetBuiltinResource(type, path): the player's built-in object of that name (BuiltinResources).</summary>
        public static UnityEngine.Object UnityEngine_Resources__GetBuiltinResource(Type type, string path) => BuiltinResources.Find(type, path);

        /// <summary>Application.CanStreamedLevelBeLoaded(name): a build scene or a loaded bundle's scene.</summary>
        public static bool UnityEngine_Application__CanStreamedLevelBeLoaded(string levelName) => SceneLoader.Find(levelName, -1) != null;

        // ------------------------------------------------------------ arguments Unity 6 changed

        /// <summary>Animator.Rebind(writeDefaultValues): the controller bound afresh (the engine writes the bound defaults either way).</summary>
        public static void UnityEngine_Animator__Rebind(Animator self, bool writeDefaultValues) => Anim(self)?.Rebind(false);

        /// <summary>Font.HasCharacter(int): a code point (the engine's fonts hold the Basic Multilingual Plane).</summary>
        public static bool UnityEngine_Font__HasCharacter(Font self, int c) => c >= 0 && c <= 0xFFFF && L_UnityEngine_Font__HasCharacter(self, (char)c);

        public static void UnityEngine_Mesh__GetIndicesNonAllocImpl(Mesh self, int[] values, int submesh, bool applyBaseVertex)
            => L_UnityEngine_Mesh__GetIndicesNonAllocImpl(self, values, submesh, applyBaseVertex);
        public static void UnityEngine_Mesh__GetTrianglesNonAllocImpl(Mesh self, int[] values, int submesh, bool applyBaseVertex)
            => L_UnityEngine_Mesh__GetTrianglesNonAllocImpl(self, values, submesh, applyBaseVertex);
        public static void UnityEngine_Mesh__GetIndicesNonAllocImpl16(Mesh self, ushort[] values, int submesh, bool applyBaseVertex)
            => UnityEngine_Mesh__GetTrianglesNonAllocImpl16(self, values, submesh, applyBaseVertex);
        public static void UnityEngine_Mesh__GetTrianglesNonAllocImpl16(Mesh self, ushort[] values, int submesh, bool applyBaseVertex)
        {
            var s = Indices(self, submesh);
            for (int i = 0; i < s.Length && i < values.Length; i++) values[i] = (ushort)s[i];
        }
        /// <summary>Unity 6 added the mesh LOD (0: the mesh itself).</summary>
        public static uint UnityEngine_Mesh__GetTrianglesCountImpl(Mesh self, int submesh) => UnityEngine_Mesh__GetTrianglesCountImpl_Injected(Bind22.Ptr(self), submesh, 0);
        public static void UnityEngine_Mesh__SetIndicesImpl(Mesh self, int submesh, MeshTopology topology, IndexFormat indicesFormat, Array indices, int arrayStart, int arraySize, bool calculateBounds, int baseVertex)
            => UnityEngine_Mesh__SetIndicesImpl_Injected(Bind22.Ptr(self), submesh, topology, indicesFormat, indices, arrayStart, arraySize, calculateBounds, baseVertex, 0);

        /// <summary>Physics.Simulate(step): every stage (Unity 6 split the simulation into stages and options).</summary>
        public static void UnityEngine_Physics__Simulate_Internal_Injected(ref PhysicsScene physicsScene, float step)
            => U6_UnityEngine_Physics__Simulate_Internal_Injected(ref physicsScene, step, SimulationStage.All, SimulationOption.All);

        // ------------------------------------------------------------ VideoPlayer's URL (Unity 6's glue takes it as a span)

        /// <summary>VideoPlayer.url: setting one makes the player's source a URL, as in Unity.</summary>
        public static string UnityEngine_Video_VideoPlayer__get_url(UnityEngine.Video.VideoPlayer self) => (Objects.Of(self) as NVideoPlayer)?.Url ?? "";
        public static void UnityEngine_Video_VideoPlayer__set_url(UnityEngine.Video.VideoPlayer self, string value)
        {
            if (!(Objects.Of(self) is NVideoPlayer p)) return;
            p.Url = value ?? "";
            p.Source = UnityEngine.Video.VideoSource.Url;
            p.Time = 0;
        }

        // ------------------------------------------------------------ textures made at run time

        /// <summary>new Texture2D(...): a texture of that size and format (the cursor, keyboard lighting, render captures).</summary>
        public static bool UnityEngine_Texture2D__Internal_CreateImpl(Texture2D mono, int w, int h, int mipCount, GraphicsFormat format, TextureColorSpace colorSpace, TextureCreationFlags flags, IntPtr nativeTex, string mipmapLimitGroupName)
        {
            if (w <= 0 || h <= 0) return false;
            if (Objects.Of(mono) == null) Objects.Register(mono, new NAsset(), "");
            RuntimeTexture(mono, w, h, (int)TextureFormatOf(format));
            return true;
        }

        /// <summary>A graphics format's texture format (GraphicsFormatUtility.GetTextureFormat), for the formats run-time textures use.</summary>
        public static TextureFormat UnityEngine_Experimental_Rendering_GraphicsFormatUtility__GetTextureFormat_Native_GraphicsFormat(GraphicsFormat format) => TextureFormatOf(format);

        static TextureFormat TextureFormatOf(GraphicsFormat f) => f switch
        {
            GraphicsFormat.R8G8B8A8_UNorm or GraphicsFormat.R8G8B8A8_SRGB => TextureFormat.RGBA32,
            GraphicsFormat.B8G8R8A8_UNorm or GraphicsFormat.B8G8R8A8_SRGB => TextureFormat.BGRA32,
            GraphicsFormat.R8G8B8_UNorm or GraphicsFormat.R8G8B8_SRGB => TextureFormat.RGB24,
            GraphicsFormat.R8_UNorm or GraphicsFormat.R8_SRGB => TextureFormat.R8,
            GraphicsFormat.R5G6B5_UNormPack16 => TextureFormat.RGB565,
            GraphicsFormat.R16_SFloat => TextureFormat.RHalf,
            GraphicsFormat.R32_SFloat => TextureFormat.RFloat,
            GraphicsFormat.R16G16B16A16_SFloat => TextureFormat.RGBAHalf,
            GraphicsFormat.R32G32B32A32_SFloat => TextureFormat.RGBAFloat,
            GraphicsFormat.RGBA_DXT1_UNorm or GraphicsFormat.RGBA_DXT1_SRGB => TextureFormat.DXT1,
            GraphicsFormat.RGBA_DXT5_UNorm or GraphicsFormat.RGBA_DXT5_SRGB => TextureFormat.DXT5,
            _ => TextureFormat.RGBA32,
        };

        /// <summary>CommandBuffer.GetTemporaryRT: 2022's depth bits as Unity 6's depth-stencil format (0, 16, 24, 32).</summary>
        public static void UnityEngine_Rendering_CommandBuffer__GetTemporaryRT(CommandBuffer self, int nameID, int width, int height, int depthBuffer, FilterMode filter, GraphicsFormat format, int antiAliasing, bool enableRandomWrite, RenderTextureMemoryless memorylessMode, bool useDynamicScale)
        {
            var depth = depthBuffer <= 0 ? GraphicsFormat.None : depthBuffer <= 16 ? GraphicsFormat.D16_UNorm : depthBuffer <= 24 ? GraphicsFormat.D24_UNorm_S8_UInt : GraphicsFormat.D32_SFloat_S8_UInt;
            UnityEngine_Rendering_CommandBuffer__GetTemporaryRT_Injected(self == null ? IntPtr.Zero : self.m_Ptr, nameID, width, height, filter, format, depth, antiAliasing, enableRandomWrite, memorylessMode, useDynamicScale, ShadowSamplingMode.None);
        }
    }
}
