using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;

namespace Unity360.Engine
{
    // UnsafeUtility's memory calls (NativeArray, NativeList and the packages' jobs allocate through them). Run 12:
    // MallocTracked was missing, so every NativeArray had no buffer and its first write threw (SpriteShapeController's
    // GetShapeControlPoints in Game Biome Intro). Blocks come from the native heap, aligned as asked. Allocator.Temp
    // blocks are Unity's frame scratch, freed at the frame's end whether disposed or not: the ones still live are freed
    // when the next frame starts (UnsafeMemory.FrameEnd, PlayerLoop.Frame).
    public static unsafe partial class Icalls
    {
        public static void* Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MallocTracked(long size, int alignment, Allocator allocator, int callstacksToSkip)
            => UnsafeMemory.Alloc(size, alignment, allocator);
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__FreeTracked(void* memory, Allocator allocator) => UnsafeMemory.Free(memory, allocator);
        public static void* Unity_Collections_LowLevel_Unsafe_UnsafeUtility__Malloc(long size, int alignment, Allocator allocator)
            => UnsafeMemory.Alloc(size, alignment, allocator);
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__Free(void* memory, Allocator allocator) => UnsafeMemory.Free(memory, allocator);
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemCpy(void* destination, void* source, long size)
            => Buffer.MemoryCopy(source, destination, size, size);
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemMove(void* destination, void* source, long size)
            => Buffer.MemoryCopy(source, destination, size, size);
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemSet(void* destination, byte value, long size)
            => NativeMemory.Fill(destination, (nuint)size, value);
        public static int Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemCmp(void* ptr1, void* ptr2, long size)
        {
            byte* a = (byte*)ptr1, b = (byte*)ptr2;
            for (long i = 0; i < size; i++)
                if (a[i] != b[i]) return a[i] < b[i] ? -1 : 1;
            return 0;
        }
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemCpyReplicate(void* destination, void* source, int size, int count)
        {
            byte* d = (byte*)destination;
            for (int i = 0; i < count; i++, d += size) Buffer.MemoryCopy(source, d, size, size);
        }
        public static void Unity_Collections_LowLevel_Unsafe_UnsafeUtility__MemCpyStride(void* destination, int destinationStride, void* source, int sourceStride, int elementSize, int count)
        {
            byte* d = (byte*)destination, s = (byte*)source;
            for (int i = 0; i < count; i++, d += destinationStride, s += sourceStride) Buffer.MemoryCopy(s, d, elementSize, elementSize);
        }
    }

    public static unsafe class UnsafeMemory
    {
        static readonly HashSet<IntPtr> temp = new HashSet<IntPtr>();
        static readonly List<IntPtr> ending = new List<IntPtr>();
        /// <summary>Blocks allocated and live (all allocators), for the logs.</summary>
        public static int Live;

        public static void* Alloc(long size, int alignment, Allocator allocator)
        {
            if (allocator == Allocator.None || allocator == Allocator.Invalid || size < 0) return null;
            nuint align = (nuint)Math.Max(sizeof(void*), alignment);
            if ((align & (align - 1)) != 0) align = 16;
            void* p = NativeMemory.AlignedAlloc((nuint)Math.Max(1, size), align);
            if (p == null) return null;
            Live++;
            if (allocator == Allocator.Temp) temp.Add((IntPtr)p);
            return p;
        }

        public static void Free(void* memory, Allocator allocator)
        {
            if (memory == null) return;
            if (allocator == Allocator.Temp && !temp.Remove((IntPtr)memory)) return;   // freed at a frame's end already
            NativeMemory.AlignedFree(memory);
            Live--;
        }

        /// <summary>A frame ended (PlayerLoop.Frame, as the next starts): the Temp blocks still live are freed.</summary>
        public static void FrameEnd()
        {
            if (temp.Count == 0) return;
            ending.Clear();
            ending.AddRange(temp);
            temp.Clear();
            foreach (var p in ending) { NativeMemory.AlignedFree((void*)p); Live--; }
        }
    }
}
