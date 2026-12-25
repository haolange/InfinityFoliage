using System;
using Unity.Jobs;
using UnityEngine;
using Unity.Mathematics;
using Unity.Collections;
using UnityEngine.Rendering;
using System.Runtime.CompilerServices;

namespace Landscape.FoliagePipeline
{
#if UNITY_EDITOR
    public enum TreeBoundsMode
    {
        Component,
        Cells,
        Instances
    }
#endif

    [AddComponentMenu("HG/Foliage/Tree Component")]
    public unsafe class TreeComponent : FoliageComponent
    {
        const int OcclusionHeightRes = 64;

        [Header("Setting")]
        public int numSection = 16;
        [HideInInspector]
        public string assetKey;
        [Range(0.05f, 2f)]
        public float fadeDuration = 0.5f;
        [Header("Rendering Overrides")]
        public bool overrideDrawDistance;
        [Min(0f)] public float drawDistanceOverride;
        public bool overrideBackend;
        public TreeVisibilityBackend backendOverride = TreeVisibilityBackend.Auto;
        public bool overrideOcclusion;
        public TreeOcclusionMode occlusionOverride = TreeOcclusionMode.TerrainAndHzb;
        public bool overrideLodFade;
        public bool lodFadeOverride = true;
        public bool overrideLodFadeMode;
        public TreeLodFadeMode lodFadeModeOverride = TreeLodFadeMode.Temporal;
        public bool overrideFadeWidth;
        [Range(0.01f, 0.99f)] public float fadeWidthOverride = 0.2f;
        public bool overrideLodHysteresis;
        [Range(0f, 0.5f)] public float lodHysteresisOverride = 0.08f;
        public bool overrideMainShadows;
        public bool castMainShadowsOverride = true;

#if UNITY_EDITOR
        [Header("Debug")]
        public bool showBounds = false;
        public TreeBoundsMode boundsMode = TreeBoundsMode.Instances;
        public Camera debugCamera;
        public int debugTreeIndex = -1;
        public int debugCandidateIndex = -1;
        private bool m_SnapshotRequested;
#endif
        [HideInInspector]
        public TreeSector[] treeSectors;

        private float drawDistance;
        private MaterialPropertyBlock m_PropertyBlock;
        private bool m_RuntimeReady;
        private bool m_Resident;
        private int m_Generation;
        private int m_PendingAssets;
        private TextAsset[] m_LoadedAssets;
        private TreeField m_Field;
        private FoliageRenderSettings m_RenderSettings;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetRenderSettings(FoliageRenderSettings settings)
        {
            m_RenderSettings = settings;
            if (m_Field == null) { return; }
            if (m_Field.TryFinishBuild())
            {
                Aabb bound = boundSector.bound;
                bound.Encapsulate(m_Field.bound);
                boundSector.bound = bound;
            }
            if (m_Field.isReady) { m_Field.SetBackend(ResolveBackend(settings)); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TreeVisibilityBackend ResolveBackend(FoliageRenderSettings settings)
        {
            return overrideBackend ? backendOverride : settings.treeBackend;
        }

        public TreeVisibilityBackend requestedBackend
        {
            get { return overrideBackend ? backendOverride : m_RenderSettings != null ? m_RenderSettings.treeBackend : TreeVisibilityBackend.Auto; }
        }

        public bool usesCpuBackend
        {
            get
            {
                if (requestedBackend == TreeVisibilityBackend.CPU) { return true; }
                return hasField && m_Field.actualBackend == TreeVisibilityBackend.CPU;
            }
        }

        public string BackendStatusSummary()
        {
            Camera camera = Camera.main;
#if UNITY_EDITOR
            if (debugCamera != null) { camera = debugCamera; }
#endif
            if (!Application.isPlaying) { return "Requested backend: " + requestedBackend + ". Runtime status is available in Play."; }
            return hasField ? m_Field.BackendStatus(camera) : "Requested backend: " + requestedBackend + ". No resident tree candidates.";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal float ResolveDrawDistance(FoliageRenderSettings settings)
        {
            return overrideDrawDistance ? Mathf.Max(0f, drawDistanceOverride) :
                drawDistance * Mathf.Max(0f, settings.treeDistanceScale);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal TreeOcclusionMode ResolveOcclusion(FoliageRenderSettings settings)
        {
            return overrideOcclusion ? occlusionOverride : settings.treeOcclusion;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool CastMainShadows(FoliageRenderSettings settings)
        {
            return overrideMainShadows ? castMainShadowsOverride : settings.castTreeMainShadows;
        }

        bool hasField
        {
            get { return m_Field != null && m_Field.isReady && m_Field.hasInstances; }
        }

        float[] SampleOcclusionHeight()
        {
            const int res = OcclusionHeightRes;
            float[] heights = new float[res * res];
            float[,] samples = new float[res, res];
            float step = 1f / (res - 1);
            terrainData.GetInterpolatedHeights(samples, 0, 0, 0f, 0f, res, res, step, step);
            float heightOffset = transform.position.y;
            for (int z = 0; z < res; ++z)
            {
                for (int x = 0; x < res; ++x)
                {
                    heights[(z * res) + x] = heightOffset + samples[z, x];
                }
            }
            return heights;
        }

        protected override void OnRegister()
        {
            terrain = GetComponent<Terrain>();
            foliageType = EFoliageType.Tree;
            terrainData = terrain.terrainData;
            if (!Application.isPlaying) { return; }
            if (string.IsNullOrEmpty(assetKey) || boundSector == null || treeSectors == null)
            {
                Debug.LogError("Tree Terrain has no current streamed asset. Rebake this Terrain.", this);
                return;
            }
            drawDistance = terrain.treeDistance;
            terrain.treeDistance = 0;
            m_PropertyBlock = new MaterialPropertyBlock();
            m_RuntimeReady = true;
            FoliageResidency.Register(terrain, this);
        }

        protected override void OnUnregister()
        {
            if (!m_RuntimeReady) { return; }
            FoliageResidency.Unregister(terrain, this);
            terrain.treeDistance = drawDistance;
            m_RuntimeReady = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SetResident(in bool resident)
        {
            if (!m_RuntimeReady || m_Resident == resident) { return; }
            m_Resident = resident;
            ++m_Generation;
            if (!resident)
            {
                UnloadPendingAssets();
                if (m_Field != null) { m_Field.Release(); m_Field = null; }
                return;
            }
            if (treeSectors.Length == 0) { return; }
            int generation = m_Generation;
            m_PendingAssets = treeSectors.Length;
            m_LoadedAssets = new TextAsset[treeSectors.Length];
            for (int i = 0; i < treeSectors.Length; ++i)
            {
                int index = i;
                string path = FoliageAssetCodec.TreePath(assetKey, treeSectors[i].treeIndex);
                ResourceRequest request = Resources.LoadAsync<TextAsset>(path);
                request.completed += operation =>
                {
                    TextAsset asset = request.asset as TextAsset;
                    if (generation != m_Generation)
                    {
                        if (asset != null) { Resources.UnloadAsset(asset); }
                        return;
                    }
                    if (asset == null) { Debug.LogError("Missing foliage tree asset " + path + ". Rebake this Terrain.", this); }
                    m_LoadedAssets[index] = asset;
                    --m_PendingAssets;
                    if (m_PendingAssets == 0) { CreateField(); }
                };
            }
        }

        void CreateField()
        {
            m_Field = new TreeField();
            m_Field.Load(treeSectors, m_LoadedAssets, SampleOcclusionHeight(), OcclusionHeightRes, transform.position, terrainData.size);
            m_LoadedAssets = null;
        }

        void UnloadPendingAssets()
        {
            if (m_LoadedAssets == null) { return; }
            for (int i = 0; i < m_LoadedAssets.Length; ++i)
            {
                if (m_LoadedAssets[i] != null) { Resources.UnloadAsset(m_LoadedAssets[i]); }
            }
            m_LoadedAssets = null;
        }

#if UNITY_EDITOR
        public void OnSave()
        {
            if (Application.isPlaying) { return; }
            terrain = GetComponent<Terrain>();
            terrainData = terrain.terrainData;
            int size = terrainData.heightmapResolution - 1;
            boundSector = new BoundSector(0, size, 0, transform.position, terrainData.bounds, false);
        }

        private void DrawBounds()
        {
            if (showBounds == false || Application.isPlaying == false || this.enabled == false || this.gameObject.activeSelf == false) return;
            if (boundSector == null) { return; }
            Geometry.DrawBound(boundSector.bound, Color.white);
            if (boundsMode == TreeBoundsMode.Component || !hasField) { return; }
            m_Field.DrawBounds(boundsMode, debugCamera);
        }

        protected virtual void OnDrawGizmosSelected()
        {
            DrawBounds();
        }

        public void RequestVisibilitySnapshot()
        {
            m_SnapshotRequested = true;
        }

        public void ClearVisibilitySnapshot()
        {
            m_SnapshotRequested = false;
            if (m_Field != null) { m_Field.ClearSnapshot(); }
        }

        public void CaptureVisibilitySnapshot(CommandBuffer cmdBuffer, Camera camera)
        {
            if (!m_SnapshotRequested || !hasField) { return; }
            Camera targetCamera = debugCamera != null ? debugCamera : Camera.main;
            if (targetCamera != null && targetCamera != camera) { return; }
            if (targetCamera == null && camera.cameraType != CameraType.Game) { return; }
            m_Field.CaptureSnapshot(cmdBuffer, camera);
            m_SnapshotRequested = false;
        }

        public string VisibilitySnapshotSummary()
        {
            if (m_LoadedAssets != null || (m_Field != null && !m_Field.isReady)) { return "Tree assets are loading."; }
            return hasField ? m_Field.SnapshotSummary(debugTreeIndex, debugCandidateIndex) : "No resident tree candidates.";
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TreeViewSettings ResolveViewSettings()
        {
            var viewSettings = new TreeViewSettings();
            {
                viewSettings.cullDistance = ResolveDrawDistance(m_RenderSettings);
                viewSettings.lodHysteresis = overrideLodHysteresis ? lodHysteresisOverride : m_RenderSettings.treeLodHysteresis;
                viewSettings.fadeWidth = overrideFadeWidth ? fadeWidthOverride : m_RenderSettings.treeFadeWidth;
                viewSettings.fadeDuration = fadeDuration;
                viewSettings.deltaTime = Time.deltaTime;
                viewSettings.allowFade = overrideLodFade ? lodFadeOverride : m_RenderSettings.treeLodFade;
                viewSettings.fadeMode = overrideLodFadeMode ? lodFadeModeOverride : m_RenderSettings.treeLodFadeMode;
                viewSettings.occlusion = ResolveOcclusion(m_RenderSettings);
            }
            return viewSettings;
        }

        internal void ReleaseRendererViews()
        {
            if (m_Field != null) { m_Field.ReleaseViews(); }
        }

        internal bool UsesHzb(FoliageRenderSettings settings)
        {
            return hasField && m_Field.actualBackend == TreeVisibilityBackend.GPU && (ResolveOcclusion(settings) & TreeOcclusionMode.Hzb) != 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Cull(CommandBuffer cmdBuffer, in FoliageView view, in NativeList<JobHandle> taskHandles)
        {
            if (!hasField || view.isShadow) { return; }
            FoliageView fieldView = view;
            if (!CastMainShadows(m_RenderSettings)) { fieldView.shadowPlaneCounts = default; }
            m_Field.Cull(cmdBuffer, fieldView, ResolveViewSettings(), taskHandles);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Pack(CommandBuffer cmdBuffer, in FoliageView view)
        {
            if (!hasField || view.isShadow) { return; }
            m_Field.Pack(cmdBuffer, view);
#if UNITY_EDITOR
            Camera boundsCamera = debugCamera != null ? debugCamera : Camera.main;
            if (showBounds && boundsMode == TreeBoundsMode.Instances && view.camera == boundsCamera) { m_Field.CaptureBounds(view.camera); }
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public override void Draw(CommandBuffer cmdBuffer, in FoliageView view, in FoliageDrawPass pass)
        {
            if (hasField) { m_Field.Draw(cmdBuffer, view, pass, m_PropertyBlock); }
        }
    }
}
