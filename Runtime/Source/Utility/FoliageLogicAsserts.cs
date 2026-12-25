using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace Landscape.FoliagePipeline
{
    public static class FoliageLogicAsserts
    {
        static bool s_Evaluated;

        public static void Evaluate()
        {
            if (s_Evaluated) { return; }
            s_Evaluated = true;
            AssertAssetPages();
            AssertGrassScatter();
            AssertGrassRuns();
            AssertGrassDensityScale();
            AssertResidencyBudget();
            AssertGrassResidencyDemand();
            AssertTreeAsset();
            AssertTreeOrder();
            AssertTreeLod();
            AssertDistanceFade();
            AssertTemporalCatchUp();
            AssertTreeArena();
            AssertCellTerrain();
        }

        static void AssertAssetPages()
        {
            const int resolution = 8;
            const int numSection = 8;
            byte[] source = new byte[resolution * resolution];
            byte[] baseDensity = new byte[source.Length];
            byte[] reconstructed = new byte[source.Length];
            for (int y = 0; y < resolution; ++y)
            {
                for (int x = 0; x < resolution; ++x)
                {
                    int index = (y * resolution) + x;
                    source[index] = (byte)(1 + ((x + (2 * y)) % 9));
                    baseDensity[index] = FoliageAssetCodec.BaseDensity(source[index], x, y, 2);
                    reconstructed[index] = baseDensity[index];
                }
            }

            GrassDensityPage basePage = FoliageAssetCodec.CreateGrassPage(2, resolution, numSection, -1, -1, baseDensity);
            GrassDensityPage restoredBase = FoliageAssetCodec.DecodeGrass(FoliageAssetCodec.EncodeGrass(basePage), 2, resolution, numSection, -1, -1);
            if (restoredBase.density.Length != source.Length) { Fail("base grass asset must cover its Terrain"); }

            for (int pageX = 0; pageX < FoliageAssetCodec.PageAxis; ++pageX)
            {
                for (int pageY = 0; pageY < FoliageAssetCodec.PageAxis; ++pageY)
                {
                    byte[] detailDensity = new byte[4];
                    for (int y = 0; y < 2; ++y)
                    {
                        for (int x = 0; x < 2; ++x)
                        {
                            int globalX = (pageX * 2) + x;
                            int globalY = (pageY * 2) + y;
                            int globalIndex = (globalY * resolution) + globalX;
                            detailDensity[(y * 2) + x] = (byte)(source[globalIndex] - baseDensity[globalIndex]);
                        }
                    }
                    GrassDensityPage page = FoliageAssetCodec.CreateGrassPage(2, resolution, numSection, pageX, pageY, detailDensity);
                    GrassDensityPage restored = FoliageAssetCodec.DecodeGrass(FoliageAssetCodec.EncodeGrass(page), 2, resolution, numSection, pageX, pageY);
                    int densityTotal = 0;
                    for (int i = 0; i < restored.density.Length; ++i) { densityTotal += restored.density[i]; }
                    if (densityTotal != restored.instanceCount) { Fail("detail page instance count must match density"); }
                    for (int y = 0; y < 2; ++y)
                    {
                        for (int x = 0; x < 2; ++x)
                        {
                            int globalIndex = (((pageY * 2) + y) * resolution) + (pageX * 2) + x;
                            reconstructed[globalIndex] += restored.density[(y * 2) + x];
                        }
                    }
                }
            }
            for (int i = 0; i < source.Length; ++i)
            {
                if (source[i] != reconstructed[i]) { Fail("base plus detail pages must reconstruct source density"); }
            }
        }

        static void AssertGrassDensityScale()
        {
            for (byte density = 0; density < 16; ++density)
            {
                int previous = 0;
                for (int step = 0; step <= 8; ++step)
                {
                    int count = FoliageLogic.ScaleGrassCount(density, step * 8192, 7, 3, 2, 1);
                    if (count < previous || count > density) { Fail("grass density count must grow monotonically with quality"); }
                    previous = count;
                }
                if (previous != density) { Fail("full grass quality must reach baked density"); }
            }
        }

        static void AssertResidencyBudget()
        {
            FoliageResidency.PageLease[] leases = new FoliageResidency.PageLease[FoliageResidency.DefaultDetailPageBudget];
            for (int i = 0; i < leases.Length; ++i)
            {
                if (!FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out leases[i])) { Fail("detail page pool must admit its full budget"); }
            }
            if (!FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue - 1, out FoliageResidency.PageLease otherSpecies))
            {
                Fail("different grass species must have independent page budgets");
            }
            if (FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out FoliageResidency.PageLease excess))
            {
                FoliageResidency.ReleaseDetailPageSlot(excess);
                Fail("detail page pool must reject a ninth page per grass species");
            }
            FoliageResidency.ReleaseDetailPageSlot(leases[0]);
            if (!FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out FoliageResidency.PageLease replacement))
            {
                Fail("released page slot must allow reload");
            }
            FoliageResidency.ReleaseDetailPageSlot(replacement);
            FoliageResidency.ReleaseDetailPageSlot(otherSpecies);
            for (int i = 1; i < leases.Length; ++i) { FoliageResidency.ReleaseDetailPageSlot(leases[i]); }

            FoliageRenderSettings settings = new FoliageRenderSettings();
            settings.grassDetailPageBudget = 3;
            FoliageResidency.ApplySettings(settings);
            FoliageResidency.PageLease[] reduced = new FoliageResidency.PageLease[3];
            for (int i = 0; i < reduced.Length; ++i)
            {
                if (!FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out reduced[i]))
                {
                    Fail("runtime detail budget must admit its configured page count");
                }
            }
            if (FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out excess))
            {
                FoliageResidency.ReleaseDetailPageSlot(excess);
                Fail("runtime detail budget must reject an excess page");
            }
            for (int i = 0; i < reduced.Length; ++i) { FoliageResidency.ReleaseDetailPageSlot(reduced[i]); }
            settings.grassDetailPageBudget = 0;
            FoliageResidency.ApplySettings(settings);
            if (FoliageResidency.TryAcquireDetailPageSlot(ulong.MaxValue, out excess))
            {
                FoliageResidency.ReleaseDetailPageSlot(excess);
                Fail("zero detail budget must retain only the grass base layer");
            }
            settings.grassDetailPageBudget = FoliageResidency.DefaultDetailPageBudget;
            FoliageResidency.ApplySettings(settings);
        }

        static void AssertGrassResidencyDemand()
        {
            if (!FoliageResidency.IsResidentCameraType(CameraType.Game) || !FoliageResidency.IsResidentCameraType(CameraType.VR) ||
                FoliageResidency.IsResidentCameraType(CameraType.SceneView) || FoliageResidency.IsResidentCameraType(CameraType.Preview) ||
                FoliageResidency.IsResidentCameraType(CameraType.Reflection))
            {
                Fail("only runtime rendering cameras may consume foliage residency");
            }

            const int numSection = 4;
            BoundSection[] bounds = new BoundSection[numSection * numSection];
            GrassSection[] sections = new GrassSection[bounds.Length];
            for (int x = 0; x < numSection; ++x)
            {
                for (int y = 0; y < numSection; ++y)
                {
                    int index = FoliageLogic.CellIndex(x, y, numSection);
                    bounds[index].boundBox = new Aabb(new float3(x, 0f, y), new float3(1f, 1f, 1f));
                    sections[index] = new GrassSection();
                    sections[index].count = 1;
                }
            }
            float3 origin = new float3(0f, 0.5f, 0f);
            Plane[] broad = { new Plane(Vector3.right, 100f) };
            if (!FoliageResidency.PageDemand(bounds, sections, numSection, 0, 0, origin, broad, 2f, out bool visible, out float distance) ||
                !visible || distance != 0f)
            {
                Fail("near grass page must be visible and eligible");
            }
            if (FoliageResidency.PageDemand(bounds, sections, numSection, 3, 3, origin, broad, 2f, out _, out _))
            {
                Fail("grass page beyond draw distance must not consume residency");
            }
            Plane[] clipped = { new Plane(Vector3.right, -2f) };
            if (!FoliageResidency.PageDemand(bounds, sections, numSection, 1, 0, origin, clipped, 2f, out visible, out _) || visible)
            {
                Fail("near clipped grass page may prefetch but cannot outrank visible pages");
            }
            sections[0].count = 0;
            if (FoliageResidency.PageDemand(bounds, sections, numSection, 0, 0, origin, broad, 2f, out _, out _))
            {
                Fail("empty grass page must not consume residency");
            }
        }

        static void AssertGrassScatter()
        {
            const int resolution = 32;
            const int numSection = 8;
            byte[] texels = new byte[64];
            for (int i = 0; i < texels.Length; ++i) { texels[i] = (byte)(i % 5); }
            var layout = new GrassPageLayout(3, 1, 2, resolution, numSection);
            float2 pixelSize = new float2(0.5f, 0.25f);
            float2 origin = new float2(-120f, 40f);
            if (layout.texels.x != 8 || layout.texels.y != 16 || layout.cells.x != 2 || layout.cells.y != 4 || layout.cellCount != 4 ||
                new GrassPageLayout(3, -1, -1, resolution, numSection).cellCount != numSection * numSection)
            {
                Fail("a grass page must cover its own quarter of the grid and the base layer the whole grid");
            }

            var density = new NativeArray<byte>(texels, Allocator.TempJob);
            var counts = new NativeArray<int>(layout.cellCount, Allocator.TempJob);
            var offsets = new NativeArray<int>(layout.cellCount, Allocator.TempJob);
            var elements = new NativeArray<GrassElement>(256, Allocator.TempJob);
            try
            {
                var countJob = new GrassPageCountJob();
                {
                    countJob.page = layout;
                    countJob.scaleQ = 65536;
                    countJob.density = density;
                    countJob.counts = counts;
                }
                var offsetJob = new GrassPageOffsetJob();
                {
                    offsetJob.counts = counts;
                    offsetJob.offsets = offsets;
                }
                var scatterJob = new GrassPageScatterJob();
                {
                    scatterJob.page = layout;
                    scatterJob.scaleQ = 65536;
                    scatterJob.pixelSize = pixelSize;
                    scatterJob.terrainOrigin = origin;
                    scatterJob.density = density;
                    scatterJob.offsets = offsets;
                    scatterJob.elements = elements;
                }
                JobHandle handle = countJob.Schedule(layout.cellCount, 1);
                scatterJob.Schedule(layout.cellCount, 1, offsetJob.Schedule(handle)).Complete();

                int total = 0;
                for (int i = 0; i < layout.cellCount; ++i)
                {
                    if (offsets[i] != total) { Fail("grass cells must be packed back to back"); }
                    int4 cell = layout.CellTexels(layout.Cell(i));
                    for (int j = offsets[i]; j < offsets[i] + counts[i]; ++j)
                    {
                        float2 texel = layout.texels.xy + (new float2(elements[j].position & 0xffffu, elements[j].position >> 16) / 65536f * 8f);
                        if (math.any(texel < cell.xy) || math.any(texel >= cell.zw)) { Fail("a decoded grass instance must stay inside its cell"); }
                    }
                    total += counts[i];
                }
                int expected = 0;
                for (int i = 0; i < texels.Length; ++i) { expected += texels[i]; }
                if (total != expected) { Fail("full density must scatter every baked instance"); }
            }
            finally
            {
                density.Dispose();
                counts.Dispose();
                offsets.Dispose();
                elements.Dispose();
            }

            GrassElement element = new GrassElement(new float2(0.25f, 0.999999f), 0.5f, 0.75f);
            if (element.position != (16384u | (65535u << 16)) || element.shape != (32768u | (24576u << 16)))
            {
                Fail("a grass element packs 16-bit positions, 16-bit yaw and 15-bit size");
            }
        }

        static void ExpectRuns(in GrassPageLayout page, int[] counts, byte[] visible, in int expectedRuns, string message)
        {
            int[] offsets = new int[counts.Length];
            for (int i = 1; i < counts.Length; ++i) { offsets[i] = offsets[i - 1] + counts[i - 1]; }
            DrawRun[] runs = new DrawRun[counts.Length];
            int runCount = FoliageLogic.MergeVisibleRuns(page, offsets, counts, visible, runs);
            if (runCount != expectedRuns) { Fail(message); }
            for (int i = 0; i < counts.Length; ++i)
            {
                int2 cell = page.Cell(i);
                bool drawn = false;
                for (int j = 0; j < runCount; ++j) { drawn |= offsets[i] >= runs[j].start && offsets[i] < runs[j].start + runs[j].count; }
                if (counts[i] > 0 && drawn != (visible[FoliageLogic.CellIndex(cell.x, cell.y, page.numSection)] != 0)) { Fail("grass runs must cover exactly the visible cells"); }
            }
        }

        static void AssertGrassRuns()
        {
            const int numSection = 8;
            var basePage = new GrassPageLayout(0, -1, -1, 32, numSection);
            var detailPage = new GrassPageLayout(0, 1, 2, 32, numSection);
            int[] counts = new int[numSection * numSection];
            byte[] visible = new byte[counts.Length];
            for (int i = 0; i < counts.Length; ++i)
            {
                counts[i] = 2;
                visible[i] = 1;
            }
            int[] detailCounts = { 2, 0, 3, 1 };
            ExpectRuns(basePage, counts, visible, 1, "a fully visible page must be one run");
            ExpectRuns(detailPage, detailCounts, visible, 1, "an empty cell must bridge a run");
            visible[FoliageLogic.CellIndex(2, 5, numSection)] = 0;
            ExpectRuns(detailPage, detailCounts, visible, 1, "an empty hidden cell must bridge a run");
            visible[FoliageLogic.CellIndex(3, 4, numSection)] = 0;
            ExpectRuns(detailPage, detailCounts, visible, 2, "a hidden cell with instances must split a run");
            for (int i = 0; i < counts.Length; ++i) { visible[i] = (byte)(i % 2); }
            ExpectRuns(basePage, counts, visible, counts.Length / 2, "alternating cells must not merge");
        }

        static unsafe void AssertTreeLod()
        {
            float4x4 cameraProjection = Geometry.GetProjectionMatrix(60f, 1920f, 1080f, 0.2f, 1024f);
            if (math.abs(cameraProjection.c1.y - 1.7320508f) > 0.001f ||
                math.abs(cameraProjection.c0.x - 0.9742786f) > 0.001f)
            {
                Fail("tree LOD projection must use vertical field of view in degrees and the camera aspect ratio");
            }

            float4x4 orthographicProjection = new float4x4(new float4(0.05f, 0f, 0f, 0f),
                new float4(0f, 0.05f, 0f, 0f), new float4(0f, 0f, 1f, 0f), new float4(0f, 0f, 0f, 1f));
            float nearRadius = Geometry.ComputeBoundsScreenRadiusSquared(new Aabb(new float3(0f, 0f, 5f), new float3(2f)), Geometry.GetLodView(float3.zero, orthographicProjection));
            float farRadius = Geometry.ComputeBoundsScreenRadiusSquared(new Aabb(new float3(0f, 0f, 50f), new float3(2f)), Geometry.GetLodView(float3.zero, orthographicProjection));
            if (math.abs(nearRadius - 0.000625f) > 0.000001f || math.abs(nearRadius - farRadius) > 0.000001f)
            {
                Fail("orthographic tree LOD screen size must not vary with camera distance");
            }

            float* screenSizes = stackalloc float[] { 0.8f, 0.4f, 0.1f };
            if (FoliageLogic.ComputeLodIndexHysteresis(0.19f * 0.19f, screenSizes, 3, 0, 0.08f) != 0 ||
                FoliageLogic.ComputeLodIndexHysteresis(0.18f * 0.18f, screenSizes, 3, 0, 0.08f) != 1)
            {
                Fail("coarsening LOD must cross the lower screen threshold");
            }
            if (FoliageLogic.ComputeLodIndexHysteresis(0.21f * 0.21f, screenSizes, 3, 1, 0.08f) != 1 ||
                FoliageLogic.ComputeLodIndexHysteresis(0.22f * 0.22f, screenSizes, 3, 1, 0.08f) != 0)
            {
                Fail("refining LOD must cross the upper screen threshold");
            }
            if (FoliageLogic.ComputeLodIndexHysteresis(0.01f * 0.01f, screenSizes, 3, 0, 0.08f) != 2)
            {
                Fail("a large screen-size jump must reach the final LOD");
            }

            float4x4 projection = float4x4.identity;
            float4x4 changedProjection = float4x4.identity;
            changedProjection.c0.x = 1.2f;
            if (FoliageLogic.ViewDiscontinuous(new float3(0), new float3(7, 0, 0), projection, projection, 512f) ||
                !FoliageLogic.ViewDiscontinuous(new float3(0), new float3(10, 0, 0), projection, projection, 512f) ||
                !FoliageLogic.ViewDiscontinuous(new float3(0), new float3(100, 0, 0), projection, projection, 512f) ||
                !FoliageLogic.ViewDiscontinuous(new float3(0), new float3(0), projection, changedProjection, 100f))
            {
                Fail("teleport and projection changes must hard-cut the LOD view");
            }
        }

        static void AssertTreeOrder()
        {
            if (FoliageLogic.Morton2(1, 0) == FoliageLogic.Morton2(0, 1)) { Fail("Morton2 must distinguish swapped axes"); }
            if (FoliageLogic.MortonFromLocal(0f, 0f, 16f) >= FoliageLogic.MortonFromLocal(8f, 0f, 16f)) { Fail("Morton along +X must increase"); }
            if (FoliageLogic.VisibilityChunkCount(0) != 0 || FoliageLogic.VisibilityChunkCount(64) != 1 || FoliageLogic.VisibilityChunkCount(65) != 2)
            {
                Fail("chunk count is ceil(n/64)");
            }
#if UNITY_EDITOR
            TreeSector sector = new TreeSector();
            sector.transforms = new List<InstanceTransform>();
            float2[] points = { new float2(15f, 15f), new float2(1f, 9f), new float2(3f, 1f), new float2(1f, 1f), new float2(9f, 1f), new float2(1f, 3f) };
            for (int i = 0; i < points.Length; ++i) { sector.transforms.Add(TreeAt(new float3(points[i].x, i, points[i].y) + new float3(100f, 0f, 200f))); }
            int[] cellCounts = sector.SortTransforms(2, 16, new float3(100f, 0f, 200f));
            int[] expected = { 3, 2, 5, 4, 1, 0 };
            if (cellCounts.Length != 4 || cellCounts[0] != 3 || cellCounts[1] != 1 || cellCounts[2] != 1 || cellCounts[3] != 1)
            {
                Fail("baked trees must be counted per occupied cell");
            }
            for (int i = 0; i < expected.Length; ++i)
            {
                if ((int)sector.transforms[i].position.y != expected[i]) { Fail("baked trees must be ordered by cell, then Morton"); }
            }
#endif
        }

        static InstanceTransform TreeAt(in float3 position)
        {
            return new InstanceTransform(position, float3.zero, new float3(1f));
        }

        static unsafe void AssertTreeAsset()
        {
            var candidates = new List<InstanceTransform>();
            candidates.Add(new InstanceTransform(new float3(3, 4, 5), new float3(0, 1, 0), new float3(2, 3, 2)));
            candidates.Add(TreeAt(new float3(6, 7, 8)));
            var bytes = new NativeArray<byte>(FoliageAssetCodec.EncodeTree(1, candidates, new int[] { 2 }), Allocator.Temp);
            var broken = new NativeArray<byte>(FoliageAssetCodec.EncodeTree(1, candidates, new int[] { 1 }), Allocator.Temp);
            try
            {
                TreeAssetView view = FoliageAssetCodec.OpenTree(bytes, 1);
                if (view.instanceCount != 2 || view.cellCount != 1 || view.cellCounts[0] != 2 ||
                    !view.transforms[0].rotation.Equals(candidates[0].rotation) || !view.transforms[1].position.Equals(candidates[1].position))
                {
                    Fail("tree candidate asset must round-trip transforms");
                }
                if (!RejectsTree(bytes, 0) || !RejectsTree(broken, 1) || !RejectsTree(bytes.GetSubArray(0, bytes.Length - 4), 1))
                {
                    Fail("a tree asset that does not match its header must be rejected");
                }
            }
            finally
            {
                bytes.Dispose();
                broken.Dispose();
            }
        }

        static bool RejectsTree(NativeArray<byte> bytes, in int treeIndex)
        {
            try { FoliageAssetCodec.OpenTree(bytes, treeIndex); }
            catch (System.IO.InvalidDataException) { return true; }
            return false;
        }

        static unsafe void AssertDistanceFade()
        {
            float* sizes = stackalloc float[] { 1f, 0.6f, 0.3f };
            const float far = 0.09f;
            const float middleFar = 0.0225f;
            const float band = far + (0.25f * (1f - far));
            const float middleBand = middleFar + (0.25f * (far - middleFar));
            ExpectDistance(0.9f, sizes, 7, 0, 0, 0f, "coverage above the band stays on the fine stable lod");
            ExpectDistance(band, sizes, 7, 0, 0, 0f, "the band edge stays on the fine stable lod");
            ExpectDistance(far * 1.001f, sizes, 7, 1, 1, 0f, "the far edge snaps to the next stable lod");
            float sample = 0.15f;
            float expected = (math.rsqrt(far) - math.rsqrt(sample)) / (math.rsqrt(far) - math.rsqrt(band));
            ExpectDistance(sample, sizes, 7, 0, 1, expected, "distance fade interpolates the inverse square root of squared coverage");
            if (math.abs(expected - ((sample - far) / (band - far))) < 1e-3f)
            {
                Fail("distance fade must not interpolate linearly in squared screen coverage");
            }
            float middleSample = 0.03f;
            float middleX = (math.rsqrt(middleFar) - math.rsqrt(middleSample)) / (math.rsqrt(middleFar) - math.rsqrt(middleBand));
            ExpectDistance(middleSample, sizes, 7, 1, 2, middleX, "the middle lod fades into the coarse lod");
            ExpectDistance(0.001f, sizes, 7, 2, 2, 0f, "the last lod stays stable until distance cull");
            ExpectDistance(sample, sizes, 5, 0, 0, 0f, "a lod pair without dither stays on the hard lod");
            if (FoliageLogic.QuantizeFadeWeight(0f) != 1u || FoliageLogic.QuantizeFadeWeight(1f) != 255u)
            {
                Fail("a fade entry must keep a non-zero weight so one side of the pair always covers each pixel");
            }
        }

        static unsafe void ExpectDistance(float screen, float* sizes, uint ditherMask, int hold, int now, float weight, string message)
        {
            int actualHold = FoliageLogic.ComputeDistanceLod(screen, sizes, 3, ditherMask, 0.25f, out int actualNow, out uint actualWeight);
            if (actualHold != hold || actualNow != now || (hold != now && math.abs((actualWeight / 255f) - weight) > 0.003f)) { Fail(message); }
        }

        // One species with three LODs, driven through the asset, the build jobs and the CPU visibility chain.
        class TreeFixture : IDisposable
        {
            public readonly TreeFieldData data;
            public readonly TreeVisibilityCpu backend;
            public readonly TreeView view = new TreeView();
            public TreeViewSettings settings;
            private NativeArray<byte> m_Asset;

            public TreeFixture(List<InstanceTransform> trees, int[] cellCounts, in TreeLodFadeMode fadeMode)
            {
                m_Asset = new NativeArray<byte>(FoliageAssetCodec.EncodeTree(0, trees, cellCounts), Allocator.Persistent);
                data = new TreeFieldData(1, new float[1], 1, float3.zero, new float3(1f));
                MeshLodInfo[] lodInfos = new MeshLodInfo[3];
                lodInfos[0].screenSize = 1f;
                lodInfos[1].screenSize = 0.4f;
                lodInfos[2].screenSize = 0.1f;
                data.AddSpecies(0, FoliageAssetCodec.OpenTree(m_Asset, 0), new Aabb(float3.zero, new float3(1f)), lodInfos, 7u);
                data.ScheduleBuild().Complete();
                data.ReleaseBuild();
                backend = new TreeVisibilityCpu(data);
                view.cpu = new TreeCpuView(data);
                settings.cullDistance = 512f;
                settings.lodHysteresis = 0.08f;
                settings.fadeWidth = 0.25f;
                settings.fadeDuration = 1f;
                settings.deltaTime = 0.5f;
                settings.allowFade = true;
                settings.fadeMode = fadeMode;
            }

            public unsafe void Run(in float3 origin, in float4 colorPlane, params float4[] cascadePlanes)
            {
                FrustumPlane* planes = stackalloc FrustumPlane[1];
                FrustumPlane* shadowPlanes = stackalloc FrustumPlane[4 * TreeVisibilityGpu.MaxPlanes];
                planes[0].normalDist = colorPlane;
                FoliageView foliage = default;
                foliage.origin = origin;
                foliage.lodProjection = float4x4.PerspectiveFov(math.radians(90f), 1f, 0.1f, 1000f);
                foliage.planes = planes;
                foliage.planeCount = 1;
                foliage.shadowPlanes = shadowPlanes;
                for (int i = 0; i < cascadePlanes.Length; ++i)
                {
                    shadowPlanes[i * TreeVisibilityGpu.MaxPlanes].normalDist = cascadePlanes[i];
                    foliage.shadowPlaneCounts[i] = 1;
                }
                view.Begin(foliage, settings);
                view.advance = true;
                backend.Cull(view, foliage, settings).Complete();
            }

            public int ViewTotal(in int viewIndex)
            {
                int total = 0;
                for (int i = 0; i < data.segmentsPerView; ++i) { total += backend.Segment(viewIndex, i).y; }
                return total;
            }

            public uint Entry(in int viewIndex, in int lod, in LodBucket bucket, in int slot)
            {
                int2 segment = backend.Segment(viewIndex, (lod * FoliageLogic.LodBucketCount) + (int)bucket);
                return slot < segment.y ? backend.arena[segment.x + slot] : uint.MaxValue;
            }

            public void Dispose()
            {
                view.Dispose();
                backend.Release();
                data.Release();
                m_Asset.Dispose();
            }
        }

        static void AssertTemporalCatchUp()
        {
            float4 everything = new float4(0, 0, 0, 1);
            var trees = new List<InstanceTransform>();
            trees.Add(TreeAt(new float3(0, 0, 6)));
            using (var fixture = new TreeFixture(trees, new int[] { 1 }, TreeLodFadeMode.Temporal))
            {
                float3 near = new float3(0, 0, 5);
                fixture.Run(near, everything);
                for (int stage = 0; stage < 4; ++stage)
                {
                    int previous = FoliageLogic.LodStable(fixture.view.cpu.lodState[0]);
                    int target = stage < 2 ? previous + 1 : previous - 1;
                    for (int frame = 0; frame < 3; ++frame)
                    {
                        fixture.Run(stage < 2 ? float3.zero : near, everything);
                        uint state = fixture.view.cpu.lodState[0];
                        int expected = frame == 2 ? target : previous;
                        if (FoliageLogic.LodHold(state) != expected || FoliageLogic.LodNow(state) != target || FoliageLogic.LodStable(state) != expected ||
                            math.abs(fixture.view.cpu.fades[0].alpha - (frame * 0.5f)) > 1e-6f)
                        {
                            Fail("continuous temporal motion must finish each adjacent fade before advancing or reversing");
                        }
                        uint weight = FoliageLogic.QuantizeFadeWeight(1f - (frame * 0.5f)) << 24;
                        if (frame < 2 && (fixture.ViewTotal(0) != 2 || fixture.Entry(0, previous, LodBucket.Fade, 0) != weight ||
                            fixture.Entry(0, target, LodBucket.Fade, 0) != (weight | FoliageLogic.TreeEntrySide)))
                        {
                            Fail("a temporal fade must write one outgoing and one incoming entry with the same weight");
                        }
                        if (frame == 2 && (fixture.ViewTotal(0) != 1 || fixture.Entry(0, target, LodBucket.Stable, 0) != 0u))
                        {
                            Fail("a finished temporal fade must return to one stable entry");
                        }
                    }
                }
                fixture.Run(new float3(0, 0, -100), everything);
                if (FoliageLogic.LodStable(fixture.view.cpu.lodState[0]) != 2 || fixture.view.cpu.fades[0].fading != 0u ||
                    fixture.Entry(0, 2, LodBucket.Stable, 0) != 0u)
                {
                    Fail("discontinuous temporal views must hard-cut directly to the requested lod");
                }
            }
        }

        static void AssertTreeArena()
        {
            float4 everything = new float4(0, 0, 0, 1);
            var trees = new List<InstanceTransform>();
            for (int i = 0; i < 130; ++i) { trees.Add(TreeAt(new float3(i % 8, 0, i < 64 ? 10 : i < 128 ? 200 : 400))); }
            using (var fixture = new TreeFixture(trees, new int[] { 60, 70 }, TreeLodFadeMode.Temporal))
            {
                float4 near = new float4(0, 0, -1, 100);
                float4 far = new float4(0, 0, 1, -150);
                for (int pass = 0; pass < 2; ++pass)
                {
                    fixture.Run(float3.zero, near, everything, far);
                    if (fixture.ViewTotal(0) != 64 || fixture.ViewTotal(1) != 130 || fixture.ViewTotal(2) != 66)
                    {
                        Fail("each view must keep its own casters, including the ones outside the camera");
                    }
                    for (int i = 0; i < 66; ++i)
                    {
                        if (fixture.Entry(2, 2, LodBucket.Stable, i) != 64 + i) { Fail("a segment must keep candidate order across chunks"); }
                    }
                    fixture.Run(float3.zero, near);
                    if (fixture.ViewTotal(0) != 64 || FoliageLogic.LodViews(fixture.view.cpu.lodState[70]) != 0u || fixture.view.cpu.chunkViews[1] == 0)
                    {
                        Fail("a chunk that lost its last view must be processed once more to clear its state");
                    }
                    fixture.Run(float3.zero, near);
                    if (fixture.ViewTotal(0) != 64 || fixture.view.cpu.chunkViews[1] != 0) { Fail("a cleared chunk must stay idle"); }
                }
            }

            trees.Clear();
            trees.Add(TreeAt(new float3(0, 0, 1.1f)));
            using (var fixture = new TreeFixture(trees, new int[] { 1 }, TreeLodFadeMode.Distance))
            {
                fixture.Run(float3.zero, everything, everything);
                uint weight = fixture.Entry(0, 0, LodBucket.Fade, 0);
                if (weight == uint.MaxValue || (weight >> 24) == 0u || fixture.Entry(0, 1, LodBucket.Fade, 0) != (weight | FoliageLogic.TreeEntrySide) ||
                    fixture.Entry(1, 0, LodBucket.Fade, 0) != weight || fixture.Entry(1, 1, LodBucket.Fade, 0) != (weight | FoliageLogic.TreeEntrySide))
                {
                    Fail("the camera and its cascades must share each distance fade pair and weight");
                }
            }
            if (new FoliageRenderSettings().castGrassMainShadows) { Fail("grass shadows must default off"); }
        }

        static void AssertCellTerrain()
        {
            float[] ridge = new float[16];
            ridge[5] = 50f;
            ridge[6] = 50f;
            ridge[9] = 50f;
            ridge[10] = 50f;
            if (CellTerrainFlag(ridge, 4) != FoliageLogic.CellFrustum)
            {
                Fail("ridge between camera and cell must clear the terrain flag");
            }
            if (CellTerrainFlag(new float[16], 4) != FoliageLogic.CellVisible)
            {
                Fail("flat ground must keep a cell sitting on it visible");
            }
        }

        static unsafe byte CellTerrainFlag(float[] heights, in int heightRes)
        {
            var cells = new NativeArray<Aabb>(1, Allocator.TempJob);
            var nativeHeights = new NativeArray<float>(heights, Allocator.TempJob);
            var cellFlags = new NativeArray<byte>(1, Allocator.TempJob);
            try
            {
                FrustumPlane* planes = stackalloc FrustumPlane[1];
                planes[0].normalDist = new float4(0, 0, 0, 1);
                cells[0] = new Aabb(new float3(20.5f, 1.5f, 20.5f), new float3(1f, 1f, 1f));
                var cellJob = new TreeCullCellsJob();
                {
                    cellJob.planes = planes;
                    cellJob.planeCount = 1;
                    cellJob.maxDistance = 512f;
                    cellJob.heightRes = heightRes;
                    cellJob.viewOrigin = new float3(0f, 1f, 0f);
                    cellJob.terrainPos = float3.zero;
                    cellJob.terrainSize = new float3(24f, 50f, 24f);
                    cellJob.cells = cells;
                    cellJob.heights = nativeHeights;
                    cellJob.cellFlags = cellFlags;
                }
                cellJob.Schedule(1, 1).Complete();
                return cellFlags[0];
            }
            finally
            {
                cells.Dispose();
                nativeHeights.Dispose();
                cellFlags.Dispose();
            }
        }

        static void Fail(string message)
        {
            throw new InvalidOperationException("FoliageLogicAsserts: " + message);
        }
    }
}
