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

        public BoundSector(in int numSection, in int sectorSize, in int sectionSize, in float3 sectorPivotPosition, in Aabb sectorBound, in bool needSections = true)
        {
            int sectorSizeHalf = sectorSize / 2;
            int sectionSizeHalf = sectionSize / 2;
            bound = new Aabb(new float3(sectorPivotPosition.x + sectorSizeHalf, sectorPivotPosition.y + (sectorBound.size.y * 0.5f), sectorPivotPosition.z + sectorSizeHalf), sectorBound.size);

            if (!needSections) { return; }
            sections = new BoundSection[numSection * numSection];
            for (int x = 0; x < numSection; ++x)
            {
                for (int y = 0; y < numSection; ++y)
                {
                    int sectionIndex = FoliageLogic.CellIndex(x, y, numSection);
                    float3 sectionPivotPosition = sectorPivotPosition + new float3(sectionSize * x, 0, sectionSize * y);
                    float3 sectionCenterPosition = sectionPivotPosition + new float3(sectionSizeHalf, 0, sectionSizeHalf);

                    sections[sectionIndex] = new BoundSection();
                    sections[sectionIndex].pivotPosition = sectionPivotPosition.xz;
                    sections[sectionIndex].boundBox = new Aabb(sectionCenterPosition, new float3(sectionSize, 1, sectionSize));
                }
            }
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
        public unsafe JobHandle Cull(in float drawDistance, in float4 viewOrigin, in FrustumPlane* planes)
        {
            var cullingJob = new SectionCullingJob();
            {
                cullingJob.planes = planes;
                cullingJob.viewOrigin = viewOrigin;
                cullingJob.viewDistances = viewDistances;
                cullingJob.cullDistance = drawDistance + (drawDistance * 0.5f);
                cullingJob.sectionBounds = (BoundSection*)nativeSections.GetUnsafePtr();
            }
            return cullingJob.Schedule(nativeSections.Length, 32);
        }

#if UNITY_EDITOR
        // The grass shader samples heights with bilinear filtering, so each cell also covers one height texel around it.
        public void BuildBounds(in int sectorSize, in int sectionSize, in float3 terrainPosition, TerrainData terrainData)
        {
            float3 size = new float3(sectionSize, 0f, sectionSize);
            for (int i = 0; i < sections.Length; ++i)
            {
                ref BoundSection section = ref sections[i];
                int2 texel = (int2)math.round(section.pivotPosition - terrainPosition.xz);
                int2 min = math.max(texel - 1, 0);
                int2 max = math.min(texel + sectionSize + 1, sectorSize);
                float[,] heights = terrainData.GetHeights(min.x, min.y, max.x - min.x + 1, max.y - min.y + 1);
                float2 range = heights[0, 0];
                foreach (float height in heights) { range = new float2(math.min(range.x, height), math.max(range.y, height)); }

                range = terrainPosition.y + (range * terrainData.size.y);
                float3 center = new float3(section.pivotPosition.x, (range.x + range.y) * 0.5f, section.pivotPosition.y) + (size * 0.5f);
                section.boundBox = new Aabb(center, new float3(sectionSize, math.max(range.y - range.x, 1f), sectionSize));
            }
        }
#endif
    }
}
