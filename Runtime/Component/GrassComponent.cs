using System.Collections.Generic;
using Unity.Jobs;
using UnityEngine;
using Unity.Mathematics;
using Unity.Collections;
using UnityEngine.Rendering;
using System.Runtime.CompilerServices;

namespace Landscape.FoliagePipeline
{
#if UNITY_EDITOR
    public enum GrassBoundsMode
    {
        Component,
        Cells,
        Pages
    }
#endif

    [AddComponentMenu("HG/Foliage/Grass Component")]
    public unsafe class GrassComponent : FoliageComponent
    {
        [Header("Setting")]
        public int numSection = 16;
        [HideInInspector]
        public string assetKey;
        [Header("Rendering")]
        public bool overrideMainShadows;
        public bool castMainShadowsOverride = true;
        public bool overrideDrawDistance;
        [Min(0f)] public float drawDistanceOverride;

#if UNITY_EDITOR
        [Header("Debug")]
        public bool showBounds = false;
        public GrassBoundsMode boundsMode = GrassBoundsMode.Cells;
#endif

        internal int sectorSize
        {
            get
            {
                return terrainData.heightmapResolution - 1;
            }
        }

        public int sectionSize
        {
            get
            {
                return sectorSize / numSection;
            }
        }

        internal float terrainScaleY
        {
            get
            {
                return terrainData.size.y;
            }
        }

        [HideInInspector]
        public GrassSector[] grassSectors;

        private bool m_RuntimeReady;
        private bool m_Resident;
        private bool[] m_DetailResident;
        private int[] m_PageLastUsed;
        private int[] m_PageLastVisible;
        private float2 m_Reach;
        private float[] m_CellDistances;
        private float[] m_CascadeDistances;
        private byte[] m_CellLayers;
        private DrawRun[] m_Runs;
        // The camera's draws, then each cascade's.
        private readonly List<GrassDraw>[] m_Draws =
        {
            new List<GrassDraw>(128), new List<GrassDraw>(32), new List<GrassDraw>(32), new List<GrassDraw>(32), new List<GrassDraw>(32)
        };
        private int m_PackedRender = -1;
        private float m_DensityScale;
        private float m_DrawDistance;
        private FoliageRenderSettings m_RenderSettings;
        private MaterialPropertyBlock m_PropertyBlock;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetRenderSettings(FoliageRenderSettings settings)
        {
            m_RenderSettings = settings;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal float ResolveDrawDistance(FoliageRenderSettings settings)
        {
            return overrideDrawDistance ? Mathf.Max(0f, drawDistanceOverride) :
                m_DrawDistance * Mathf.Max(0f, settings.grassDistanceScale);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool CastMainShadows(FoliageRenderSettings settings)
        {
            return overrideMainShadows ? castMainShadowsOverride : settings.castGrassMainShadows;
        }

        protected override void OnRegister()
        {
            terrain = GetComponent<Terrain>();
            foliageType = EFoliageType.Grass;
            terrainData = terrain.terrainData;
            if (!Application.isPlaying) { return; }
            if (string.IsNullOrEmpty(assetKey) || boundSector == null || boundSector.sections == null)
            {
                Debug.LogError("Grass Terrain has no current streamed asset. Rebake this Terrain.", this);
                return;
            }
            if (grassSectors != null)
            {
                DetailPrototype[] prototypes = terrainData.detailPrototypes;
                foreach (GrassSector grassSector in grassSectors)
                {
                    if (grassSector == null || grassSector.grassIndex < 0 || grassSector.grassIndex >= prototypes.Length ||
                        prototypes[grassSector.grassIndex].prototype == null)
                    {
                        Debug.LogError("Grass Terrain has an invalid detail prototype. Rebake this Terrain.", this);
                        return;
                    }
                }
            }
            m_DrawDistance = terrain.detailObjectDistance;
            try
            {
                terrain.detailObjectDistance = 0;
                boundSector.BuildNativeCollection();
                m_PropertyBlock = new MaterialPropertyBlock();
                m_PropertyBlock.SetInt(GrassShaderID.TerrainSize, sectorSize);
                m_PropertyBlock.SetTexture(GrassShaderID.TerrainHeightmap, terrainData.heightmapTexture);
                m_PropertyBlock.SetVector(GrassShaderID.TerrainPivotScaleY, new float4(transform.position, terrainScaleY));

                m_DensityScale = Mathf.Clamp01(terrain.detailObjectDensity);
                m_Reach = 0f;
                if (grassSectors != null)
                {
                    foreach (GrassSector grassSector in grassSectors)
                    {
                        grassSector.Init(terrainData, assetKey, numSection, transform.position);
                        m_Reach = math.max(m_Reach, grassSector.reach);
                    }
                }
                m_DetailResident = new bool[(grassSectors == null ? 0 : grassSectors.Length) * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis];
                m_PageLastUsed = new int[m_DetailResident.Length];
                m_PageLastVisible = new int[m_DetailResident.Length];
                for (int i = 0; i < m_PageLastVisible.Length; ++i) { m_PageLastVisible[i] = -1; }
                m_CellDistances = new float[boundSector.sections.Length];
                m_CascadeDistances = new float[boundSector.sections.Length];
                m_CellLayers = new byte[boundSector.sections.Length];
                m_Runs = new DrawRun[boundSector.sections.Length * 2];
                m_RuntimeReady = true;
                FoliageResidency.Register(terrain, this);
            }
            catch (System.Exception exception)
            {
                m_RuntimeReady = false;
                if (grassSectors != null)
                {
                    foreach (GrassSector grassSector in grassSectors) { grassSector?.Release(); }
                }
                boundSector.ReleaseNativeCollection();
                terrain.detailObjectDistance = m_DrawDistance;
                Debug.LogException(exception, this);
            }
        }

        protected override void OnUnregister()
        {
            if (!m_RuntimeReady) { return; }
            FoliageResidency.Unregister(terrain, this);
            boundSector.ReleaseNativeCollection();
            terrain.detailObjectDistance = m_DrawDistance;
            if (grassSectors != null)
            {
                foreach (GrassSector grassSector in grassSectors) { grassSector.Release(); }
            }
            for (int i = 0; i < m_Draws.Length; ++i) { m_Draws[i].Clear(); }
            m_PackedRender = -1;
            m_RuntimeReady = false;
        }

#if UNITY_EDITOR
        public void OnSave()
        {
            if (Application.isPlaying) { return; }
            terrain = GetComponent<Terrain>();
            terrainData = GetComponent<TerrainCollider>().terrainData;
            boundSector = new BoundSector(numSection, sectorSize, sectionSize, transform.position, terrainData.bounds);
            boundSector.BuildBounds(sectorSize, sectionSize, transform.position, terrainData);
        }

        private void DrawBounds()
        {
            if (showBounds == false || Application.isPlaying == false || this.enabled == false || this.gameObject.activeSelf == false) return;
            if (boundSector == null) { return; }

            Geometry.DrawBound(boundSector.bound, Color.white);
            if (boundsMode == GrassBoundsMode.Component) { return; }

            if (boundsMode == GrassBoundsMode.Pages)
            {
                int axis = FoliageAssetCodec.PageAxis;
                for (int x = 0; x < axis; ++x)
                {
                    for (int y = 0; y < axis; ++y)
                    {
                        bool resident = false;
                        for (int s = 0; grassSectors != null && s < grassSectors.Length; ++s)
                        {
                            if (IsDetailResident(s, x, y)) { resident = true; break; }
                        }
                        Vector3 size = terrainData.size;
                        Vector3 pageSize = new Vector3(size.x / axis, boundSector.bound.size.y, size.z / axis);
                        Vector3 center = transform.position + new Vector3((x + 0.5f) * pageSize.x,
                            boundSector.bound.center.y - transform.position.y, (y + 0.5f) * pageSize.z);
                        Geometry.DrawBound(new Bounds(center, pageSize), resident ? Color.green : Color.yellow);
                    }
                }
                return;
            }

            for (int i = 0; i < boundSector.sections.Length; ++i)
            {
                int count = 0;
                for (int j = 0; j < grassSectors.Length; ++j)
                {
                    GrassSector grassSector = grassSectors[j];
                    GrassSection grassSection = grassSector.sections[i];
                    count += grassSection.count;
                }

                if (count > 0)
                {
                    Color color = !boundSector.viewDistances.IsCreated ? Color.gray :
                        boundSector.viewDistances[i] < float.PositiveInfinity ? Color.green : Color.red;
                    Geometry.DrawBound(boundSector.sections[i].boundBox, color);
                }
            }
        }

        protected virtual void OnDrawGizmosSelected()
        {
            DrawBounds();
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Cull(CommandBuffer cmdBuffer, in FoliageView view, in NativeList<JobHandle> taskHandles)
        {
            if (!m_RuntimeReady || !m_Resident || view.isShadow) { return; }
            taskHandles.Add(boundSector.Cull(ResolveDrawDistance(m_RenderSettings), new float4(view.origin, 1), view.planes));
        }

        // The runs belong to this camera render only; PreZ and Forward share one list and each cascade has its own.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Pack(CommandBuffer cmdBuffer, in FoliageView view)
        {
            if (!m_RuntimeReady || !m_Resident || grassSectors == null || view.isShadow) { return; }
            m_DensityScale = Mathf.Clamp01(terrain.detailObjectDensity);
            for (int i = 0; i < grassSectors.Length; ++i) { grassSectors[i].UpdatePages(m_DensityScale); }
            boundSector.viewDistances.CopyTo(m_CellDistances);
            PackDraws(m_CellDistances, m_Draws[0]);

            int cascadeCount = CastMainShadows(m_RenderSettings) ? math.min(view.shadowCascades, m_RenderSettings.grassShadowCascades) : 0;
            for (int cascade = 0; cascade < m_Draws.Length - 1; ++cascade)
            {
                List<GrassDraw> draws = m_Draws[cascade + 1];
                draws.Clear();
                if (cascade >= cascadeCount) { continue; }
                for (int i = 0; i < m_CellDistances.Length; ++i)
                {
                    bool owned = m_CellDistances[i] < float.PositiveInfinity && FoliageLogic.CascadeOwnsBox(ShadowBox(boundSector.sections[i].boundBox, view.lightDirection), view.shadowSpheres, cascade);
                    m_CascadeDistances[i] = owned ? m_CellDistances[i] : float.PositiveInfinity;
                }
                PackDraws(m_CascadeDistances, draws);
            }
            m_PackedRender = view.renderId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void PackDraws(float[] cellDistances, List<GrassDraw> draws)
        {
            draws.Clear();
            for (int i = 0; i < grassSectors.Length; ++i) { grassSectors[i].AppendDraws(cellDistances, m_CellLayers, m_Runs, draws); }
        }

        // The cell with its blades and the ground they shade. A low sun stretches shadows by at most one cell.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Aabb ShadowBox(in Aabb cell, in float3 lightDirection)
        {
            float length = m_Reach.y * math.length(lightDirection.xz) / math.max(-lightDirection.y, 0.001f);
            float side = m_Reach.x + math.min(length, cell.size.x);
            return new Aabb(cell.center, cell.size + (2f * new float3(side, m_Reach.y, side)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Draw(CommandBuffer cmdBuffer, in FoliageView view, in FoliageDrawPass pass)
        {
            if (m_PackedRender != view.renderId) { return; }
            if (pass == FoliageDrawPass.Forward) { FoliageAmbientSH.Bind(m_PropertyBlock); }
            List<GrassDraw> draws = m_Draws[view.cascade + 1];
            GrassPage page = null;
            for (int i = 0; i < draws.Count; ++i)
            {
                GrassDraw draw = draws[i];
                int passIndex = draw.page.sector.PassIndex(pass);
                if (passIndex < 0) { continue; }
                if (draw.page != page)
                {
                    page = draw.page;
                    page.Bind(m_PropertyBlock);
                }
                m_PropertyBlock.SetInt(GrassShaderID.InstanceOffset, draw.run.start);
                FoliageMesh grass = page.sector.grass;
                cmdBuffer.DrawMeshInstancedProcedural(grass.meshes[0], 0, grass.materials[0], passIndex, draw.run.count, m_PropertyBlock);
            }
        }

        public void SetDensityScale(in float scale)
        {
            if (terrain == null) { terrain = GetComponent<Terrain>(); }
            terrain.detailObjectDensity = Mathf.Clamp01(scale);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetResident(in bool resident)
        {
            if (!m_RuntimeReady || m_Resident == resident) { return; }
            m_Resident = resident;
            if (grassSectors == null) { return; }
            for (int i = 0; i < grassSectors.Length; ++i) { grassSectors[i].SetResident(resident); }
            if (!resident && m_DetailResident != null) { System.Array.Clear(m_DetailResident, 0, m_DetailResident.Length); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsDetailResident(in int species, in int x, in int y)
        {
            int index = (species * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis) + x * FoliageAssetCodec.PageAxis + y;
            return m_DetailResident != null && m_DetailResident[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool IsDetailEmpty(in int species, in int x, in int y)
        {
            return grassSectors != null && grassSectors[species].IsDetailEmpty(x, y);
        }

        internal long BaseBytes(in int species)
        {
            return grassSectors[species].BaseBytes(m_DensityScale);
        }

        internal long DetailBytes(in int species, in int x, in int y)
        {
            return grassSectors[species].DetailBytes(x, y, m_DensityScale);
        }

        internal int ResidentDetailPageCount()
        {
            if (m_DetailResident == null) { return 0; }
            int count = 0;
            for (int i = 0; i < m_DetailResident.Length; ++i) { if (m_DetailResident[i]) { ++count; } }
            return count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int PageLastUsed(in int species, in int x, in int y)
        {
            int index = (species * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis) + x * FoliageAssetCodec.PageAxis + y;
            return m_PageLastUsed == null ? 0 : m_PageLastUsed[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int PageLastVisible(in int species, in int x, in int y)
        {
            int index = (species * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis) + x * FoliageAssetCodec.PageAxis + y;
            return m_PageLastVisible == null ? -1 : m_PageLastVisible[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void MarkPageVisible(in int species, in int x, in int y, in int frame)
        {
            int index = (species * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis) + x * FoliageAssetCodec.PageAxis + y;
            m_PageLastVisible[index] = frame;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetDetailResident(in int species, in int x, in int y, in bool resident, in int frame)
        {
            if (!m_RuntimeReady || !m_Resident || grassSectors == null) { return; }
            int index = (species * FoliageAssetCodec.PageAxis * FoliageAssetCodec.PageAxis) + x * FoliageAssetCodec.PageAxis + y;
            if (resident) { m_PageLastUsed[index] = frame; }
            if (m_DetailResident[index] == resident) { return; }
            m_DetailResident[index] = resident;
            grassSectors[species].SetDetailResident(x, y, resident);
        }
    }
}
