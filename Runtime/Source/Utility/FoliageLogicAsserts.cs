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
            AssertGrassCull();
            AssertGrassLayers();
            AssertCascadeOwnership();
            AssertGrassDensityScale();
            AssertResidencyBudget();
            AssertGrassResidencyDemand();
            AssertTreeAsset();
            AssertTreeOrder();
            AssertTreeLod();
            AssertDistanceFade();
            AssertTemporalCatchUp();
            AssertTreeArena();
            AssertCellCull();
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
            if (new FoliageRenderSettings().grassMemoryBudget != FoliageResidency.DefaultGrassMemoryBudget) { Fail("grass memory budget must default to the residency default"); }
            var pages = new List<FoliageResidency.PageCandidate>();
            for (int i = 0; i < 5; ++i)
            {
                FoliageResidency.PageCandidate page = default;
                page.species = i;
                page.visible = i != 1;
                page.resident = i == 4;
                page.distance = i == 4 ? 440f : 100f * (4 - i);
                page.bytes = i == 0 ? 1 : 10;
                pages.Add(page);
            }
            pages.Sort(FoliageResidency.ComparePages);
            int[] expected = { 3, 2, 4, 0, 1 };
            for (int i = 0; i < expected.Length; ++i)
            {
                if (pages[i].species != expected[i]) { Fail("grass pages must rank by visibility, then distance with a residency bias"); }
            }
            if (FoliageResidency.PagesWithinBudget(pages, 41) != 5 || FoliageResidency.PagesWithinBudget(pages, 40) != 4 ||
                FoliageResidency.PagesWithinBudget(pages, 25) != 2 || FoliageResidency.PagesWithinBudget(pages, 0) != 0 || FoliageResidency.PagesWithinBudget(pages, -10) != 0)
            {
                Fail("the grass budget must admit the ranked prefix that fits and stop there");
            }

            const long mebibyte = 1024 * 1024;
            if (!FoliageResidency.TryReserveUpload(-10, 6 * mebibyte) || FoliageResidency.TryReserveUpload(-10, 1) ||
                !FoliageResidency.TryReserveUpload(-9, 3 * mebibyte) || !FoliageResidency.TryReserveUpload(-9, mebibyte) || FoliageResidency.TryReserveUpload(-9, 1))
            {
                Fail("a frame uploads at least one grass page and at most 4 MiB beyond it");
            }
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
            GrassDensity scale = new GrassDensity(1f, 0.25f);
            float2 pixelSize = new float2(0.5f, 0.25f);
            float2 origin = new float2(-120f, 40f);
            if (layout.texels.x != 8 || layout.texels.y != 16 || layout.cells.x != 2 || layout.cells.y != 4 || layout.cellCount != 4 ||
                new GrassPageLayout(3, -1, -1, resolution, numSection).cellCount != numSection * numSection)
            {
                Fail("a grass page must cover its own quarter of the grid and the base layer the whole grid");
            }

            var density = new NativeArray<byte>(texels, Allocator.TempJob);
            var counts = new NativeArray<int>(layout.cellCount * 2, Allocator.TempJob);
            var offsets = new NativeArray<int>(layout.cellCount * 2, Allocator.TempJob);
            var elements = new NativeArray<GrassElement>(256, Allocator.TempJob);
            try
            {
                var countJob = new GrassPageCountJob();
                {
                    countJob.page = layout;
                    countJob.scale = scale;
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
                    scatterJob.scale = scale;
                    scatterJob.pixelSize = pixelSize;
                    scatterJob.terrainOrigin = origin;
                    scatterJob.density = density;
                    scatterJob.offsets = offsets;
                    scatterJob.elements = elements;
                }
                JobHandle handle = countJob.Schedule(layout.cellCount, 1);
                scatterJob.Schedule(layout.cellCount, 1, offsetJob.Schedule(handle)).Complete();

                int total = 0;
                int lasting = 0;
                for (int i = 0; i < counts.Length; ++i)
                {
                    if (offsets[i] != total) { Fail("grass cells must be packed back to back, lasting layer first"); }
                    bool fading = i >= layout.cellCount;
                    int4 cell = layout.CellTexels(layout.Cell(i % layout.cellCount));
                    for (int j = offsets[i]; j < offsets[i] + counts[i]; ++j)
                    {
                        float2 steps = new float2(elements[j].position & 0xffffu, elements[j].position >> 16);
                        float2 texel = layout.texels.xy + (steps + 0.5f) / 65536f * 8f;
                        if (math.any(texel < cell.xy) || math.any(texel >= cell.zw)) { Fail("a decoded grass instance must stay inside its cell"); }
                        if ((elements[j].shape >> 31 != 0) != fading) { Fail("a grass instance must carry the layer it is stored in"); }
                    }
                    total += counts[i];
                    lasting += fading ? 0 : counts[i];
                }
                int expected = 0;
                for (int i = 0; i < texels.Length; ++i) { expected += texels[i]; }
                if (total != expected) { Fail("full density must scatter every baked instance"); }
                if (math.abs(lasting - (expected * 0.25f)) > expected * 0.1f) { Fail("the lasting layer must hold the material's fade density"); }
            }
            finally
            {
                density.Dispose();
                counts.Dispose();
                offsets.Dispose();
                elements.Dispose();
            }

            GrassElement element = new GrassElement(new float2(0.25f, 0.999999f), 0.5f, 0.75f, false);
            GrassElement fadingElement = new GrassElement(new float2(0.25f, 0.999999f), 0.5f, 0.75f, true);
            if (element.position != (16384u | (65535u << 16)) || element.shape != (32768u | (24576u << 16)) || fadingElement.shape != (element.shape | 0x80000000u))
            {
                Fail("a grass element packs 16-bit positions, 16-bit yaw, 15-bit size and its layer");
            }
        }

        static void ExpectRuns(in GrassPageLayout page, int[] counts, byte[] layers, in int expectedRuns, string message)
        {
            int[] offsets = new int[counts.Length];
            for (int i = 1; i < counts.Length; ++i) { offsets[i] = offsets[i - 1] + counts[i - 1]; }
            DrawRun[] runs = new DrawRun[counts.Length];
            int runCount = FoliageLogic.MergeVisibleRuns(page, offsets, counts, layers, runs);
            if (runCount != expectedRuns) { Fail(message); }
            for (int i = 0; i < counts.Length; ++i)
            {
                int2 cell = page.Cell(i % page.cellCount);
                bool visible = (layers[FoliageLogic.CellIndex(cell.x, cell.y, page.numSection)] & (i < page.cellCount ? 1 : 2)) != 0;
                bool drawn = false;
                for (int j = 0; j < runCount; ++j) { drawn |= offsets[i] >= runs[j].start && offsets[i] < runs[j].start + runs[j].count; }
                if (counts[i] > 0 && drawn != visible) { Fail("grass runs must cover exactly the visible layers of the visible cells"); }
            }
        }

        static void AssertGrassRuns()
        {
            const int numSection = 8;
            var basePage = new GrassPageLayout(0, -1, -1, 32, numSection);
            var detailPage = new GrassPageLayout(0, 1, 2, 32, numSection);
            int[] counts = new int[basePage.cellCount * 2];
            byte[] layers = new byte[basePage.cellCount];
            for (int i = 0; i < counts.Length; ++i) { counts[i] = 2; }
            for (int i = 0; i < layers.Length; ++i) { layers[i] = 3; }
            int[] detailCounts = { 2, 0, 3, 1, 1, 0, 2, 2 };
            ExpectRuns(basePage, counts, layers, 1, "a fully visible page must be one run");
            ExpectRuns(detailPage, detailCounts, layers, 1, "an empty cell must bridge a run");
            layers[FoliageLogic.CellIndex(2, 5, numSection)] = 0;
            ExpectRuns(detailPage, detailCounts, layers, 1, "an empty hidden cell must bridge a run");
            layers[FoliageLogic.CellIndex(3, 4, numSection)] = 1;
            ExpectRuns(detailPage, detailCounts, layers, 2, "a cell without its fading layer must split only the fading run");
            layers[FoliageLogic.CellIndex(3, 4, numSection)] = 0;
            ExpectRuns(detailPage, detailCounts, layers, 3, "a hidden cell must split a run in both layers");
            for (int i = 0; i < layers.Length; ++i) { layers[i] = 1; }
            ExpectRuns(basePage, counts, layers, 1, "a far page must draw only its lasting layer");
            for (int i = 0; i < layers.Length; ++i) { layers[i] = (byte)(i % 2 * 3); }
            ExpectRuns(basePage, counts, layers, layers.Length, "alternating cells must not merge");
        }

        static unsafe void AssertGrassCull()
        {
            BoundSection section;
            section.boundBox = new Aabb(float3.zero, new float3(2f, 1f, 2f));
            FrustumPlane* planes = stackalloc FrustumPlane[6];
            for (int i = 0; i < 6; ++i) { planes[i].normalDist = new float4(0f, 1f, 0f, -1f); }
            var distances = new NativeArray<float>(1, Allocator.TempJob);
            try
            {
                for (int height = 0; height < 2; ++height)
                {
                    var cullingJob = new SectionCullingJob();
                    {
                        cullingJob.reach = new float3(0f, height, 0f);
                        cullingJob.planes = planes;
                        cullingJob.viewOrigin = new float4(4f, 0f, 0f, 1f);
                        cullingJob.viewDistances = distances;
                        cullingJob.cullDistance = 10f;
                        cullingJob.sectionBounds = &section;
                    }
                    cullingJob.Schedule(1, 1).Complete();
                    if (distances[0] != (height == 0 ? float.PositiveInfinity : 3f)) { Fail("a cell whose ground is off screen must stay while its blades reach into view"); }
                }
            }
            finally
            {
                distances.Dispose();
            }
        }

        static void AssertGrassLayers()
        {
            float4 fade = new float4(50f, 20f, 10f, 15f);
            if (FoliageLogic.GrassCellLayers(24.9f, fade) != 3 || FoliageLogic.GrassCellLayers(25f, fade) != 1 ||
                FoliageLogic.GrassCellLayers(69.9f, fade) != 1 || FoliageLogic.GrassCellLayers(70f, fade) != 0 || FoliageLogic.GrassCellLayers(float.PositiveInfinity, fade) != 0)
            {
                Fail("grass layers must stop where the shader has faded them to nothing");
            }
        }

        static void AssertCascadeOwnership()
        {
            float4x4 spheres = new float4x4(new float4(0f, 0f, 0f, 10f), new float4(0f, 0f, 20f, 30f), new float4(0f, 0f, 60f, 80f), default);
            Aabb near = new Aabb(new float3(0f, 0f, 2f), new float3(4f, 2f, 4f));
            Aabb border = new Aabb(new float3(0f, 0f, 10f), new float3(4f, 2f, 4f));
            Aabb far = new Aabb(new float3(0f, 0f, 30f), new float3(4f, 2f, 4f));
            Aabb outside = new Aabb(new float3(0f, 0f, 200f), new float3(4f, 2f, 4f));
            for (int cascade = 0; cascade < 3; ++cascade)
            {
                if (FoliageLogic.CascadeOwnsBox(near, spheres, cascade) != (cascade == 0) || FoliageLogic.CascadeOwnsBox(border, spheres, cascade) != (cascade <= 1) ||
                    FoliageLogic.CascadeOwnsBox(far, spheres, cascade) != (cascade == 1) || FoliageLogic.CascadeOwnsBox(outside, spheres, cascade))
                {
                    Fail("a grass cell must draw into the cascades its shadow is sampled from and no others");
                }
            }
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
            if (FoliageLogic.MortonFromLocal(float2.zero) >= FoliageLogic.MortonFromLocal(new float2(0.5f, 0f))) { Fail("Morton along +X must increase"); }
            if (FoliageLogic.VisibilityChunkCount(0) != 0 || FoliageLogic.VisibilityChunkCount(64) != 1 || FoliageLogic.VisibilityChunkCount(65) != 2)
            {
                Fail("chunk count is ceil(n/64)");
            }
#if UNITY_EDITOR
            TreeSector sector = new TreeSector();
            sector.transforms = new List<InstanceTransform>();
            float2[] points = { new float2(15f, 15f), new float2(1f, 9f), new float2(3f, 1f), new float2(1f, 1f), new float2(9f, 1f), new float2(1f, 3f) };
            for (int i = 0; i < points.Length; ++i) { sector.transforms.Add(TreeAt(new float3(points[i].x, i, points[i].y) + new float3(100f, 0f, 200f))); }
            int[] cellCounts = sector.SortTransforms(2, new float3(100f, 0f, 200f), new float3(16f, 1f, 16f));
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
            using (var fixture = new TreeFixture(trees, new int[] { 1 }, TreeLodFadeMode.Temporal))
            {
                float4 nothing = new float4(0, 0, 0, -1);
                fixture.Run(new float3(0, 0, 5), everything);
                fixture.Run(float3.zero, everything);
                for (int frame = 0; frame < 3; ++frame) { fixture.Run(float3.zero, nothing); }
                fixture.Run(float3.zero, everything);
                if (fixture.ViewTotal(0) != 1 || fixture.Entry(0, 2, LodBucket.Stable, 0) != 0u)
                {
                    Fail("a tree that left every view must return at its current lod instead of fading from its old one");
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

        static void AssertCellCull()
        {
            float3 origin = new float3(0f, 1f, 0f);
            Aabb farCell = new Aabb(new float3(20.5f, 1.5f, 20.5f), new float3(1f, 1f, 1f));
            Aabb wideCell = new Aabb(new float3(12f, 1f, 12f), new float3(24f, 2f, 24f));
            float[] ridge = new float[16];
            ridge[5] = 50f;
            ridge[6] = 50f;
            ridge[9] = 50f;
            ridge[10] = 50f;
            if (CellFlag(ridge, 4, farCell, origin, 512f) != FoliageLogic.CellFrustum)
            {
                Fail("ridge between camera and cell must clear the terrain flag");
            }
            if (CellFlag(new float[16], 4, farCell, origin, 512f) != FoliageLogic.CellVisible)
            {
                Fail("flat ground must keep a cell sitting on it visible");
            }
            if (CellFlag(new float[16], 4, wideCell, origin, 5f) != FoliageLogic.CellVisible || CellFlag(new float[16], 4, wideCell, origin - new float3(6f, 0f, 0f), 5f) != 0)
            {
                Fail("a cell must be kept while any part of it is within the draw distance");
            }

            float[] hollow = new float[81];
            for (int i = 0; i < hollow.Length; ++i) { hollow[i] = 50f; }
            hollow[10] = 0f;
            hollow[11] = 0f;
            hollow[19] = 0f;
            hollow[20] = 0f;
            if (CellFlag(hollow, 9, wideCell, new float3(4.5f, 1f, 4.5f), 512f) != FoliageLogic.CellVisible)
            {
                Fail("terrain must never occlude the cell the camera stands in");
            }
        }

        static unsafe byte CellFlag(float[] heights, in int heightRes, in Aabb cell, in float3 viewOrigin, in float maxDistance)
        {
            var cells = new NativeArray<Aabb>(1, Allocator.TempJob);
            var nativeHeights = new NativeArray<float>(heights, Allocator.TempJob);
            var cellFlags = new NativeArray<byte>(1, Allocator.TempJob);
            try
            {
                FrustumPlane* planes = stackalloc FrustumPlane[1];
                planes[0].normalDist = new float4(0, 0, 0, 1);
                cells[0] = cell;
                var cellJob = new TreeCullCellsJob();
                {
                    cellJob.planes = planes;
                    cellJob.planeCount = 1;
                    cellJob.maxDistance = maxDistance;
                    cellJob.heightRes = heightRes;
                    cellJob.viewOrigin = viewOrigin;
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
