using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Landscape.FoliagePipeline
{
    internal struct GrassDraw
    {
        public GrassPage page;
        public DrawRun run;
    }

    // One density page of one species. The scatter runs on this page's own job chain and is never waited for.
    internal class GrassPage
    {
        private struct Build
        {
            public JobHandle handle;
            public float scale;
            public NativeArray<int> counts;
            public NativeArray<int> offsets;
            public NativeArray<GrassElement> elements;

            public void Dispose(in JobHandle dependency)
            {
                counts.Dispose(dependency);
                offsets.Dispose(dependency);
                elements.Dispose(dependency);
            }
        }

        public readonly GrassSector sector;
        private readonly string m_Path;
        private readonly int m_PageX;
        private readonly int m_PageY;
        private readonly GrassPageLayout m_Layout;
        private readonly float2 m_TerrainOrigin;
        private readonly float2 m_PixelSize;
        private readonly float4 m_PageTransform;
        private readonly int[] m_Counts;
        private readonly int[] m_Offsets;
        private NativeArray<byte> m_Density;
        private ComputeBuffer m_Buffer;
        private Build m_Build;
        private bool m_Building;
        private bool m_Resident;
        private bool m_KnownEmpty;
        private bool m_LoadPending;
        private FoliageResidency.PageLease m_PageLease;
        private bool m_Failed;
        private int m_InstanceCount;
        private int m_Generation;
        private float m_DensityScale;

        internal bool IsKnownEmpty { get { return m_KnownEmpty; } }

        internal GrassPage(GrassSector sector, string path, in int pageX, in int pageY, in int resolution, in int numSection, in float2 terrainOrigin, in float2 pixelSize)
        {
            this.sector = sector;
            m_Path = path;
            m_PageX = pageX;
            m_PageY = pageY;
            m_Layout = new GrassPageLayout(sector.grassIndex, pageX, pageY, resolution, numSection);
            m_TerrainOrigin = terrainOrigin;
            m_PixelSize = pixelSize;
            m_PageTransform = new float4(terrainOrigin + (m_Layout.texels.xy * pixelSize), (m_Layout.texels.zw - m_Layout.texels.xy) * pixelSize / 65536f);
            m_Counts = new int[m_Layout.cellCount];
            m_Offsets = new int[m_Layout.cellCount];
        }

        internal void SetResident(in bool resident)
        {
            if (m_Resident == resident)
            {
                if (resident && !m_Density.IsCreated && !m_LoadPending && !m_Failed) { BeginLoad(); }
                return;
            }
            m_Resident = resident;
            ++m_Generation;
            if (!resident)
            {
                Release();
                return;
            }
            m_Failed = false;
            BeginLoad();
        }

        private void BeginLoad()
        {
            FoliageResidency.PageLease lease = null;
            if (m_PageX >= 0 && !FoliageResidency.TryAcquireDetailPageSlot(sector.speciesKey, out lease)) { return; }
            m_PageLease = lease;
            m_LoadPending = true;
            int generation = m_Generation;
            ResourceRequest request = Resources.LoadAsync<TextAsset>(m_Path);
            request.completed += operation =>
            {
                TextAsset asset = request.asset as TextAsset;
                if (generation != m_Generation || !m_Resident)
                {
                    if (asset != null) { Resources.UnloadAsset(asset); }
                    FoliageResidency.ReleaseDetailPageSlot(lease);
                    return;
                }
                m_LoadPending = false;
                if (asset == null)
                {
                    Release();
                    m_Failed = true;
                    Debug.LogError("Missing foliage grass asset " + m_Path + ". Rebake this Terrain.");
                    return;
                }
                try
                {
                    GrassDensityPage page = FoliageAssetCodec.DecodeGrass(asset.bytes, sector.grassIndex, m_Layout.resolution, m_Layout.numSection, m_PageX, m_PageY);
                    m_InstanceCount = page.instanceCount;
                    m_KnownEmpty = m_InstanceCount == 0;
                    m_Density = new NativeArray<byte>(page.density, Allocator.Persistent);
                    StartBuild();
                }
                catch (Exception exception)
                {
                    Release();
                    m_Failed = true;
                    Debug.LogException(exception);
                }
                finally
                {
                    Resources.UnloadAsset(asset);
                }
            };
        }

        internal void SetDensityScale(in float scale)
        {
            if (m_DensityScale == scale) { return; }
            m_DensityScale = scale;
            if (m_Density.IsCreated && !m_Building) { StartBuild(); }
        }

        // Counts are only known after the first job, so the elements are sized for full density and trimmed on upload.
        private void StartBuild()
        {
            if (m_KnownEmpty) { return; }
            m_Build.scale = m_DensityScale;
            m_Build.counts = new NativeArray<int>(m_Layout.cellCount, Allocator.Persistent);
            m_Build.offsets = new NativeArray<int>(m_Layout.cellCount, Allocator.Persistent);
            m_Build.elements = new NativeArray<GrassElement>(m_InstanceCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            int scaleQ = (int)((m_DensityScale * 65536f) + 0.5f);

            var countJob = new GrassPageCountJob();
            {
                countJob.page = m_Layout;
                countJob.scaleQ = scaleQ;
                countJob.density = m_Density;
                countJob.counts = m_Build.counts;
            }
            JobHandle handle = countJob.Schedule(m_Layout.cellCount, 8);

            var offsetJob = new GrassPageOffsetJob();
            {
                offsetJob.counts = m_Build.counts;
                offsetJob.offsets = m_Build.offsets;
            }
            handle = offsetJob.Schedule(handle);

            var scatterJob = new GrassPageScatterJob();
            {
                scatterJob.page = m_Layout;
                scatterJob.scaleQ = scaleQ;
                scatterJob.pixelSize = m_PixelSize;
                scatterJob.terrainOrigin = m_TerrainOrigin;
                scatterJob.density = m_Density;
                scatterJob.offsets = m_Build.offsets;
                scatterJob.elements = m_Build.elements;
            }
            m_Build.handle = scatterJob.Schedule(m_Layout.cellCount, 8, handle);
            m_Building = true;
        }

        // Swaps in a finished scatter. Until then the page keeps drawing its previous buffer.
        internal void Commit()
        {
            if (!m_Building || !m_Build.handle.IsCompleted) { return; }
            m_Build.handle.Complete();
            m_Building = false;
            if (m_Build.scale == m_DensityScale)
            {
                m_Buffer?.Dispose();
                m_Buffer = null;
                m_Build.counts.CopyTo(m_Counts);
                m_Build.offsets.CopyTo(m_Offsets);
                int total = m_Offsets[m_Offsets.Length - 1] + m_Counts[m_Counts.Length - 1];
                if (total > 0)
                {
                    m_Buffer = new ComputeBuffer(total, UnsafeUtility.SizeOf<GrassElement>());
                    m_Buffer.SetData(m_Build.elements, 0, 0, total);
                }
                m_Build.Dispose(default);
                return;
            }
            m_Build.Dispose(default);
            StartBuild();
        }

        internal void AppendDraws(byte[] visibleCells, DrawRun[] runs, List<GrassDraw> draws)
        {
            if (m_Buffer == null) { return; }
            int runCount = FoliageLogic.MergeVisibleRuns(m_Layout, m_Offsets, m_Counts, visibleCells, runs);
            for (int i = 0; i < runCount; ++i)
            {
                GrassDraw draw;
                draw.page = this;
                draw.run = runs[i];
                draws.Add(draw);
            }
        }

        internal void Bind(MaterialPropertyBlock propertyBlock)
        {
            propertyBlock.SetVector(GrassShaderID.PageTransform, m_PageTransform);
            propertyBlock.SetVector(GrassShaderID.SizeRange, sector.sizeRange);
            propertyBlock.SetBuffer(GrassShaderID.ElementBuffer, m_Buffer);
        }

        // Native memory a running scatter still reads is freed behind it, so eviction never waits.
        internal void Release()
        {
            FoliageResidency.ReleaseDetailPageSlot(m_PageLease);
            m_PageLease = null;
            m_LoadPending = false;
            JobHandle dependency = m_Building ? m_Build.handle : default;
            if (m_Building) { m_Build.Dispose(dependency); }
            if (m_Density.IsCreated) { m_Density.Dispose(dependency); }
            m_Density = default;
            m_Building = false;
            m_Buffer?.Dispose();
            m_Buffer = null;
        }
    }
}
