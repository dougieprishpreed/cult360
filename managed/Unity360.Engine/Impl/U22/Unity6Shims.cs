// Unity 6 types the shared Unity 6 glue (U6*.cs) names, which Unity 2022.3's assemblies don't have. They let that
// glue compile unchanged in a Unity 2022.3 port: its methods are reached only through the 2022 adapters
// (Impl/U22/Adapters22.g.cs), which build these values from the 2022 arguments (Bind22).
#pragma warning disable CS0169, CS0649
namespace UnityEngine.Bindings
{
    /// <summary>Unity 6's string/array argument: a pointer and a length (begin 0 = null, 1 = empty).</summary>
    public unsafe struct ManagedSpanWrapper
    {
        public void* begin;
        public int length;
        public ManagedSpanWrapper(void* begin, int length) { this.begin = begin; this.length = length; }
    }

    /// <summary>Unity 6's array result: the engine's data and how the caller takes it.</summary>
    public unsafe struct BlittableArrayWrapper
    {
        public enum UpdateFlags { NoUpdateNeeded, SizeChanged, DataIsNativePointer, DataIsNativeOwnedMemory, DataIsEmpty, DataIsNull }
        public void* data;
        public int size;
        public UpdateFlags updateFlags;
        public BlittableArrayWrapper(void* data, int size) { this.data = data; this.size = size; updateFlags = UpdateFlags.NoUpdateNeeded; }
    }
}

namespace UnityEngine
{
    /// <summary>Unity 6's object id (an instance id in 2022).</summary>
    public struct EntityId
    {
        int id;
        public static explicit operator int(EntityId e) => e.id;
        public static implicit operator EntityId(int id) => new EntityId { id = id };
    }

    public enum SimulationStage { None = 0, PrepareSimulation = 1, RunSimulation = 2, PublishSimulationResults = 4, All = 7 }
    public enum SimulationOption { None = 0, SyncTransforms = 1, IgnoreEmptyScenes = 2, All = 3 }
}

namespace UnityEngine.Experimental.Rendering
{
    public enum GraphicsFormatUsage { None = 0, Sample = 1, Linear = 2, Sparse = 4, Render = 16, Blend = 32, GetPixels = 64, SetPixels = 128, SetPixels32 = 256, ReadPixels = 512, LoadStore = 1024, MSAA2x = 2048, MSAA4x = 4096, MSAA8x = 8192, StencilSampling = 65536 }
}

namespace Unity.IntegerTime
{
    public struct RationalTime
    {
        public struct TicksPerSecond
        {
            public uint Numerator, Denominator;
            public TicksPerSecond(uint num, uint den = 1) { Numerator = num; Denominator = den; }
        }
        public long Count;
        public TicksPerSecond Ticks;
        public RationalTime(long count, TicksPerSecond ticks) { Count = count; Ticks = ticks; }
    }
}
