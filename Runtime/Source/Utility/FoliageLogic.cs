using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;

namespace Landscape.FoliagePipeline
{
    public enum LodBucket : byte
    {
        None = 0,
        Stable = 1,
        FadeOut = 2,
        FadeIn = 3
    }

    public struct DistanceFade
    {
        public int lod;
        public int fadeOutLod;
        public int fadeInLod;
        public float x;
    }

    public struct DrawRun
    {
        public int start;
        public int count;
    }

    public static class FoliageLogic
    {
        public const int VisibilityChunkWidth = 64;
        public const int LodBucketCount = 3;
        public const byte CellFrustum = 1;
        public const byte CellTerrain = 2;
        public const byte CellVisible = CellFrustum | CellTerrain;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int BucketSlot(in int lod, in LodBucket bucket)
        {
            return (lod * LodBucketCount) + (int)bucket - (int)LodBucket.Stable;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int CellIndex(int x, int y, int numSection)
        {
            return (x * numSection) + y;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int ScaleGrassCount(in byte density, in int scaleQ, in int x, in int y, in int grassIndex, in int layer)
        {
            if (scaleQ <= 0 || density == 0) { return 0; }
            if (scaleQ >= 65536) { return density; }
            int scaled = density * scaleQ;
            int whole = scaled >> 16;
            uint hash = (uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)grassIndex * 83492791u ^ (uint)layer * 2654435761u;
            hash ^= hash >> 16;
            hash *= 2246822519u;
            return whole + ((hash & 0xFFFFu) < (uint)(scaled & 0xFFFF) ? 1 : 0);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int CellFromLocal(float localX, float localZ, float sectionSize, int numSection)
        {
            int x = (int)Math.Floor(localX / sectionSize);
            int y = (int)Math.Floor(localZ / sectionSize);
            if (x < 0) { x = 0; }
            if (y < 0) { y = 0; }
            if (x >= numSection) { x = numSection - 1; }
            if (y >= numSection) { y = numSection - 1; }
            return CellIndex(x, y, numSection);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void PrefixOffsets(int[] counts, int[] offsets)
        {
            int running = 0;
            for (int i = 0; i < counts.Length; ++i)
            {
                int count = counts[i];
                if (count < 0) { count = 0; }
                offsets[i] = running;
                running += count;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int MergeVisibleRuns(int[] offsets, int[] counts, byte[] visible, int numSection, DrawRun[] runs)
        {
            int runCount = 0;
            int i = 0;
            int n = counts.Length;
            while (i < n)
            {
                while (i < n && !IsRunStart(visible[i], counts[i])) { ++i; }
                if (i >= n) { break; }

                int first = i;
                int last = i;
                int j = i + 1;
                while (j < n)
                {
                    if (numSection > 0 && (j % numSection) == 0) { break; }
                    if (counts[j] == 0) { ++j; continue; }
                    if (visible[j] != 0) { last = j; ++j; continue; }
                    break;
                }

                runs[runCount].start = offsets[first];
                runs[runCount].count = (offsets[last] + counts[last]) - offsets[first];
                ++runCount;
                i = j;
            }
            return runCount;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsRunStart(byte visible, int count)
        {
            return visible != 0 && count > 0;
        }

        public const float DistanceFadeSnap = 0.02f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ClampFadeWidth(in float fadeWidth)
        {
            if (fadeWidth < 0.0001f) { return 0.0001f; }
            if (fadeWidth > 0.9999f) { return 0.9999f; }
            return fadeWidth;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float DistanceLodFarEdge(in float nextScreenSize)
        {
            float half = nextScreenSize * 0.5f;
            return half * half;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static DistanceFade ClassifyDistanceLodAt(in float screenRadiusSqr, in NativeArray<float> lodScreenSizes, in float fadeWidth, in int ditherEnabled, in int lod)
        {
            DistanceFade result = default;
            result.lod = -1;
            result.fadeOutLod = -1;
            result.fadeInLod = -1;
            int count = lodScreenSizes.Length;
            if (lod < 0 || lod >= count) { return result; }
            if (lod >= count - 1)
            {
                result.lod = lod;
                return result;
            }
            result.lod = lod;
            float far = DistanceLodFarEdge(lodScreenSizes[lod + 1]);
            float near = lod == 0 ? 1f : DistanceLodFarEdge(lodScreenSizes[lod]);
            if (ditherEnabled == 0 || near <= far) { return result; }

            float band = far + (ClampFadeWidth(fadeWidth) * (near - far));
            if (screenRadiusSqr >= band) { return result; }
            if (screenRadiusSqr < far)
            {
                result.lod = lod + 1;
                return result;
            }

            float invFar = math.rsqrt(math.max(far, 1e-8f));
            float invBand = math.rsqrt(math.max(band, 1e-8f));
            float denom = invFar - invBand;
            float x = denom != 0f ? (invFar - math.rsqrt(math.max(screenRadiusSqr, 1e-8f))) / denom : 0f;
            x = math.saturate(x);
            if (x >= 1f - DistanceFadeSnap) { return result; }
            if (x <= DistanceFadeSnap)
            {
                result.lod = lod + 1;
                return result;
            }

            result.lod = -1;
            result.fadeOutLod = lod;
            result.fadeInLod = lod + 1;
            result.x = x;
            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int ComputeLodIndex(float screenRadiusSqr, NativeArray<float> lodScreenSizes)
        {
            int last = lodScreenSizes.Length - 1;
            for (int lodIndex = last; lodIndex >= 1; --lodIndex)
            {
                float threshold = lodScreenSizes[lodIndex] * 0.5f;
                if ((threshold * threshold) >= screenRadiusSqr) { return lodIndex; }
            }
            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int ComputeLodIndexHysteresis(float screenRadiusSqr, NativeArray<float> lodScreenSizes, int previousLod, float ratio)
        {
            int raw = ComputeLodIndex(screenRadiusSqr, lodScreenSizes);
            if (previousLod < 0 || previousLod >= lodScreenSizes.Length) { return raw; }

            ratio = math.clamp(ratio, 0f, 0.49f);
            if (raw > previousLod)
            {
                for (int lod = previousLod + 1; lod <= raw; ++lod)
                {
                    float edge = lodScreenSizes[lod] * 0.5f * (1f - ratio);
                    if (screenRadiusSqr > edge * edge) { return lod - 1; }
                }
            }
            else
            {
                for (int lod = previousLod; lod > raw; --lod)
                {
                    float edge = lodScreenSizes[lod] * 0.5f * (1f + ratio);
                    if (screenRadiusSqr < edge * edge) { return lod; }
                }
            }
            return raw;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool ViewDiscontinuous(float3 previousOrigin, float3 origin, float4x4 previousProj, float4x4 matrixProj, float cullDistance)
        {
            float teleport = math.clamp(cullDistance * 0.25f, 1f, 8f);
            if (math.distancesq(previousOrigin, origin) > teleport * teleport) { return true; }
            float4x4 delta = previousProj - matrixProj;
            return math.cmax(math.abs(delta.c0)) > 0.1f ||
                   math.cmax(math.abs(delta.c1)) > 0.1f ||
                   math.cmax(math.abs(delta.c2)) > 0.1f ||
                   math.cmax(math.abs(delta.c3)) > 0.1f;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Morton2(uint x, uint z)
        {
            return Part1By1(x) | (Part1By1(z) << 1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint MortonFromLocal(float localX, float localZ, float worldSize)
        {
            float w = worldSize > 0.0001f ? worldSize : 1f;
            int qx = (int)((localX / w) * 65535f);
            int qz = (int)((localZ / w) * 65535f);
            if (qx < 0) { qx = 0; }
            if (qz < 0) { qz = 0; }
            if (qx > 65535) { qx = 65535; }
            if (qz > 65535) { qz = 65535; }
            return Morton2((uint)qx, (uint)qz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static uint Part1By1(uint n)
        {
            n &= 0x0000ffff;
            n = (n | (n << 8)) & 0x00FF00FF;
            n = (n | (n << 4)) & 0x0F0F0F0F;
            n = (n | (n << 2)) & 0x33333333;
            n = (n | (n << 1)) & 0x55555555;
            return n;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SortIndicesByKey(uint[] keys, int[] indices, int length)
        {
            for (int start = (length >> 1) - 1; start >= 0; --start)
            {
                SiftKey(keys, indices, start, length);
            }
            for (int end = length - 1; end > 0; --end)
            {
                int tmp = indices[0];
                indices[0] = indices[end];
                indices[end] = tmp;
                SiftKey(keys, indices, 0, end);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void SiftKey(uint[] keys, int[] indices, int root, int length)
        {
            while (true)
            {
                int left = (root << 1) + 1;
                if (left >= length) { return; }
                int max = left;
                int right = left + 1;
                if (right < length && keys[indices[right]] > keys[indices[left]])
                {
                    max = right;
                }
                if (keys[indices[max]] <= keys[indices[root]]) { return; }
                int tmp = indices[root];
                indices[root] = indices[max];
                indices[max] = tmp;
                root = max;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int VisibilityChunkCount(int instanceCount)
        {
            if (instanceCount <= 0) { return 0; }
            return (instanceCount + VisibilityChunkWidth - 1) / VisibilityChunkWidth;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int PopCount(ulong value)
        {
            value = value - ((value >> 1) & 0x5555555555555555UL);
            value = (value & 0x3333333333333333UL) + ((value >> 2) & 0x3333333333333333UL);
            value = (value + (value >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((value * 0x0101010101010101UL) >> 56);
        }
    }
}
