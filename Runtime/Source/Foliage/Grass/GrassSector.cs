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

        internal ulong speciesKey { get { return m_SpeciesKey; } }
        internal float4 sizeRange { get { return m_SizeRange; } }

        private float4 m_SizeRange;
        private ulong m_SpeciesKey;
        private GrassPage m_Base;
        private GrassPage[] m_Details;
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
            m_SpeciesKey = EntityId.ToULong(detailPrototype.prototype.GetEntityId());
            int resolution = terrainData.detailResolution;
            float2 origin = new float2(terrainPosition.x, terrainPosition.z);
            float2 pixelSize = new float2(terrainData.size.x / resolution, terrainData.size.z / resolution);
            m_Base = new GrassPage(this, FoliageAssetCodec.GrassBasePath(assetKey, grassIndex), -1, -1, resolution, numSection, origin, pixelSize);
            m_Details = new GrassPage[FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis];
            for (int x = 0; x < FoliageAssetCodec.PageAxis; ++x)
            {
                for (int y = 0; y < FoliageAssetCodec.PageAxis; ++y)
                {
                    int index = x * FoliageAssetCodec.PageAxis + y;
                    m_Details[index] = new GrassPage(this, FoliageAssetCodec.GrassPagePath(assetKey, grassIndex, x, y), x, y, resolution, numSection, origin, pixelSize);
                }
            }
            Material material = grass.materials[0];
            m_ForwardPass = material.FindPass("ForwardLit-Instance");
            m_DepthPass = material.FindPass("FoliageDepth");
            m_ShadowPass = material.FindPass("FoliageShadow");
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetDensityScale(in float scale)
        {
            m_Base.SetDensityScale(scale);
            for (int i = 0; i < m_Details.Length; ++i) { m_Details[i].SetDensityScale(scale); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void CommitPages()
        {
            m_Base.Commit();
            for (int i = 0; i < m_Details.Length; ++i) { m_Details[i].Commit(); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void AppendDraws(byte[] visibleCells, DrawRun[] runs, List<GrassDraw> draws)
        {
            m_Base.AppendDraws(visibleCells, runs, draws);
            for (int i = 0; i < m_Details.Length; ++i) { m_Details[i].AppendDraws(visibleCells, runs, draws); }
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
