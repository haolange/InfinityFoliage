using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Landscape.FoliagePipeline
{
    internal class TreeGpuView
    {
        public ComputeBuffer lodState;
        public ComputeBuffer chunkViews;
        public ComputeBuffer fades;
        public ComputeBuffer counts;

        public TreeGpuView(TreeFieldData data)
        {
            try
            {
                lodState = new ComputeBuffer(data.elements.Length, sizeof(uint));
                chunkViews = new ComputeBuffer(data.chunks.Length, sizeof(uint));
                fades = new ComputeBuffer(data.species.Length, UnsafeUtility.SizeOf<TreeFade>());
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            lodState?.Dispose();
            chunkViews?.Dispose();
            fades?.Dispose();
            counts?.Dispose();
            lodState = null;
            chunkViews = null;
            fades = null;
            counts = null;
        }
    }

    internal class TreeHzb
    {
        public const int Width = 64;
        public const int Height = 32;
        const int RetireFrames = 120;

        private static readonly List<TreeHzb> s_Views = new List<TreeHzb>(4);
        private static ComputeShader s_Shader;
        private static int s_BuildHzb = -1;
        private static int s_BuildHzbMip = -1;

        public Camera camera;
        public ComputeBuffer buffer;
        public Matrix4x4 viewProj;
        public float3 origin;
        public float4x4 projection;
        public float nearClip;
        public int frame = -1;
        public string reason = "HZB has not been built for this camera.";

        static bool EnsureShader()
        {
            if (s_Shader != null) { return s_BuildHzb >= 0 && s_BuildHzbMip >= 0; }
            s_Shader = Resources.Load<ComputeShader>("TreeVisibility");
            if (s_Shader == null) { return false; }
            s_BuildHzb = FindKernel("BuildHzb");
            s_BuildHzbMip = FindKernel("BuildHzbMip");
            return s_BuildHzb >= 0 && s_BuildHzbMip >= 0;
        }

        static int FindKernel(string name)
        {
            if (!s_Shader.HasKernel(name)) { return -1; }
            int kernel = s_Shader.FindKernel(name);
            return s_Shader.IsSupported(kernel) ? kernel : -1;
        }

        static TreeHzb Find(Camera camera, in bool create)
        {
            int now = Time.frameCount;
            for (int i = s_Views.Count - 1; i >= 0; --i)
            {
                TreeHzb stale = s_Views[i];
                if (stale.camera != null && (stale.frame < 0 || now - stale.frame <= RetireFrames)) { continue; }
                stale.buffer?.Dispose();
                s_Views.RemoveAt(i);
            }
            for (int i = 0; i < s_Views.Count; ++i)
            {
                if (s_Views[i].camera == camera) { return s_Views[i]; }
            }
            if (!create) { return null; }
            TreeHzb hzb = new TreeHzb();
            hzb.camera = camera;
            s_Views.Add(hzb);
            return hzb;
        }

        public static void Build(CommandBuffer cmdBuffer, Camera camera, RTHandle depth, in Vector4 zParams, in Matrix4x4 depthViewProj)
        {
            if (camera == null || cmdBuffer == null) { return; }
            TreeHzb hzb = Find(camera, true);
            hzb.frame = -1;
            if (!EnsureShader()) { hzb.reason = "HZB kernels are unavailable."; return; }
            if (camera.orthographic) { hzb.reason = "Orthographic depth uses conservative visibility without HZB."; return; }
            if (depth == null || depth.rt == null || zParams == Vector4.zero) { hzb.reason = "Camera depth is unavailable."; return; }
            if (depth.rt.antiAliasing > 1) { hzb.reason = "Multisample depth is not supported by HZB."; return; }
            if (hzb.buffer == null)
            {
                try
                {
                    hzb.buffer = new ComputeBuffer((Width * Height) + ((Width / 2) * (Height / 2)), sizeof(float));
                }
                catch (Exception error)
                {
                    hzb.reason = "HZB allocation failed: " + error.Message;
                    return;
                }
            }
            cmdBuffer.SetComputeIntParam(s_Shader, "_HzbWidth", Width);
            cmdBuffer.SetComputeIntParam(s_Shader, "_HzbHeight", Height);
            cmdBuffer.SetComputeVectorParam(s_Shader, "_ZBufferParams", zParams);
            cmdBuffer.SetComputeVectorParam(s_Shader, "_HzbSize", new Vector4(Width, Height, depth.rt.width, depth.rt.height));
            cmdBuffer.SetComputeTextureParam(s_Shader, s_BuildHzb, "_CameraDepthTexture", depth);
            cmdBuffer.SetComputeBufferParam(s_Shader, s_BuildHzb, "_Hzb", hzb.buffer);
            cmdBuffer.DispatchCompute(s_Shader, s_BuildHzb, (Width + 7) / 8, (Height + 7) / 8, 1);
            cmdBuffer.SetComputeBufferParam(s_Shader, s_BuildHzbMip, "_Hzb", hzb.buffer);
            cmdBuffer.DispatchCompute(s_Shader, s_BuildHzbMip, ((Width / 2) + 7) / 8, ((Height / 2) + 7) / 8, 1);
            hzb.viewProj = depthViewProj;
            hzb.origin = camera.transform.position;
            hzb.projection = Geometry.GetLodProjectionMatrix(camera);
            hzb.nearClip = camera.nearClipPlane;
            hzb.frame = Time.frameCount;
            hzb.reason = null;
        }

        public static TreeHzb Previous(Camera camera, in float3 origin, in float4x4 projection, in float cullDistance, out string reason)
        {
            TreeHzb hzb = Find(camera, false);
            if (hzb == null) { reason = "HZB has not been built for this camera."; return null; }
            if (hzb.frame < 0) { reason = hzb.reason; return null; }
            if (Time.frameCount - hzb.frame != 1) { reason = "Previous-frame HZB is unavailable."; return null; }
            if (FoliageLogic.ViewDiscontinuous(hzb.origin, origin, hzb.projection, projection, cullDistance))
            {
                reason = "View is discontinuous; HZB skipped this frame.";
                return null;
            }
            reason = null;
            return hzb;
        }

        internal static void Invalidate(Camera camera)
        {
            TreeHzb hzb = Find(camera, false);
            if (hzb == null) { return; }
            hzb.frame = -1;
            hzb.reason = "LOD state reset; HZB skipped this frame.";
        }

        public static void Release()
        {
            for (int i = 0; i < s_Views.Count; ++i) { s_Views[i].buffer?.Dispose(); }
            s_Views.Clear();
        }
    }

    internal class TreeVisibilityGpu
    {
        public const int MaxPlanes = 16;
        const int GroupWidth = 64;
        const int ScanWidth = 128;
        const int ArgsStride = 5;

        private readonly TreeFieldData m_Data;
        private readonly ComputeBuffer m_Elements;
        private readonly Vector4[] m_PlaneScratch = new Vector4[FoliageLogic.MaxTreeView * MaxPlanes];
        private readonly List<ComputeBuffer> m_ScanOffsets = new List<ComputeBuffer>(3);
        private readonly List<ComputeBuffer> m_ScanSums = new List<ComputeBuffer>(3);
        private readonly List<int> m_ScanLengths = new List<int>(3);
        private ComputeShader m_Shader;
        private int m_PrepareView;
        private int m_CullCells;
        private int m_CullChunks;
        private int m_CullInstances;
        private int m_AdvanceFade;
        private int m_EmitCounts;
        private int m_ScanBlocks;
        private int m_AddOffsets;
        private int m_Compact;
        private int m_WriteArgs;
        private ComputeBuffer m_Chunks;
        private ComputeBuffer m_Species;
        private ComputeBuffer m_Cells;
        private ComputeBuffer m_InstanceCell;
        private ComputeBuffer m_LodSizes;
        private ComputeBuffer m_Heights;
        private ComputeBuffer m_Draws;
        private ComputeBuffer m_Planes;
        private ComputeBuffer m_DummyHzb;
        private ComputeBuffer m_CellFlags;
        private ComputeBuffer m_ActiveChunks;
        private ComputeBuffer m_Changes;
        private ComputeBuffer m_DispatchArgs;
        private int m_ViewCapacity;
        private bool m_Ready;
        private string m_FailureReason;

        public ComputeBuffer arenaBuffer;
        public ComputeBuffer argsBuffer;

        public ComputeBuffer offsetBuffer { get { return m_ScanOffsets[0]; } }
        public ComputeBuffer cellFlags { get { return m_CellFlags; } }
        public bool IsReady { get { return m_Ready; } }
        public string FailureReason { get { return m_FailureReason; } }

        public TreeVisibilityGpu(TreeFieldData data, ComputeBuffer elements)
        {
            m_Data = data;
            m_Elements = elements;
        }

        public bool Initialize(TreeSector[] sectors)
        {
            if (!SystemInfo.supportsComputeShaders) { return Reject("Compute shaders are unavailable."); }
            m_Shader = Resources.Load<ComputeShader>("TreeVisibility");
            if (m_Shader == null) { return Reject("TreeVisibility compute shader is missing."); }
            if (!FindKernel("PrepareView", out m_PrepareView) || !FindKernel("CullCells", out m_CullCells) ||
                !FindKernel("CullChunks", out m_CullChunks) || !FindKernel("CullInstances", out m_CullInstances) ||
                !FindKernel("AdvanceFade", out m_AdvanceFade) || !FindKernel("EmitCounts", out m_EmitCounts) ||
                !FindKernel("ScanBlocks", out m_ScanBlocks) || !FindKernel("AddOffsets", out m_AddOffsets) ||
                !FindKernel("Compact", out m_Compact) || !FindKernel("WriteArgs", out m_WriteArgs)) { return false; }
            try
            {
                m_Chunks = Upload(m_Data.chunks);
                m_Species = Upload(m_Data.species);
                m_Cells = Upload(m_Data.cells);
                m_InstanceCell = Upload(m_Data.instanceCell);
                m_LodSizes = Upload(m_Data.lodScreenSizes);
                m_Heights = Upload(m_Data.heights);
                m_Planes = new ComputeBuffer(m_PlaneScratch.Length, sizeof(float) * 4);
                m_DummyHzb = new ComputeBuffer(1, sizeof(float));
                m_CellFlags = new ComputeBuffer(m_Data.cells.Length, sizeof(uint));
                m_ActiveChunks = new ComputeBuffer(m_Data.chunks.Length, sizeof(uint));
                m_Changes = new ComputeBuffer(m_Data.species.Length, sizeof(uint));
                m_DispatchArgs = new ComputeBuffer(3, sizeof(uint), ComputeBufferType.IndirectArguments);
                UploadDraws(sectors);
            }
            catch (Exception error)
            {
                Release();
                return Reject("Tree GPU allocation failed: " + error.Message);
            }
            m_FailureReason = null;
            m_Ready = true;
            return true;
        }

        bool Reject(string reason)
        {
            m_FailureReason = reason;
            return false;
        }

        bool FindKernel(string name, out int kernel)
        {
            kernel = m_Shader.HasKernel(name) ? m_Shader.FindKernel(name) : -1;
            if (kernel < 0) { return Reject("Tree GPU kernel is missing: " + name); }
            return m_Shader.IsSupported(kernel) || Reject("Tree GPU kernel is unsupported: " + name);
        }

        static ComputeBuffer Upload<T>(NativeArray<T> data) where T : struct
        {
            ComputeBuffer buffer = new ComputeBuffer(data.Length, UnsafeUtility.SizeOf<T>());
            buffer.SetData(data);
            return buffer;
        }

        // Only the instance count changes at runtime; every other argument is fixed by the mesh.
        void UploadDraws(TreeSector[] sectors)
        {
            TreeDraw[] draws = m_Data.draws;
            var ranges = new int2[draws.Length];
            var args = new uint[draws.Length * FoliageLogic.MaxTreeView * ArgsStride];
            for (int i = 0; i < draws.Length; ++i)
            {
                TreeDraw draw = draws[i];
                Mesh mesh = sectors[draw.species].tree.meshes[draw.lod];
                ranges[i] = new int2(draw.firstCount, draw.lastCount);
                for (int view = 0; view < FoliageLogic.MaxTreeView; ++view)
                {
                    int offset = ((view * draws.Length) + i) * ArgsStride;
                    args[offset] = mesh.GetIndexCount(draw.submesh);
                    args[offset + 2] = mesh.GetIndexStart(draw.submesh);
                    args[offset + 3] = mesh.GetBaseVertex(draw.submesh);
                }
            }
            m_Draws = new ComputeBuffer(ranges.Length, sizeof(int) * 2);
            m_Draws.SetData(ranges);
            argsBuffer = new ComputeBuffer(args.Length, sizeof(uint), ComputeBufferType.IndirectArguments);
            argsBuffer.SetData(args);
        }

        public int ArgsOffset(in int viewIndex, in int draw)
        {
            return ((viewIndex * m_Data.draws.Length) + draw) * ArgsStride * sizeof(uint);
        }

        static int Groups(in int length, in int width)
        {
            return (length + width - 1) / width;
        }

        void BuildScanLengths(int length)
        {
            m_ScanLengths.Clear();
            m_ScanLengths.Add(length);
            while (length > ScanWidth)
            {
                length = Groups(length, ScanWidth);
                m_ScanLengths.Add(length);
            }
        }

        public void EnsureViews(TreeGpuView view, in int viewCount)
        {
            int required = viewCount * m_Data.countsPerView;
            if (view.counts == null || view.counts.count < required)
            {
                view.counts?.Dispose();
                view.counts = null;
                view.counts = new ComputeBuffer(required, sizeof(uint));
            }
            if (m_ViewCapacity >= viewCount) { return; }
            ReleaseViewScratch();
            BuildScanLengths(required);
            for (int i = 0; i < m_ScanLengths.Count; ++i)
            {
                m_ScanOffsets.Add(new ComputeBuffer(m_ScanLengths[i], sizeof(uint)));
                m_ScanSums.Add(new ComputeBuffer(Groups(m_ScanLengths[i], ScanWidth), sizeof(uint)));
            }
            arenaBuffer = new ComputeBuffer(viewCount * m_Data.elements.Length * FoliageLogic.LodBucketCount, sizeof(uint));
            m_ViewCapacity = viewCount;
        }

        public void Fail(string reason)
        {
            m_Ready = false;
            m_FailureReason = reason;
        }

        public unsafe void Cull(CommandBuffer cmdBuffer, TreeView treeView, in FoliageView view, in TreeViewSettings settings, TreeHzb hzb)
        {
            TreeGpuView history = treeView.gpu;
            SetViewParams(cmdBuffer, treeView);
            int planeCount = math.min(view.planeCount, MaxPlanes);
            for (int i = 0; i < planeCount; ++i) { m_PlaneScratch[i] = view.planes[i].normalDist; }
            for (int cascade = 0; cascade < 4; ++cascade)
            {
                for (int i = 0; i < view.shadowPlaneCounts[cascade]; ++i)
                {
                    m_PlaneScratch[((cascade + 1) * MaxPlanes) + i] = view.shadowPlanes[(cascade * MaxPlanes) + i].normalDist;
                }
            }
            cmdBuffer.SetBufferData(m_Planes, m_PlaneScratch);
            cmdBuffer.SetComputeVectorParam(m_Shader, "_ShadowPlaneCounts", (float4)view.shadowPlaneCounts);
            cmdBuffer.SetComputeVectorParam(m_Shader, "_ViewOrigin", new float4(view.origin, 0));
            cmdBuffer.SetComputeVectorParam(m_Shader, "_TerrainPos", new float4(m_Data.terrainPosition, 0));
            cmdBuffer.SetComputeVectorParam(m_Shader, "_TerrainSize", new float4(m_Data.terrainSize, 0));
            cmdBuffer.SetComputeFloatParam(m_Shader, "_LodProjection", Geometry.GetLodView(view.origin, view.lodProjection).w);
            cmdBuffer.SetComputeFloatParam(m_Shader, "_MaxDistance", settings.cullDistance);
            cmdBuffer.SetComputeFloatParam(m_Shader, "_FadeWidth", FoliageLogic.ClampFadeWidth(settings.fadeWidth));
            cmdBuffer.SetComputeFloatParam(m_Shader, "_Hysteresis", treeView.reset ? 0f : math.clamp(settings.lodHysteresis, 0f, 0.49f));
            cmdBuffer.SetComputeFloatParam(m_Shader, "_FadeStep", settings.deltaTime / math.max(settings.fadeDuration, 0.0001f));
            cmdBuffer.SetComputeIntParam(m_Shader, "_CellCount", m_Data.cells.Length);
            cmdBuffer.SetComputeIntParam(m_Shader, "_PlaneCount", planeCount);
            cmdBuffer.SetComputeIntParam(m_Shader, "_HeightRes", m_Data.heightRes);
            cmdBuffer.SetComputeIntParam(m_Shader, "_EnableTerrain", (settings.occlusion & TreeOcclusionMode.Terrain) != 0 ? 1 : 0);
            cmdBuffer.SetComputeIntParam(m_Shader, "_EnableHzb", hzb != null ? 1 : 0);
            cmdBuffer.SetComputeIntParam(m_Shader, "_Reset", treeView.reset ? 1 : 0);
            cmdBuffer.SetComputeIntParam(m_Shader, "_Advance", treeView.advance ? 1 : 0);
            cmdBuffer.SetComputeIntParam(m_Shader, "_ActivateAll", treeView.activateAll ? 1 : 0);
            ComputeBuffer hzbBuffer = m_DummyHzb;
            if (hzb != null)
            {
                hzbBuffer = hzb.buffer;
                cmdBuffer.SetComputeIntParam(m_Shader, "_HzbWidth", TreeHzb.Width);
                cmdBuffer.SetComputeIntParam(m_Shader, "_HzbHeight", TreeHzb.Height);
                cmdBuffer.SetComputeFloatParam(m_Shader, "_NearClip", hzb.nearClip);
                cmdBuffer.SetComputeMatrixParam(m_Shader, "_ViewProj", hzb.viewProj);
            }

            Bind(cmdBuffer, m_PrepareView, "_Fade", history.fades);
            Bind(cmdBuffer, m_PrepareView, "_Changes", m_Changes);
            Bind(cmdBuffer, m_PrepareView, "_DispatchArgs", m_DispatchArgs);
            cmdBuffer.DispatchCompute(m_Shader, m_PrepareView, Groups(m_Data.species.Length, GroupWidth), 1, 1);

            Bind(cmdBuffer, m_CullCells, "_Cells", m_Cells);
            Bind(cmdBuffer, m_CullCells, "_Planes", m_Planes);
            Bind(cmdBuffer, m_CullCells, "_Heights", m_Heights);
            Bind(cmdBuffer, m_CullCells, "_Hzb", hzbBuffer);
            Bind(cmdBuffer, m_CullCells, "_CellFlags", m_CellFlags);
            cmdBuffer.DispatchCompute(m_Shader, m_CullCells, Groups(m_Data.cells.Length, GroupWidth), 1, 1);

            Bind(cmdBuffer, m_CullChunks, "_Chunks", m_Chunks);
            Bind(cmdBuffer, m_CullChunks, "_InstanceCell", m_InstanceCell);
            Bind(cmdBuffer, m_CullChunks, "_Planes", m_Planes);
            Bind(cmdBuffer, m_CullChunks, "_CellFlags", m_CellFlags);
            Bind(cmdBuffer, m_CullChunks, "_ChunkViews", history.chunkViews);
            Bind(cmdBuffer, m_CullChunks, "_ActiveChunks", m_ActiveChunks);
            Bind(cmdBuffer, m_CullChunks, "_DispatchArgs", m_DispatchArgs);
            cmdBuffer.DispatchCompute(m_Shader, m_CullChunks, Groups(m_Data.chunks.Length, GroupWidth), 1, 1);

            Bind(cmdBuffer, m_CullInstances, "_Elements", m_Elements);
            Bind(cmdBuffer, m_CullInstances, "_Chunks", m_Chunks);
            Bind(cmdBuffer, m_CullInstances, "_Species", m_Species);
            Bind(cmdBuffer, m_CullInstances, "_InstanceCell", m_InstanceCell);
            Bind(cmdBuffer, m_CullInstances, "_LodSizes", m_LodSizes);
            Bind(cmdBuffer, m_CullInstances, "_Planes", m_Planes);
            Bind(cmdBuffer, m_CullInstances, "_Hzb", hzbBuffer);
            Bind(cmdBuffer, m_CullInstances, "_CellFlags", m_CellFlags);
            Bind(cmdBuffer, m_CullInstances, "_ActiveChunks", m_ActiveChunks);
            Bind(cmdBuffer, m_CullInstances, "_Fade", history.fades);
            Bind(cmdBuffer, m_CullInstances, "_LodState", history.lodState);
            Bind(cmdBuffer, m_CullInstances, "_Changes", m_Changes);
            cmdBuffer.DispatchCompute(m_Shader, m_CullInstances, m_DispatchArgs, 0);

            Bind(cmdBuffer, m_AdvanceFade, "_Fade", history.fades);
            Bind(cmdBuffer, m_AdvanceFade, "_Changes", m_Changes);
            cmdBuffer.DispatchCompute(m_Shader, m_AdvanceFade, Groups(m_Data.species.Length, GroupWidth), 1, 1);
        }

        public void Pack(CommandBuffer cmdBuffer, TreeView treeView)
        {
            TreeGpuView history = treeView.gpu;
            SetViewParams(cmdBuffer, treeView);
            Bind(cmdBuffer, m_EmitCounts, "_Chunks", m_Chunks);
            Bind(cmdBuffer, m_EmitCounts, "_Species", m_Species);
            Bind(cmdBuffer, m_EmitCounts, "_ActiveChunks", m_ActiveChunks);
            Bind(cmdBuffer, m_EmitCounts, "_Fade", history.fades);
            Bind(cmdBuffer, m_EmitCounts, "_LodState", history.lodState);
            Bind(cmdBuffer, m_EmitCounts, "_Counts", history.counts);
            cmdBuffer.DispatchCompute(m_Shader, m_EmitCounts, m_DispatchArgs, 0);

            BuildScanLengths(treeView.viewCount * m_Data.countsPerView);
            for (int i = 0; i < m_ScanLengths.Count; ++i)
            {
                cmdBuffer.SetComputeIntParam(m_Shader, "_ScanLength", m_ScanLengths[i]);
                Bind(cmdBuffer, m_ScanBlocks, "_ScanInput", i == 0 ? history.counts : m_ScanSums[i - 1]);
                Bind(cmdBuffer, m_ScanBlocks, "_ScanOffsets", m_ScanOffsets[i]);
                Bind(cmdBuffer, m_ScanBlocks, "_ScanSums", m_ScanSums[i]);
                cmdBuffer.DispatchCompute(m_Shader, m_ScanBlocks, Groups(m_ScanLengths[i], ScanWidth), 1, 1);
            }
            for (int i = m_ScanLengths.Count - 2; i >= 0; --i)
            {
                cmdBuffer.SetComputeIntParam(m_Shader, "_ScanLength", m_ScanLengths[i]);
                Bind(cmdBuffer, m_AddOffsets, "_ScanOffsets", m_ScanOffsets[i]);
                Bind(cmdBuffer, m_AddOffsets, "_ParentOffsets", m_ScanOffsets[i + 1]);
                cmdBuffer.DispatchCompute(m_Shader, m_AddOffsets, Groups(m_ScanLengths[i], ScanWidth), 1, 1);
            }

            Bind(cmdBuffer, m_Compact, "_Chunks", m_Chunks);
            Bind(cmdBuffer, m_Compact, "_Species", m_Species);
            Bind(cmdBuffer, m_Compact, "_ActiveChunks", m_ActiveChunks);
            Bind(cmdBuffer, m_Compact, "_Fade", history.fades);
            Bind(cmdBuffer, m_Compact, "_LodState", history.lodState);
            Bind(cmdBuffer, m_Compact, "_Offsets", m_ScanOffsets[0]);
            Bind(cmdBuffer, m_Compact, "_Arena", arenaBuffer);
            cmdBuffer.DispatchCompute(m_Shader, m_Compact, m_DispatchArgs, 0);

            Bind(cmdBuffer, m_WriteArgs, "_Draws", m_Draws);
            Bind(cmdBuffer, m_WriteArgs, "_Offsets", m_ScanOffsets[0]);
            Bind(cmdBuffer, m_WriteArgs, "_Counts", history.counts);
            Bind(cmdBuffer, m_WriteArgs, "_DrawArgs", argsBuffer);
            cmdBuffer.DispatchCompute(m_Shader, m_WriteArgs, Groups(treeView.viewCount * m_Data.draws.Length, GroupWidth), 1, 1);
        }

        // Terrains share the shader, and each phase runs over all of them, so both phases set these.
        void SetViewParams(CommandBuffer cmdBuffer, TreeView treeView)
        {
            cmdBuffer.SetComputeIntParam(m_Shader, "_SpeciesCount", m_Data.species.Length);
            cmdBuffer.SetComputeIntParam(m_Shader, "_ChunkCount", m_Data.chunks.Length);
            cmdBuffer.SetComputeIntParam(m_Shader, "_ViewCount", treeView.viewCount);
            cmdBuffer.SetComputeIntParam(m_Shader, "_CountsPerView", m_Data.countsPerView);
            cmdBuffer.SetComputeIntParam(m_Shader, "_DrawsPerView", m_Data.draws.Length);
            cmdBuffer.SetComputeIntParam(m_Shader, "_Mode", treeView.fadeMode == TreeLodFadeMode.Distance ? 1 : 0);
            cmdBuffer.SetComputeIntParam(m_Shader, "_AllowFade", treeView.allowFade ? 1 : 0);
        }

        void Bind(CommandBuffer cmdBuffer, in int kernel, string name, ComputeBuffer buffer)
        {
            cmdBuffer.SetComputeBufferParam(m_Shader, kernel, name, buffer);
        }

        void ReleaseViewScratch()
        {
            m_ViewCapacity = 0;
            for (int i = 0; i < m_ScanOffsets.Count; ++i) { m_ScanOffsets[i].Dispose(); }
            for (int i = 0; i < m_ScanSums.Count; ++i) { m_ScanSums[i].Dispose(); }
            m_ScanOffsets.Clear();
            m_ScanSums.Clear();
            arenaBuffer?.Dispose();
            arenaBuffer = null;
        }

        public void Release()
        {
            m_Ready = false;
            ReleaseViewScratch();
            m_Chunks?.Dispose(); m_Chunks = null;
            m_Species?.Dispose(); m_Species = null;
            m_Cells?.Dispose(); m_Cells = null;
            m_InstanceCell?.Dispose(); m_InstanceCell = null;
            m_LodSizes?.Dispose(); m_LodSizes = null;
            m_Heights?.Dispose(); m_Heights = null;
            m_Draws?.Dispose(); m_Draws = null;
            m_Planes?.Dispose(); m_Planes = null;
            m_DummyHzb?.Dispose(); m_DummyHzb = null;
            m_CellFlags?.Dispose(); m_CellFlags = null;
            m_ActiveChunks?.Dispose(); m_ActiveChunks = null;
            m_Changes?.Dispose(); m_Changes = null;
            m_DispatchArgs?.Dispose(); m_DispatchArgs = null;
            argsBuffer?.Dispose(); argsBuffer = null;
        }
    }
}
