using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Landscape.FoliagePipeline
{
    internal struct TreeViewSettings
    {
        public float cullDistance;
        public float lodHysteresis;
        public float fadeWidth;
        public float fadeDuration;
        public float deltaTime;
        public bool allowFade;
        public TreeLodFadeMode fadeMode;
        public TreeOcclusionMode occlusion;
    }

    // LOD history of one camera. Index 0 of its views is the camera, index 1 + n is shadow cascade n.
    internal class TreeView
    {
        public Camera camera;
        public TreeCpuView cpu;
        public TreeGpuView gpu;
        public int renderId;
        public int packedRender = -1;
        public int usedFrame;
        public int advancedFrame = -1;
        public int viewCount;
        public bool hasHistory;
        public bool allowFade;
        public TreeLodFadeMode fadeMode;
        public float3 lastOrigin;
        public float4x4 lastProjection;
        public bool reset;
        public bool advance;
        public bool activateAll;
        public bool hzb;
        public string hzbReason;

        // Distance weights depend on the current view alone, so only Temporal resets on a discontinuity.
        public void Begin(in FoliageView view, in TreeViewSettings settings)
        {
            bool modeChanged = !hasHistory || allowFade != settings.allowFade || fadeMode != settings.fadeMode;
            if (modeChanged) { TreeHzb.Invalidate(camera); }
            reset = modeChanged || (settings.fadeMode == TreeLodFadeMode.Temporal &&
                FoliageLogic.ViewDiscontinuous(lastOrigin, view.origin, lastProjection, view.lodProjection, settings.cullDistance));
            advance = advancedFrame != Time.frameCount;
            int nextViewCount = 1;
            for (int cascade = 0; cascade < 4; ++cascade)
            {
                if (view.shadowPlaneCounts[cascade] > 0) { nextViewCount = cascade + 2; }
            }
            activateAll = reset || nextViewCount > viewCount;
            viewCount = nextViewCount;
            renderId = view.renderId;
            advancedFrame = Time.frameCount;
            allowFade = settings.allowFade;
            fadeMode = settings.fadeMode;
            lastOrigin = view.origin;
            lastProjection = view.lodProjection;
            hasHistory = true;
        }

        public void Dispose()
        {
            cpu?.Dispose();
            gpu?.Dispose();
            cpu = null;
            gpu = null;
        }
    }

    internal class TreeField
    {
        const int ViewRetireFrames = 120;

        private TreeSector[] m_Sectors;
        private TextAsset[] m_Assets;
        private JobHandle m_BuildHandle;
        private bool m_Ready;
        private Aabb m_Bound;
        private TreeFieldData m_Data;
        private ComputeBuffer m_ElementBuffer;
        private readonly List<TreeView> m_Views = new List<TreeView>(4);
        private TreeVisibilityCpu m_Cpu;
        private TreeVisibilityGpu m_Gpu;
        private JobHandle m_CullHandle;
        private int m_PrunedFrame = -1;
        private TreeOcclusionMode m_OcclusionMode;
        private TreeVisibilityBackend m_RequestedBackend;
        private TreeVisibilityBackend m_ActualBackend = TreeVisibilityBackend.CPU;
        private string m_BackendReason = "CPU selected";
        private string m_LastBackendWarning;
#if UNITY_EDITOR
        private TreeVisibilitySnapshot m_Snapshot;
        private Camera m_ActiveCamera;
        private Camera m_BoundsCamera;
        private uint[] m_BoundsState;
#endif

        // The field owns the assets from here on; their records are read in place until the build jobs finish.
        public void Load(TreeSector[] sectors, TextAsset[] assets, float[] heights, in int heightRes, in float3 terrainPosition, in float3 terrainSize)
        {
            m_Sectors = sectors;
            m_Assets = assets;
            m_Data = new TreeFieldData(sectors.Length, heights, heightRes, terrainPosition, terrainSize);
            for (int i = 0; i < sectors.Length; ++i)
            {
                if (assets[i] == null) { continue; }
                try
                {
                    TreeAssetView view = FoliageAssetCodec.OpenTree(assets[i].GetData<byte>(), sectors[i].treeIndex);
                    uint ditherMask = sectors[i].BuildBatches();
                    m_Data.AddSpecies(i, view, sectors[i].tree.boundBox, sectors[i].tree.lodInfos, ditherMask);
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception);
                }
            }
            m_Data.draws = BuildDraws();
            m_BuildHandle = m_Data.ScheduleBuild();
            JobHandle.ScheduleBatchedJobs();
        }

        // Every stable bucket is drawn before every fade bucket, so a pass switches the fade variant once.
        TreeDraw[] BuildDraws()
        {
            var draws = new List<TreeDraw>(64);
            for (int bucket = 0; bucket < FoliageLogic.LodBucketCount; ++bucket)
            {
                for (int i = 0; i < m_Sectors.Length; ++i)
                {
                    TreeSpecies tree = m_Data.species[i];
                    if (tree.chunkCount == 0) { continue; }
                    for (int lod = 0; lod < tree.lodCount; ++lod)
                    {
                        if (bucket == (int)LodBucket.Fade && (tree.ditherMask & (1u << lod)) == 0) { continue; }
                        int localSegment = (lod * FoliageLogic.LodBucketCount) + bucket;
                        for (int submesh = 0; submesh < m_Sectors[i].batches[lod].materialIndices.Length; ++submesh)
                        {
                            TreeDraw draw;
                            draw.species = i;
                            draw.lod = lod;
                            draw.submesh = submesh;
                            draw.bucket = (LodBucket)bucket;
                            draw.segment = tree.firstSegment + localSegment;
                            draw.firstCount = tree.firstCount + (localSegment * tree.chunkCount);
                            draw.lastCount = draw.firstCount + tree.chunkCount - 1;
                            draws.Add(draw);
                        }
                    }
                }
            }
            return draws.ToArray();
        }

        public bool isReady { get { return m_Ready; } }
        public Aabb bound { get { return m_Bound; } }
        public bool hasInstances { get { return m_Data.elements.Length > 0; } }
        public TreeVisibilityBackend actualBackend { get { return m_ActualBackend; } }

        // Returns true on the one call that makes the field drawable.
        public bool TryFinishBuild()
        {
            if (m_Ready || !m_BuildHandle.IsCompleted) { return false; }
            ReleaseBuild();
            float3 min = m_Data.terrainPosition;
            float3 max = m_Data.terrainPosition;
            for (int i = 0; i < m_Data.chunks.Length; ++i)
            {
                min = math.min(min, m_Data.chunks[i].box.min);
                max = math.max(max, m_Data.chunks[i].box.max);
            }
            m_Bound.SetMinMax(min, max);
            m_ElementBuffer = new ComputeBuffer(math.max(m_Data.elements.Length, 1), UnsafeUtility.SizeOf<TreeElement>());
            if (hasInstances) { m_ElementBuffer.SetData(m_Data.elements); }
            m_Ready = true;
            return true;
        }

        void ReleaseBuild()
        {
            if (m_Assets == null) { return; }
            m_BuildHandle.Complete();
            m_Data.ReleaseBuild();
            for (int i = 0; i < m_Assets.Length; ++i)
            {
                if (m_Assets[i] != null) { Resources.UnloadAsset(m_Assets[i]); }
            }
            m_Assets = null;
        }

        public void SetBackend(in TreeVisibilityBackend backend)
        {
            m_RequestedBackend = backend;
            TreeVisibilityBackend actual = TreeVisibilityBackend.CPU;
            string reason = "CPU selected";
            if (backend != TreeVisibilityBackend.CPU && hasInstances)
            {
                if (m_Gpu == null)
                {
                    m_Gpu = new TreeVisibilityGpu(m_Data, m_ElementBuffer);
                    m_Gpu.Initialize(m_Sectors);
                }
                if (m_Gpu.IsReady) { actual = TreeVisibilityBackend.GPU; reason = "Compute available"; }
                else { reason = m_Gpu.FailureReason; }
            }
            if (actual != m_ActualBackend)
            {
                ReleaseViews();
                m_ActualBackend = actual;
                if (actual == TreeVisibilityBackend.CPU) { m_Gpu.Release(); }
                else if (m_Cpu != null) { m_Cpu.Release(); m_Cpu = null; }
            }
            if (backend == TreeVisibilityBackend.CPU) { m_Gpu = null; }
            m_BackendReason = reason;
            string warning = backend == TreeVisibilityBackend.GPU && actual != TreeVisibilityBackend.GPU ? reason : null;
            if (warning != m_LastBackendWarning && warning != null)
            {
                Debug.LogWarning("Tree GPU backend unavailable; using CPU. " + warning);
            }
            m_LastBackendWarning = warning;
        }

        public string BackendStatus(Camera camera)
        {
            string hzb = "disabled";
            if ((m_OcclusionMode & TreeOcclusionMode.Hzb) != 0)
            {
                TreeView view = FindView(camera);
                hzb = m_ActualBackend == TreeVisibilityBackend.CPU ? "requires GPU backend" :
                    view == null ? "view has not been culled" : view.hzb ? "active" : view.hzbReason;
            }
            return "Requested " + m_RequestedBackend + ", actual " + m_ActualBackend + ": " + m_BackendReason + ". HZB: " + hzb + ".";
        }

        TreeView FindView(Camera camera)
        {
            for (int i = 0; i < m_Views.Count; ++i)
            {
                if (m_Views[i].camera == camera) { return m_Views[i]; }
            }
            return null;
        }

        TreeView GetView(Camera camera)
        {
            int frame = Time.frameCount;
            if (m_PrunedFrame != frame)
            {
                m_PrunedFrame = frame;
                for (int i = m_Views.Count - 1; i >= 0; --i)
                {
                    TreeView stale = m_Views[i];
                    if (stale.camera != null && frame - stale.usedFrame <= ViewRetireFrames) { continue; }
                    stale.Dispose();
                    m_Views.RemoveAt(i);
                }
            }
            TreeView view = FindView(camera);
            if (view == null)
            {
                view = new TreeView();
                view.camera = camera;
                m_Views.Add(view);
            }
            view.usedFrame = frame;
            return view;
        }

        public void ReleaseViews()
        {
            m_CullHandle.Complete();
            for (int i = 0; i < m_Views.Count; ++i) { m_Views[i].Dispose(); }
            m_Views.Clear();
#if UNITY_EDITOR
            m_Snapshot = null;
            m_ActiveCamera = null;
            m_BoundsCamera = null;
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Cull(CommandBuffer cmdBuffer, in FoliageView view, in TreeViewSettings settings, in NativeList<JobHandle> taskHandles)
        {
            if (!hasInstances) { return; }
            m_OcclusionMode = settings.occlusion;
            TreeView treeView = GetView(view.camera);
            treeView.Begin(view, settings);
#if UNITY_EDITOR
            m_ActiveCamera = view.camera;
#endif
            if (m_ActualBackend == TreeVisibilityBackend.CPU)
            {
                if (m_Cpu == null) { m_Cpu = new TreeVisibilityCpu(m_Data); }
                if (treeView.cpu == null) { treeView.cpu = new TreeCpuView(m_Data); }
                m_CullHandle = m_Cpu.Cull(treeView, view, settings);
                taskHandles.Add(m_CullHandle);
                return;
            }

            try
            {
                if (treeView.gpu == null) { treeView.gpu = new TreeGpuView(m_Data); }
                m_Gpu.EnsureViews(treeView.gpu, treeView.viewCount);
            }
            catch (Exception error)
            {
                m_Gpu.Fail("Tree GPU view allocation failed: " + error.Message);
                return;
            }
            TreeHzb hzb = null;
            treeView.hzbReason = "HZB is disabled.";
            if ((settings.occlusion & TreeOcclusionMode.Hzb) != 0)
            {
                hzb = TreeHzb.Previous(view.camera, view.origin, view.lodProjection, settings.cullDistance, out treeView.hzbReason);
            }
            treeView.hzb = hzb != null;
            m_Gpu.Cull(cmdBuffer, treeView, view, settings, hzb);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Pack(CommandBuffer cmdBuffer, in FoliageView view)
        {
            TreeView treeView = FindView(view.camera);
            if (treeView == null || treeView.renderId != view.renderId) { return; }
            if (m_ActualBackend == TreeVisibilityBackend.CPU) { m_Cpu.Pack(cmdBuffer, treeView.viewCount); }
            else if (m_Gpu.IsReady) { m_Gpu.Pack(cmdBuffer, treeView); }
            else { return; }
            treeView.packedRender = view.renderId;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Draw(CommandBuffer cmdBuffer, in FoliageView view, in FoliageDrawPass pass, MaterialPropertyBlock propertyBlock)
        {
            TreeView treeView = FindView(view.camera);
            int viewIndex = view.cascade + 1;
            if (treeView == null || treeView.packedRender != view.renderId || viewIndex >= treeView.viewCount) { return; }

            bool gpu = m_ActualBackend == TreeVisibilityBackend.GPU;
            bool fadeKeyword = false;
            propertyBlock.Clear();
            if (pass == FoliageDrawPass.Forward) { FoliageAmbientSH.Bind(propertyBlock); }
            propertyBlock.SetBuffer(TreeShaderID.IndexBuffer, gpu ? m_Gpu.arenaBuffer : m_Cpu.arenaBuffer);
            propertyBlock.SetBuffer(TreeShaderID.OffsetBuffer, gpu ? m_Gpu.offsetBuffer : m_Cpu.offsetBuffer);
            propertyBlock.SetBuffer(TreeShaderID.ElementBuffer, m_ElementBuffer);
            for (int i = 0; i < m_Data.draws.Length; ++i)
            {
                TreeDraw draw = m_Data.draws[i];
                if (draw.bucket == LodBucket.Fade && !treeView.allowFade) { break; }
                TreeSector sector = m_Sectors[draw.species];
                TreeLodBatch batch = sector.batches[draw.lod];
                int passIndex = batch.PassIndex(pass, draw.submesh, draw.bucket);
                int instanceCount = gpu ? 0 : m_Cpu.Segment(viewIndex, draw.segment).y;
                if (passIndex < 0 || (!gpu && instanceCount == 0)) { continue; }

                if (draw.bucket == LodBucket.Fade && !fadeKeyword)
                {
                    cmdBuffer.EnableShaderKeyword("FOLIAGE_LOD_FADE");
                    fadeKeyword = true;
                }
                Mesh mesh = sector.tree.meshes[draw.lod];
                Material material = sector.tree.materials[batch.materialIndices[draw.submesh]];
                if (gpu)
                {
                    propertyBlock.SetInt(TreeShaderID.Segment, (viewIndex * m_Data.countsPerView) + draw.firstCount);
                    cmdBuffer.DrawMeshInstancedIndirect(mesh, draw.submesh, material, passIndex, m_Gpu.argsBuffer, m_Gpu.ArgsOffset(viewIndex, i), propertyBlock);
                }
                else
                {
                    propertyBlock.SetInt(TreeShaderID.Segment, (viewIndex * m_Data.segmentsPerView) + draw.segment);
                    cmdBuffer.DrawMeshInstancedProcedural(mesh, draw.submesh, material, passIndex, instanceCount, propertyBlock);
                }
            }
            if (fadeKeyword) { cmdBuffer.DisableShaderKeyword("FOLIAGE_LOD_FADE"); }
        }

        public void Release()
        {
            ReleaseViews();
            ReleaseBuild();
            if (m_Cpu != null) { m_Cpu.Release(); m_Cpu = null; }
            if (m_Gpu != null) { m_Gpu.Release(); m_Gpu = null; }
            m_ElementBuffer?.Dispose();
            m_ElementBuffer = null;
            m_Data.Release();
            m_Ready = false;
        }

#if UNITY_EDITOR
        public void CaptureSnapshot(CommandBuffer cmdBuffer, Camera camera)
        {
            TreeView treeView = FindView(camera);
            if (treeView == null || treeView.packedRender != treeView.renderId || treeView.usedFrame != Time.frameCount) { return; }
            m_Snapshot = new TreeVisibilitySnapshot(m_Data, treeView, m_RequestedBackend, m_ActualBackend);
            if (m_ActualBackend == TreeVisibilityBackend.GPU) { m_Snapshot.CaptureGpu(cmdBuffer, treeView.gpu, m_Gpu); }
            else { m_Snapshot.CaptureCpu(treeView.cpu, m_Cpu); }
        }

        public void ClearSnapshot()
        {
            m_Snapshot = null;
        }

        public string SnapshotSummary(in int treeIndex, in int candidate)
        {
            if (m_Snapshot == null) { return "No frozen visibility snapshot."; }
            string summary = m_Snapshot.Summary();
            for (int i = 0; i < m_Sectors.Length; ++i)
            {
                if (candidate < 0 || m_Sectors[i].treeIndex != treeIndex) { continue; }
                summary += '\n' + m_Snapshot.Candidate(i, candidate) + '\n' + m_Snapshot.Rejections(i, 12);
            }
            return summary;
        }

        // The CPU history is overwritten by the next camera, so the Gizmo pass keeps its own copy.
        public void CaptureBounds(Camera camera)
        {
            TreeView treeView = FindView(camera);
            if (treeView == null || treeView.cpu == null) { return; }
            if (m_BoundsState == null) { m_BoundsState = new uint[m_Data.elements.Length]; }
            treeView.cpu.lodState.CopyTo(m_BoundsState);
            m_BoundsCamera = camera;
        }

        public void DrawBounds(in TreeBoundsMode mode, Camera debugCamera)
        {
            if (!m_Ready) { return; }
            bool cpu = m_ActualBackend == TreeVisibilityBackend.CPU;
            TreeVisibilitySnapshot snapshot = m_Snapshot != null && m_Snapshot.isValid ? m_Snapshot : null;
            Camera targetCamera = debugCamera != null ? debugCamera : Camera.main;
            Camera sourceCamera = snapshot != null ? snapshot.camera : mode == TreeBoundsMode.Instances && cpu ? m_BoundsCamera : m_ActiveCamera;
            if (sourceCamera == null || (targetCamera != null && sourceCamera != targetCamera)) { return; }
            if (mode == TreeBoundsMode.Cells)
            {
                for (int i = 0; i < m_Data.cells.Length; ++i)
                {
                    Color color = snapshot != null ? snapshot.CellColor(i) : cpu ? TreeVisibilitySnapshot.CellColor(m_Cpu.cellFlags[i], false) : Color.gray;
                    Geometry.DrawBound(m_Data.cells[i], color);
                }
                return;
            }
            for (int i = 0; i < m_Data.chunks.Length; ++i)
            {
                TreeChunk chunk = m_Data.chunks[i];
                Aabb bound = m_Data.species[chunk.species].bound;
                for (int j = chunk.first; j < chunk.first + chunk.count; ++j)
                {
                    Color color = snapshot != null ? snapshot.InstanceColor(j) : cpu ? TreeVisibilitySnapshot.LodColor(m_BoundsState[j]) : Color.gray;
                    Geometry.DrawBound(Geometry.CalculateWorldBound(bound, m_Data.elements[j]), color);
                }
            }
        }
#endif
    }
}
