using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;

namespace Landscape.FoliagePipeline
{
    public enum LodBucket
    {
        Stable = 0,
        Fade = 1
    }

    public struct DrawRun
    {
        public int start;
        public int count;
    }

    public static class FoliageLogic
    {
        public const int VisibilityChunkWidth = 64;
        public const int LodBucketCount = 2;
        public const int MaxTreeLod = 8;
        public const int MaxTreeView = 5;
        public const int MaxTreeChunk = 65535;
        public const uint TreeViewMask = (1u << MaxTreeView) - 1u;
        public const uint TreeChunkActive = 0x80u;
        public const uint TreeEntryIndex = 0x7FFFFFu;
        public const uint TreeEntrySide = 0x800000u;
        public const byte CellFrustum = 1;
        public const byte CellTerrain = 2;
        public const byte CellVisible = CellFrustum | CellTerrain;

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

        // Bit 0 of a cell's layers selects its lasting instances and bit 1 its fading ones. Runs cover exactly those;
        // offsets are packed, so empty cells never split a run.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int MergeVisibleRuns(in GrassPageLayout page, int[] offsets, int[] counts, byte[] cellLayers, DrawRun[] runs)
        {
            int runCount = 0;
            int end = -1;
            int cellCount = page.cellCount;
            for (int i = 0; i < counts.Length; ++i)
            {
                if (counts[i] == 0) { continue; }
                int layer = i / cellCount;
                int2 cell = page.Cell(i - (layer * cellCount));
                if ((cellLayers[CellIndex(cell.x, cell.y, page.numSection)] & (1 << layer)) == 0) { continue; }
                if (offsets[i] != end)
                {
                    runs[runCount].start = offsets[i];
                    runs[runCount].count = 0;
                    ++runCount;
                }
                runs[runCount - 1].count += counts[i];
                end = offsets[i] + counts[i];
            }
            return runCount;
        }

        // Matches PerVertexFade: past x + y nothing is left to draw, past z + w only the lasting layer is.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static byte GrassCellLayers(in float distance, in float4 fadeDistance)
        {
            if (distance >= fadeDistance.x + fadeDistance.y) { return 0; }
            return (byte)(distance >= fadeDistance.z + fadeDistance.w ? 1 : 3);
        }

        // Receivers sample the first cascade whose sphere holds them. A caster box matters to a cascade when its shadow
        // reaches that sphere and does not lie wholly inside a nearer one.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool CascadeOwnsBox(in Aabb box, in float4x4 spheres, in int cascade)
        {
            if (math.lengthsq(math.max(math.abs(spheres[cascade].xyz - box.center) - box.extents, 0f)) > spheres[cascade].w * spheres[cascade].w) { return false; }
            for (int i = 0; i < cascade; ++i)
            {
                if (math.lengthsq(math.abs(spheres[i].xyz - box.center) + box.extents) <= spheres[i].w * spheres[i].w) { return false; }
            }
            return true;
        }

        public const float DistanceFadeSnap = 0.02f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float ClampFadeWidth(in float fadeWidth)
        {
            if (fadeWidth < 0.0001f) { return 0.0001f; }
            if (fadeWidth > 0.9999f) { return 0.9999f; }
            return fadeWidth;
        }

        // A zero weight would make both sides of a fade discard, so a pair never stores one.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint QuantizeFadeWeight(in float weight)
        {
            return math.clamp((uint)((weight * 255f) + 0.5f), 1u, 255u);
        }

        // hold 0-3, now 4-7, stable 8-11 (15 is none), views 12-16, distance weight 24-31.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackLodState(in int hold, in int now, in int stable, in uint views, in uint weight)
        {
            return ((uint)hold & 15u) | (((uint)now & 15u) << 4) | (((uint)stable & 15u) << 8) | (views << 12) | (weight << 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int LodHold(in uint state) { return LodField(state, 0); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int LodNow(in uint state) { return LodField(state, 4); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int LodStable(in uint state) { return LodField(state, 8); }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint LodViews(in uint state) { return (state >> 12) & TreeViewMask; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int LodField(in uint state, in int shift)
        {
            int value = (int)((state >> shift) & 15u);
            return value == 15 ? -1 : value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint CommitLodState(in uint state)
        {
            int now = LodNow(state);
            return PackLodState(now, now, now >= 0 ? now : LodStable(state), LodViews(state), state >> 24);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool FadePair(in int hold, in int now, in uint ditherMask)
        {
            return hold >= 0 && now >= 0 && math.abs(hold - now) == 1 && ((ditherMask >> hold) & (ditherMask >> now) & 1u) != 0u;
        }

        // Splits one chunk into {lod, bucket} masks and view masks; a bucket of a view is the AND of the two.
        public static unsafe void GatherTreeMasks(in TreeChunk chunk, in uint ditherMask, in bool fading, uint* lodState, ulong* lodMasks, ulong* viewMasks)
        {
            for (int i = 0; i < MaxTreeLod * LodBucketCount; ++i) { lodMasks[i] = 0; }
            for (int i = 0; i < MaxTreeView; ++i) { viewMasks[i] = 0; }
            for (int lane = 0; lane < chunk.count; ++lane)
            {
                uint state = lodState[chunk.first + lane];
                int now = LodNow(state);
                if (now < 0) { continue; }
                ulong bit = 1UL << lane;
                int hold = LodHold(state);
                if (fading && FadePair(hold, now, ditherMask))
                {
                    lodMasks[(hold * LodBucketCount) + (int)LodBucket.Fade] |= bit;
                    lodMasks[(now * LodBucketCount) + (int)LodBucket.Fade] |= bit;
                }
                else { lodMasks[(now * LodBucketCount) + (int)LodBucket.Stable] |= bit; }
                for (int view = 0; view < MaxTreeView; ++view)
                {
                    if ((state & (0x1000u << view)) != 0) { viewMasks[view] |= bit; }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe int ComputeLodIndex(in float screenRadiusSqr, float* lodScreenSizes, in int lodCount)
        {
            for (int lodIndex = lodCount - 1; lodIndex >= 1; --lodIndex)
            {
                float threshold = lodScreenSizes[lodIndex] * 0.5f;
                if ((threshold * threshold) >= screenRadiusSqr) { return lodIndex; }
            }
            return 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe int ComputeLodIndexHysteresis(in float screenRadiusSqr, float* lodScreenSizes, in int lodCount, in int previousLod, in float ratio)
        {
            int raw = ComputeLodIndex(screenRadiusSqr, lodScreenSizes, lodCount);
            if (previousLod < 0) { return raw; }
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

        // Returns the outgoing LOD and writes the incoming one; equal values mean no fade.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static unsafe int ComputeDistanceLod(in float screenRadiusSqr, float* lodScreenSizes, in int lodCount, in uint ditherMask, in float fadeWidth, out int now, out uint weight)
        {
            int hold = ComputeLodIndex(screenRadiusSqr, lodScreenSizes, lodCount);
            now = hold;
            weight = 0;
            if (hold + 1 >= lodCount || ((ditherMask >> hold) & 3u) != 3u) { return hold; }
            float far = Geometry.Squared(lodScreenSizes[hold + 1] * 0.5f);
            float near = hold == 0 ? 1f : Geometry.Squared(lodScreenSizes[hold] * 0.5f);
            float band = far + (fadeWidth * (near - far));
            if (near <= far || screenRadiusSqr >= band) { return hold; }
            float invFar = math.rsqrt(math.max(far, 1e-8f));
            float denominator = invFar - math.rsqrt(math.max(band, 1e-8f));
            float x = denominator != 0f ? math.saturate((invFar - math.rsqrt(math.max(screenRadiusSqr, 1e-8f))) / denominator) : 0f;
            if (x <= DistanceFadeSnap) { ++hold; }
            if (x < 1f - DistanceFadeSnap) { ++now; }
            weight = QuantizeFadeWeight(x);
            return hold;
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
        public static int VisibilityChunkCount(int instanceCount)
        {
            if (instanceCount <= 0) { return 0; }
            return (instanceCount + VisibilityChunkWidth - 1) / VisibilityChunkWidth;
        }
    }
}
