#if UNITY_EDITOR
using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Landscape.FoliagePipeline
{
    // Frozen color view of one Terrain. The CPU backend copies its arrays; the GPU backend reads them back.
    internal class TreeVisibilitySnapshot
    {
        internal readonly Camera camera;
        private readonly TreeFieldData m_Data;
        private readonly int m_Frame;
        private readonly bool m_Hzb;
        private readonly TreeVisibilityBackend m_RequestedBackend;
        private readonly TreeVisibilityBackend m_ActualBackend;
        private uint[] m_CellFlags;
        private uint[] m_LodState;
        private TreeFade[] m_Fades;
        private uint[] m_Arena;
        private int2[] m_Segments;
        private int[] m_Offsets;
        private int[] m_Counts;
        private bool[] m_Drawn;
        private int m_FadeEntries;
        private int m_InvalidWeights;
        private int m_Pending;
        private bool m_Failed;

        public bool isValid { get { return m_Pending == 0 && !m_Failed; } }

        public TreeVisibilitySnapshot(TreeFieldData data, TreeView view, in TreeVisibilityBackend requestedBackend, in TreeVisibilityBackend actualBackend)
        {
            m_Data = data;
            camera = view.camera;
            m_Frame = Time.frameCount;
            m_Hzb = view.hzb;
            m_RequestedBackend = requestedBackend;
            m_ActualBackend = actualBackend;
            m_Segments = new int2[data.segmentsPerView];
            m_Drawn = new bool[data.elements.Length];
        }

        public void CaptureCpu(TreeCpuView view, TreeVisibilityCpu backend)
        {
            m_CellFlags = new uint[m_Data.cells.Length];
            for (int i = 0; i < m_CellFlags.Length; ++i) { m_CellFlags[i] = backend.cellFlags[i]; }
            m_LodState = view.lodState.ToArray();
            m_Fades = view.fades.ToArray();
            for (int i = 0; i < m_Segments.Length; ++i) { m_Segments[i] = backend.Segment(0, i); }
            m_Arena = backend.arena.ToArray();
            ResolveDrawn();
        }

        public void CaptureGpu(CommandBuffer cmdBuffer, TreeGpuView view, TreeVisibilityGpu backend)
        {
            m_Pending = 6;
            Read<uint>(cmdBuffer, backend.cellFlags, m_Data.cells.Length, values => m_CellFlags = values);
            Read<uint>(cmdBuffer, view.lodState, m_Data.elements.Length, values => m_LodState = values);
            Read<TreeFade>(cmdBuffer, view.fades, m_Data.species.Length, values => m_Fades = values);
            Read<int>(cmdBuffer, backend.offsetBuffer, m_Data.countsPerView, values => m_Offsets = values);
            Read<int>(cmdBuffer, view.counts, m_Data.countsPerView, values => m_Counts = values);
            Read<uint>(cmdBuffer, backend.arenaBuffer, m_Data.elements.Length * FoliageLogic.LodBucketCount, values => m_Arena = values);
        }

        void Read<T>(CommandBuffer cmdBuffer, ComputeBuffer buffer, in int length, Action<T[]> store) where T : unmanaged
        {
            int size = length * Unity.Collections.LowLevel.Unsafe.UnsafeUtility.SizeOf<T>();
            cmdBuffer.RequestAsyncReadback(buffer, size, 0, request =>
            {
                if (request.hasError) { m_Failed = true; }
                else { store(request.GetData<T>().ToArray()); }
                --m_Pending;
                if (m_Pending != 0 || m_Failed) { return; }
                ResolveSegments();
                ResolveDrawn();
            });
        }

        void ResolveSegments()
        {
            for (int i = 0; i < m_Data.species.Length; ++i)
            {
                TreeSpecies tree = m_Data.species[i];
                if (tree.chunkCount == 0) { continue; }
                for (int s = 0; s < tree.lodCount * FoliageLogic.LodBucketCount; ++s)
                {
                    int first = tree.firstCount + (s * tree.chunkCount);
                    int last = first + tree.chunkCount - 1;
                    m_Segments[tree.firstSegment + s] = new int2(m_Offsets[first], m_Offsets[last] + m_Counts[last] - m_Offsets[first]);
                }
            }
        }

        void ResolveDrawn()
        {
            for (int i = 0; i < m_Segments.Length; ++i)
            {
                bool fade = (i % FoliageLogic.LodBucketCount) == (int)LodBucket.Fade;
                for (int j = m_Segments[i].x; j < math.csum(m_Segments[i]); ++j)
                {
                    m_Drawn[m_Arena[j] & FoliageLogic.TreeEntryIndex] = true;
                    if (!fade) { continue; }
                    ++m_FadeEntries;
                    if ((m_Arena[j] >> 24) == 0) { ++m_InvalidWeights; }
                }
            }
        }

        bool Visible(in int instance)
        {
            return (m_LodState[instance] & 0x1000u) != 0;
        }

        // Species and candidate indices match the baked asset order.
        int FirstInstance(in int species)
        {
            return m_Data.chunks[m_Data.species[species].firstChunk].first;
        }

        int InstanceCount(in int species)
        {
            TreeSpecies tree = m_Data.species[species];
            if (tree.chunkCount == 0) { return 0; }
            TreeChunk last = m_Data.chunks[tree.firstChunk + tree.chunkCount - 1];
            return last.first + last.count - FirstInstance(species);
        }

        public string Summary()
        {
            string source = (camera == null ? "Destroyed camera" : camera.name) + " frame " + m_Frame;
            if (m_Failed) { return source + ": GPU readback failed."; }
            if (m_Pending > 0) { return source + ": GPU readback pending."; }
            int visible = 0;
            int drawn = 0;
            for (int i = 0; i < m_Drawn.Length; ++i)
            {
                if (Visible(i)) { ++visible; }
                if (m_Drawn[i]) { ++drawn; }
            }
            int fading = 0;
            for (int i = 0; i < m_Fades.Length; ++i) { fading += (int)m_Fades[i].fading; }
            return source + ": requested " + m_RequestedBackend + ", actual " + m_ActualBackend + ", visible " + visible + ", drawn " + drawn +
                " of " + m_Drawn.Length + ", HZB " + (m_Hzb ? "on" : "off") + ", fade entries " + m_FadeEntries +
                ", invalid weights " + m_InvalidWeights + ", fading species " + fading + ".";
        }

        public string Candidate(in int species, in int candidate)
        {
            if (!isValid) { return "Candidate snapshot is unavailable."; }
            if (candidate >= InstanceCount(species)) { return "Candidate index is outside this tree stream."; }
            int instance = FirstInstance(species) + candidate;
            int cell = m_Data.instanceCell[instance];
            uint state = m_LodState[instance];
            var entries = new System.Text.StringBuilder();
            TreeSpecies tree = m_Data.species[species];
            for (int s = 0; s < tree.lodCount * FoliageLogic.LodBucketCount; ++s)
            {
                int2 segment = m_Segments[tree.firstSegment + s];
                for (int i = segment.x; i < math.csum(segment); ++i)
                {
                    if ((m_Arena[i] & FoliageLogic.TreeEntryIndex) != instance) { continue; }
                    entries.Append(" LOD ").Append(s / FoliageLogic.LodBucketCount).Append(' ').Append((LodBucket)(s % FoliageLogic.LodBucketCount));
                    if ((m_Arena[i] >> 24) == 0) { continue; }
                    entries.Append((m_Arena[i] & FoliageLogic.TreeEntrySide) != 0 ? " in " : " out ").Append(((m_Arena[i] >> 24) / 255f).ToString("F3"));
                }
            }
            return "Candidate " + candidate + ", cell " + cell + " flags " + m_CellFlags[cell] + ", instance " + (Visible(instance) ? "visible" : "rejected") +
                ", LOD " + FoliageLogic.LodHold(state) + " to " + FoliageLogic.LodNow(state) + ", entries" + (entries.Length == 0 ? " none" : entries.ToString()) + ".";
        }

        public string Rejections(in int species, in int limit)
        {
            if (!isValid) { return "Rejections are unavailable."; }
            var text = new System.Text.StringBuilder();
            int total = 0;
            int count = InstanceCount(species);
            for (int i = 0; i < count; ++i)
            {
                int instance = FirstInstance(species) + i;
                if (!Visible(instance) || m_Drawn[instance]) { continue; }
                ++total;
                if (total <= limit) { text.Append(" #").Append(i).Append(" cell ").Append(m_Data.instanceCell[instance]); }
            }
            return total + " visible candidates absent from the final index:" + text;
        }

        public static Color CellColor(in uint flags, in bool gpu)
        {
            if ((flags & FoliageLogic.CellFrustum) == 0) { return Color.red; }
            if ((flags & FoliageLogic.CellTerrain) == 0) { return Color.magenta; }
            return gpu && (flags & 4) == 0 ? Color.cyan : Color.green;
        }

        public static Color LodColor(in uint state)
        {
            return (state & 0x1000u) == 0 ? Color.red : Geometry.LODColors[math.min(FoliageLogic.LodNow(state), Geometry.LODColors.Length - 1)];
        }

        public Color CellColor(in int cell)
        {
            return CellColor(m_CellFlags[cell], m_ActualBackend == TreeVisibilityBackend.GPU);
        }

        public Color InstanceColor(in int instance)
        {
            if (Visible(instance)) { return m_Drawn[instance] ? LodColor(m_LodState[instance]) : Color.cyan; }
            uint flags = m_CellFlags[m_Data.instanceCell[instance]];
            return (flags & FoliageLogic.CellVisible) == FoliageLogic.CellFrustum ? Color.magenta : Color.red;
        }
    }
}
#endif
