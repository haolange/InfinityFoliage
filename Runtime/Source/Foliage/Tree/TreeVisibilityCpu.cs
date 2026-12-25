using System;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Landscape.FoliagePipeline
{
    internal class TreeCpuView
    {
        public NativeArray<uint> lodState;
        public NativeArray<byte> chunkViews;
        public NativeArray<TreeFade> fades;
        public NativeArray<int> counts;

        public TreeCpuView(TreeFieldData data)
        {
            lodState = new NativeArray<uint>(data.elements.Length, Allocator.Persistent);
            chunkViews = new NativeArray<byte>(data.chunks.Length, Allocator.Persistent);
            fades = new NativeArray<TreeFade>(data.species.Length, Allocator.Persistent);
        }

        public void Dispose()
        {
            lodState.Dispose();
            chunkViews.Dispose();
            fades.Dispose();
            if (counts.IsCreated) { counts.Dispose(); }
        }
    }

    internal class TreeVisibilityCpu
    {
        private readonly TreeFieldData m_Data;
        private NativeArray<byte> m_CellFlags;
        private NativeArray<byte> m_ChunkChanges;
        private NativeArray<int> m_Offsets;
        private NativeArray<int2> m_Segments;
        private NativeArray<uint> m_Arena;
        private int[] m_SegmentOffsets;
        private int m_ViewCapacity;

        public ComputeBuffer arenaBuffer;
        public ComputeBuffer offsetBuffer;

        public NativeArray<byte> cellFlags { get { return m_CellFlags; } }
        public NativeArray<uint> arena { get { return m_Arena; } }

        public TreeVisibilityCpu(TreeFieldData data)
        {
            m_Data = data;
            m_CellFlags = new NativeArray<byte>(data.cells.Length, Allocator.Persistent);
            m_ChunkChanges = new NativeArray<byte>(data.chunks.Length, Allocator.Persistent);
        }

        void EnsureViews(TreeCpuView view, in int viewCount)
        {
            int required = viewCount * m_Data.countsPerView;
            if (!view.counts.IsCreated || view.counts.Length < required)
            {
                if (view.counts.IsCreated) { view.counts.Dispose(); }
                view.counts = new NativeArray<int>(required, Allocator.Persistent);
            }
            if (m_ViewCapacity >= viewCount) { return; }
            ReleaseScratch();
            m_ViewCapacity = viewCount;
            m_Offsets = new NativeArray<int>(required, Allocator.Persistent);
            m_Segments = new NativeArray<int2>(viewCount * m_Data.segmentsPerView, Allocator.Persistent);
            m_Arena = new NativeArray<uint>(viewCount * m_Data.elements.Length * FoliageLogic.LodBucketCount, Allocator.Persistent);
            m_SegmentOffsets = new int[m_Segments.Length];
        }

        public unsafe JobHandle Cull(TreeView treeView, in FoliageView view, in TreeViewSettings settings)
        {
            TreeCpuView history = treeView.cpu;
            EnsureViews(history, treeView.viewCount);
            bool distanceMode = settings.fadeMode == TreeLodFadeMode.Distance;
            float4 lodView = Geometry.GetLodView(view.origin, view.lodProjection);
            for (int i = 0; i < history.fades.Length; ++i)
            {
                TreeFade fade = history.fades[i];
                if (treeView.reset || distanceMode || !settings.allowFade)
                {
                    fade.hold = lodView;
                    fade.now = lodView;
                    fade.alpha = 1f;
                    fade.fading = 0;
                }
                else if (treeView.advance && fade.fading == 0)
                {
                    fade.hold = fade.now;
                    fade.now = lodView;
                }
                history.fades[i] = fade;
            }

            var cellJob = new TreeCullCellsJob();
            {
                cellJob.planes = view.planes;
                cellJob.planeCount = view.planeCount;
                cellJob.maxDistance = settings.cullDistance;
                cellJob.viewOrigin = view.origin;
                cellJob.heightRes = (settings.occlusion & TreeOcclusionMode.Terrain) != 0 ? m_Data.heightRes : 0;
                cellJob.terrainPos = m_Data.terrainPosition;
                cellJob.terrainSize = m_Data.terrainSize;
                cellJob.cells = m_Data.cells;
                cellJob.heights = m_Data.heights;
                cellJob.cellFlags = m_CellFlags;
            }
            JobHandle handle = cellJob.Schedule(m_Data.cells.Length, 16);

            var chunkJob = new TreeCullChunksJob();
            {
                chunkJob.planes = view.planes;
                chunkJob.planeCount = view.planeCount;
                chunkJob.shadowPlanes = view.shadowPlanes;
                chunkJob.shadowPlaneCounts = view.shadowPlaneCounts;
                chunkJob.maxDistance = settings.cullDistance;
                chunkJob.viewOrigin = view.origin;
                chunkJob.lodHysteresis = treeView.reset ? 0f : math.clamp(settings.lodHysteresis, 0f, 0.49f);
                chunkJob.fadeWidth = FoliageLogic.ClampFadeWidth(settings.fadeWidth);
                chunkJob.distanceMode = distanceMode;
                chunkJob.allowFade = settings.allowFade;
                chunkJob.reset = treeView.reset;
                chunkJob.activateAll = treeView.activateAll;
                chunkJob.chunks = m_Data.chunks;
                chunkJob.species = m_Data.species;
                chunkJob.elements = m_Data.elements;
                chunkJob.instanceCell = m_Data.instanceCell;
                chunkJob.lodScreenSizes = m_Data.lodScreenSizes;
                chunkJob.cellFlags = m_CellFlags;
                chunkJob.fades = history.fades;
                chunkJob.chunkViews = history.chunkViews;
                chunkJob.chunkChanges = m_ChunkChanges;
                chunkJob.lodState = history.lodState;
            }
            handle = chunkJob.Schedule(m_Data.chunks.Length, 8, handle);

            var advanceJob = new TreeAdvanceFadeJob();
            {
                advanceJob.commitAll = treeView.reset || distanceMode || !settings.allowFade;
                advanceJob.advance = treeView.advance;
                advanceJob.step = settings.deltaTime / math.max(settings.fadeDuration, 0.0001f);
                advanceJob.species = m_Data.species;
                advanceJob.chunkChanges = m_ChunkChanges;
                advanceJob.fades = history.fades;
            }
            handle = advanceJob.Schedule(handle);

            var emitJob = new TreeEmitCountsJob();
            {
                emitJob.viewCount = treeView.viewCount;
                emitJob.countsPerView = m_Data.countsPerView;
                emitJob.distanceMode = distanceMode;
                emitJob.allowFade = settings.allowFade;
                emitJob.chunks = m_Data.chunks;
                emitJob.species = m_Data.species;
                emitJob.fades = history.fades;
                emitJob.chunkViews = history.chunkViews;
                emitJob.lodState = history.lodState;
                emitJob.counts = history.counts;
            }
            handle = emitJob.Schedule(m_Data.chunks.Length, 16, handle);

            var prefixJob = new TreePrefixJob();
            {
                prefixJob.viewCount = treeView.viewCount;
                prefixJob.species = m_Data.species;
                prefixJob.counts = history.counts;
                prefixJob.offsets = m_Offsets;
                prefixJob.segments = m_Segments;
            }
            handle = prefixJob.Schedule(handle);

            var compactJob = new TreeCompactJob();
            {
                compactJob.viewCount = treeView.viewCount;
                compactJob.countsPerView = m_Data.countsPerView;
                compactJob.distanceMode = distanceMode;
                compactJob.allowFade = settings.allowFade;
                compactJob.chunks = m_Data.chunks;
                compactJob.species = m_Data.species;
                compactJob.fades = history.fades;
                compactJob.chunkViews = history.chunkViews;
                compactJob.lodState = history.lodState;
                compactJob.offsets = m_Offsets;
                compactJob.arena = m_Arena;
            }
            return compactJob.Schedule(m_Data.chunks.Length, 16, handle);
        }

        public void Pack(CommandBuffer cmdBuffer, in int viewCount)
        {
            int segmentCount = viewCount * m_Data.segmentsPerView;
            for (int i = 0; i < segmentCount; ++i) { m_SegmentOffsets[i] = m_Segments[i].x; }
            if (offsetBuffer == null || offsetBuffer.count < m_Segments.Length)
            {
                offsetBuffer?.Dispose();
                offsetBuffer = new ComputeBuffer(m_Segments.Length, sizeof(int));
            }
            int total = math.csum(m_Segments[segmentCount - 1]);
            if (arenaBuffer == null || arenaBuffer.count < total)
            {
                arenaBuffer?.Dispose();
                arenaBuffer = new ComputeBuffer(math.max(64, math.ceilpow2(total)), sizeof(uint));
            }
            if (total == 0) { return; }
            cmdBuffer.SetBufferData(offsetBuffer, m_SegmentOffsets, 0, 0, segmentCount);
            cmdBuffer.SetBufferData(arenaBuffer, m_Arena, 0, 0, total);
        }

        // x is the first arena entry of the segment, y is its length.
        public int2 Segment(in int viewIndex, in int segment)
        {
            return m_Segments[(viewIndex * m_Data.segmentsPerView) + segment];
        }

        void ReleaseScratch()
        {
            if (m_ViewCapacity == 0) { return; }
            m_ViewCapacity = 0;
            m_Offsets.Dispose();
            m_Segments.Dispose();
            m_Arena.Dispose();
        }

        public void Release()
        {
            ReleaseScratch();
            m_CellFlags.Dispose();
            m_ChunkChanges.Dispose();
            arenaBuffer?.Dispose();
            offsetBuffer?.Dispose();
            arenaBuffer = null;
            offsetBuffer = null;
        }
    }
}
