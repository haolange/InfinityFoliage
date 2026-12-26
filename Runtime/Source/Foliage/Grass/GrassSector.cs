using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;

namespace Landscape.FoliagePipeline
{
    [Serializable]
    public class GrassSector
    {
        public FoliageMesh grass;
        public int grassIndex;
        public GrassSection[] sections;

        internal float4 sizeRange { get { return m_SizeRange; } }
        // How far a blade reaches from its pivot: sideways in x, up in y.
        internal float2 reach { get { return m_Reach; } }

        private float4 m_SizeRange;
        private float2 m_Reach;
        private float4 m_FadeDistance;
        private GrassPage m_Base;
        private GrassPage[] m_Details;
        private long m_InstanceCount;
        private long[] m_DetailInstances;
        private bool m_Resident;
        private int m_ForwardPass = -1;
        private int m_DepthPass = -1;
        private int m_ShadowPass = -1;

        public GrassSector(in int length)
        {
            sections = new GrassSection[length];
        }

        public void Init(TerrainData terrainData, string assetKey, in int numSection, in Vector3 terrainPosition)
        {
            DetailPrototype detailPrototype = terrainData.detailPrototypes[grassIndex];
            m_SizeRange = new float4(detailPrototype.minWidth, detailPrototype.maxWidth, detailPrototype.minHeight, detailPrototype.maxHeight);
            Bounds mesh = grass.meshes[0].bounds;
            m_Reach = new float2(math.max(math.cmax(math.abs(((float3)mesh.min).xz)), math.cmax(math.abs(((float3)mesh.max).xz))) * m_SizeRange.y, mesh.max.y * m_SizeRange.w);
            int resolution = terrainData.detailResolution;
            float2 origin = new float2(terrainPosition.x, terrainPosition.z);
            float2 pixelSize = new float2(terrainData.size.x / resolution, terrainData.size.z / resolution);
            m_Base = new GrassPage(this, FoliageAssetCodec.GrassBasePath(assetKey, grassIndex), -1, -1, resolution, numSection, origin, pixelSize);
            m_Details = new GrassPage[FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis];
            m_DetailInstances = new long[m_Details.Length];
            m_InstanceCount = CountInstances(new GrassPageLayout(grassIndex, -1, -1, resolution, numSection));
            for (int x = 0; x < FoliageAssetCodec.PageAxis; ++x)
            {
                for (int y = 0; y < FoliageAssetCodec.PageAxis; ++y)
                {
                    int index = x * FoliageAssetCodec.PageAxis + y;
                    m_Details[index] = new GrassPage(this, FoliageAssetCodec.GrassPagePath(assetKey, grassIndex, x, y), x, y, resolution, numSection, origin, pixelSize);
                    m_DetailInstances[index] = CountInstances(new GrassPageLayout(grassIndex, x, y, resolution, numSection));
                }
            }
            Material material = grass.materials[0];
            m_ForwardPass = material.FindPass("ForwardLit-Instance");
            m_DepthPass = material.FindPass("FoliageDepth");
            m_ShadowPass = material.FindPass("FoliageShadow");
        }

        private long CountInstances(in GrassPageLayout page)
        {
            long count = 0;
            for (int i = 0; i < page.cellCount; ++i)
            {
                int2 cell = page.Cell(i);
                count += sections[FoliageLogic.CellIndex(cell.x, cell.y, page.numSection)].count;
            }
            return count;
        }

        // Baked cell counts hold both layers; the base layer keeps one instance in BaseDivisor.
        internal long BaseBytes(in float densityScale)
        {
            return (long)(m_InstanceCount * densityScale / FoliageAssetCodec.BaseDivisor) * GrassPage.ElementSize;
        }

        internal long DetailBytes(in int pageX, in int pageY, in float densityScale)
        {
            long instances = m_DetailInstances[pageX * FoliageAssetCodec.PageAxis + pageY] * (FoliageAssetCodec.BaseDivisor - 1);
            return (long)(instances * densityScale / FoliageAssetCodec.BaseDivisor) * GrassPage.ElementSize;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetResident(in bool resident)
        {
            if (m_Resident == resident) { return; }
            m_Resident = resident;
            if (m_Base != null) { m_Base.SetResident(resident); }
            if (!resident && m_Details != null)
            {
                for (int i = 0; i < m_Details.Length; ++i) { m_Details[i].SetResident(false); }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetDetailResident(in int pageX, in int pageY, in bool resident)
        {
            if (!m_Resident || m_Details == null) { return; }
            m_Details[pageX * FoliageAssetCodec.PageAxis + pageY].SetResident(resident);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsDetailEmpty(in int pageX, in int pageY)
        {
            return m_Details != null && m_Details[pageX * FoliageAssetCodec.PageAxis + pageY].IsKnownEmpty;
        }

        // The material decides how much of the grass fades early, so its share is part of the scatter.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void UpdatePages(in float densityScale)
        {
            if (m_ForwardPass < 0) { return; }
            Material material = grass.materials[0];
            m_FadeDistance = material.GetVector(GrassShaderID.FadeDistance);
            GrassDensity density = new GrassDensity(densityScale, material.GetFloat(GrassShaderID.FadeDensity));
            m_Base.SetDensity(density);
            m_Base.Commit();
            for (int i = 0; i < m_Details.Length; ++i)
            {
                m_Details[i].SetDensity(density);
                m_Details[i].Commit();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void AppendDraws(float[] cellDistances, byte[] cellLayers, DrawRun[] runs, List<GrassDraw> draws)
        {
            for (int i = 0; i < cellLayers.Length; ++i) { cellLayers[i] = FoliageLogic.GrassCellLayers(cellDistances[i], m_FadeDistance); }
            m_Base.AppendDraws(cellLayers, runs, draws);
            for (int i = 0; i < m_Details.Length; ++i) { m_Details[i].AppendDraws(cellLayers, runs, draws); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int PassIndex(in FoliageDrawPass pass)
        {
            return pass == FoliageDrawPass.PreZ ? m_DepthPass : pass == FoliageDrawPass.Forward ? m_ForwardPass : m_ShadowPass;
        }

        public void Release()
        {
            SetResident(false);
            m_Base = null;
            m_Details = null;
        }
    }
}
