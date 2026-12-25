using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Landscape.FoliagePipeline
{
    internal struct TreeDraw
    {
        public int species;
        public int lod;
        public int submesh;
        public LodBucket bucket;
        public int segment;
        public int firstCount;
        public int lastCount;
    }

    // Candidates of every species on one Terrain, ordered species, cell, Morton. Chunks stay inside a species and may cross cells.
    internal class TreeFieldData
    {
        public NativeArray<TreeElement> elements;
        public NativeArray<int> instanceCell;
        public NativeArray<TreeChunk> chunks;
        public NativeArray<Aabb> cells;
        public NativeArray<TreeSpecies> species;
        public NativeArray<float> lodScreenSizes;
        public NativeArray<float> heights;
        public readonly int heightRes;
        public readonly float3 terrainPosition;
        public readonly float3 terrainSize;
        public int countsPerView;
        public int segmentsPerView;
        public TreeDraw[] draws;

        private readonly List<TreeChunk> m_BuildChunks = new List<TreeChunk>(256);
        private readonly List<int3> m_BuildCells = new List<int3>(256);
        private NativeArray<TreeSource> m_Sources;
        private NativeArray<int3> m_CellRanges;
        private int m_InstanceCount;

        public TreeFieldData(in int speciesCount, float[] heights, in int heightRes, in float3 terrainPosition, in float3 terrainSize)
        {
            this.heightRes = heightRes;
            this.terrainPosition = terrainPosition;
            this.terrainSize = terrainSize;
            this.heights = new NativeArray<float>(heights, Allocator.Persistent);
            species = new NativeArray<TreeSpecies>(speciesCount, Allocator.Persistent);
            lodScreenSizes = new NativeArray<float>(speciesCount * FoliageLogic.MaxTreeLod, Allocator.Persistent);
            m_Sources = new NativeArray<TreeSource>(speciesCount, Allocator.Persistent);
        }

        // The view's memory is read by the build jobs, so it must outlive them.
        public unsafe void AddSpecies(in int index, in TreeAssetView view, in Aabb bound, MeshLodInfo[] lodInfos, in uint ditherMask)
        {
            int chunkCount = FoliageLogic.VisibilityChunkCount(view.instanceCount);
            long chunkBytes = FoliageLogic.VisibilityChunkWidth * (long)sizeof(TreeElement);
            long maxChunkCount = math.min(FoliageLogic.MaxTreeChunk, SystemInfo.maxGraphicsBufferSize / chunkBytes);
            if (m_BuildChunks.Count + chunkCount > maxChunkCount)
            {
                throw new InvalidOperationException("Tree species " + index + " exceeds the " + maxChunkCount + " chunks one Terrain can hold on this device.");
            }
            TreeSpecies tree;
            tree.bound = bound;
            tree.lodCount = lodInfos.Length;
            tree.ditherMask = ditherMask;
            tree.firstChunk = m_BuildChunks.Count;
            tree.chunkCount = chunkCount;
            tree.firstCount = countsPerView;
            tree.firstSegment = segmentsPerView;
            species[index] = tree;
            for (int lod = 0; lod < lodInfos.Length; ++lod) { lodScreenSizes[(index * FoliageLogic.MaxTreeLod) + lod] = lodInfos[lod].screenSize; }
            countsPerView += tree.lodCount * FoliageLogic.LodBucketCount * chunkCount;
            segmentsPerView += tree.lodCount * FoliageLogic.LodBucketCount;

            TreeSource source;
            source.transforms = view.transforms;
            source.first = m_InstanceCount;
            m_Sources[index] = source;
            for (int first = 0; first < view.instanceCount; first += FoliageLogic.VisibilityChunkWidth)
            {
                TreeChunk chunk = default;
                chunk.first = m_InstanceCount + first;
                chunk.speciesCount = index | (math.min(FoliageLogic.VisibilityChunkWidth, view.instanceCount - first) << 16);
                m_BuildChunks.Add(chunk);
            }
            for (int cell = 0; cell < view.cellCount; ++cell)
            {
                m_BuildCells.Add(new int3(m_InstanceCount, view.cellCounts[cell], index));
                m_InstanceCount += view.cellCounts[cell];
            }
        }

        public JobHandle ScheduleBuild()
        {
            elements = new NativeArray<TreeElement>(m_InstanceCount, Allocator.Persistent);
            instanceCell = new NativeArray<int>(m_InstanceCount, Allocator.Persistent);
            chunks = new NativeArray<TreeChunk>(m_BuildChunks.ToArray(), Allocator.Persistent);
            cells = new NativeArray<Aabb>(m_BuildCells.Count, Allocator.Persistent);
            m_CellRanges = new NativeArray<int3>(m_BuildCells.ToArray(), Allocator.Persistent);

            var chunkJob = new TreeBuildChunksJob();
            {
                chunkJob.sources = m_Sources;
                chunkJob.species = species;
                chunkJob.chunks = chunks;
                chunkJob.elements = elements;
            }
            JobHandle handle = chunkJob.Schedule(chunks.Length, 16);
            var cellJob = new TreeBuildCellsJob();
            {
                cellJob.cellRanges = m_CellRanges;
                cellJob.species = species;
                cellJob.elements = elements;
                cellJob.cells = cells;
                cellJob.instanceCell = instanceCell;
            }
            return cellJob.Schedule(cells.Length, 4, handle);
        }

        // Called once the build jobs are complete.
        public void ReleaseBuild()
        {
            m_BuildChunks.Clear();
            m_BuildCells.Clear();
            m_Sources.Dispose();
            m_CellRanges.Dispose();
        }

        public void Release()
        {
            elements.Dispose();
            instanceCell.Dispose();
            chunks.Dispose();
            cells.Dispose();
            species.Dispose();
            lodScreenSizes.Dispose();
            heights.Dispose();
        }
    }
}
