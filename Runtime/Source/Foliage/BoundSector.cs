using System;
using Unity.Jobs;
using UnityEngine;
using Unity.Mathematics;
using Unity.Collections;
using System.Runtime.CompilerServices;
using Unity.Collections.LowLevel.Unsafe;

namespace Landscape.FoliagePipeline
{
    [Serializable]
    public class BoundSector
    {
        public Aabb bound;
        public BoundSection[] sections;
        [NonSerialized]
        public NativeArray<float> viewDistances;
        [NonSerialized]
        public NativeArray<BoundSection> nativeSections;

        public BoundSector(in float3 terrainPosition, in Aabb terrainBound)
        {
            bound = new Aabb(terrainPosition + terrainBound.center, terrainBound.size);
        }

        public void BuildNativeCollection()
        {
            viewDistances = new NativeArray<float>(sections.Length, Allocator.Persistent);
            nativeSections = new NativeArray<BoundSection>(sections.Length, Allocator.Persistent);
            NativeArray<BoundSection>.Copy(sections, nativeSections);
        }

        public void ReleaseNativeCollection()
        {
            if (viewDistances.IsCreated) { viewDistances.Dispose(); }
            if (nativeSections.IsCreated) { nativeSections.Dispose(); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe JobHandle Cull(in float drawDistance, in float3 reach, in float4 viewOrigin, in FrustumPlane* planes)
        {
            var cullingJob = new SectionCullingJob();
            {
                cullingJob.reach = reach;
                cullingJob.planes = planes;
                cullingJob.viewOrigin = viewOrigin;
                cullingJob.viewDistances = viewDistances;
                cullingJob.cullDistance = drawDistance + (drawDistance * 0.5f);
                cullingJob.sectionBounds = (BoundSection*)nativeSections.GetUnsafePtr();
            }
            return cullingJob.Schedule(nativeSections.Length, 32);
        }

#if UNITY_EDITOR
        // A cell spans the ground its texels cover, including the height samples on its far edges.
        public void BuildSections(in int numSection, in float3 terrainPosition, TerrainData terrainData)
        {
            int texels = terrainData.heightmapResolution - 1;
            float3 cellSize = (float3)terrainData.size / numSection;
            sections = new BoundSection[numSection * numSection];
            for (int x = 0; x < numSection; ++x)
            {
                for (int y = 0; y < numSection; ++y)
                {
                    int2 cell = new int2(x, y);
                    int2 min = cell * texels / numSection;
                    int2 max = (((cell + 1) * texels) + numSection - 1) / numSection;
                    float[,] heights = terrainData.GetHeights(min.x, min.y, max.x - min.x + 1, max.y - min.y + 1);
                    float2 range = heights[0, 0];
                    foreach (float height in heights) { range = new float2(math.min(range.x, height), math.max(range.y, height)); }

                    range *= terrainData.size.y;
                    float3 center = new float3((x + 0.5f) * cellSize.x, (range.x + range.y) * 0.5f, (y + 0.5f) * cellSize.z);
                    float3 size = new float3(cellSize.x, math.max(range.y - range.x, 1f), cellSize.z);
                    sections[FoliageLogic.CellIndex(x, y, numSection)].boundBox = new Aabb(terrainPosition + center, size);
                }
            }
        }
#endif
    }
}
