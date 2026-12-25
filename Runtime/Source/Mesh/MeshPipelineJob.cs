using System;
using Unity.Jobs;
using Unity.Burst;
using UnityEngine;
using Unity.Collections;
using Unity.Mathematics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using Unity.Collections.LowLevel.Unsafe;
using static Unity.Mathematics.mathExtent;

namespace Landscape.FoliagePipeline
{
#if UNITY_EDITOR
    interface ITask
    {
        void Execute();
    }

    public struct UpdateTreeTask : ITask
    {
        public int length;
        public float3 size;
        public float3 terrainPosition;
        public TreePrototype treePrototype;
        public TreeInstance[] treeInstances;
        public TreePrototype[] treePrototypes;
        public List<InstanceTransform> treeTransforms;

        public void Execute()
        {
            InstanceTransform transform = new InstanceTransform();

            for (int i = 0; i < length; ++i)
            {
                ref TreeInstance treeInstance = ref treeInstances[i];
                TreePrototype searchTreePrototype = treePrototypes[treeInstance.prototypeIndex];
                if (searchTreePrototype.Equals(treePrototype))
                {
                    transform.rotation = new float3(0, treeInstance.rotation, 0);
                    transform.position = (treeInstance.position * size) + terrainPosition;
                    transform.scale = new float3(treeInstance.widthScale, treeInstance.heightScale, treeInstance.widthScale);
                    treeTransforms.Add(transform);
                }
            }
        }
    }

    public struct UpdateFoliageJob : IJob
    {
        public long taskPtr;

        public void Execute()
        {
            GCHandle handle = GCHandle.FromIntPtr((IntPtr)taskPtr);
            ITask task = (ITask)handle.Target;
            task.Execute();
        }
    }
#endif

    // The part of a Terrain's density grid one page covers. Texels and cells are [min, max) on the whole Terrain.
    public struct GrassPageLayout
    {
        public int4 texels;
        public int4 cells;
        public int resolution;
        public int numSection;
        public int grassIndex;
        public int layer;

        // Page -1 is the base layer. A cell that straddles two detail pages belongs to both.
        public GrassPageLayout(in int grassIndex, in int pageX, in int pageY, in int resolution, in int numSection)
        {
            this.resolution = resolution;
            this.numSection = numSection;
            this.grassIndex = grassIndex;
            layer = pageX < 0 ? 0 : 1;
            int2 page = new int2(pageX, pageY);
            int axis = FoliageAssetCodec.PageAxis;
            texels = pageX < 0 ? new int4(0, 0, resolution, resolution) : new int4(page * resolution / axis, (page + 1) * resolution / axis);
            cells = pageX < 0 ? new int4(0, 0, numSection, numSection) : new int4(page * numSection / axis, (((page + 1) * numSection) + axis - 1) / axis);
        }

        public int cellCount { get { return (cells.z - cells.x) * (cells.w - cells.y); } }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int2 Cell(in int index)
        {
            int height = cells.w - cells.y;
            return cells.xy + new int2(index / height, index % height);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int4 CellTexels(in int2 cell)
        {
            int cellSize = resolution / numSection;
            return new int4(math.max(texels.xy, cell * cellSize), math.min(texels.zw, (cell + 1) * cellSize));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Texel(in int x, in int y)
        {
            return ((y - texels.y) * (texels.z - texels.x)) + x - texels.x;
        }
    }

    // 16.16 shares: how much of the baked density is placed, and how much of that lasts to the full draw distance.
    public struct GrassDensity
    {
        public int2 share;

        public GrassDensity(in float placed, in float lasting)
        {
            share = (int2)((new float2(placed, lasting) * 65536f) + 0.5f);
        }

        // Returns the texel's instances as (lasting, fading).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int2 Split(in GrassPageLayout page, in byte density, in int x, in int y)
        {
            int placed = FoliageLogic.ScaleGrassCount(density, share.x, x, y, page.grassIndex, page.layer);
            int lasting = FoliageLogic.ScaleGrassCount((byte)placed, share.y, x, y, page.grassIndex, page.layer + 2);
            return new int2(lasting, placed - lasting);
        }
    }

    [BurstCompile]
    public struct GrassPageCountJob : IJobParallelFor
    {
        [ReadOnly]
        public GrassPageLayout page;

        [ReadOnly]
        public GrassDensity scale;

        [ReadOnly]
        public NativeArray<byte> density;

        // One entry per cell for the lasting layer, then one per cell for the fading layer.
        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<int> counts;

        public void Execute(int index)
        {
            int4 texels = page.CellTexels(page.Cell(index));
            int2 count = 0;
            for (int y = texels.y; y < texels.w; ++y)
            {
                for (int x = texels.x; x < texels.z; ++x) { count += scale.Split(page, density[page.Texel(x, y)], x, y); }
            }
            counts[index] = count.x;
            counts[index + page.cellCount] = count.y;
        }
    }

    [BurstCompile]
    public struct GrassPageOffsetJob : IJob
    {
        [ReadOnly]
        public NativeArray<int> counts;

        [WriteOnly]
        public NativeArray<int> offsets;

        public void Execute()
        {
            int total = 0;
            for (int i = 0; i < counts.Length; ++i)
            {
                offsets[i] = total;
                total += counts[i];
            }
        }
    }

    [BurstCompile]
    public struct GrassPageScatterJob : IJobParallelFor
    {
        [ReadOnly]
        public GrassPageLayout page;

        [ReadOnly]
        public GrassDensity scale;

        [ReadOnly]
        public float2 pixelSize;

        [ReadOnly]
        public float2 terrainOrigin;

        [ReadOnly]
        public NativeArray<byte> density;

        [ReadOnly]
        public NativeArray<int> offsets;

        [NativeDisableParallelForRestriction]
        public NativeArray<GrassElement> elements;

        public void Execute(int index)
        {
            int2 cell = page.Cell(index);
            int4 texels = page.CellTexels(cell);
            int section = FoliageLogic.CellIndex(cell.x, cell.y, page.numSection);
            float uniqueValue = 1.0f + (randomFloat((float)(section + 1 + (page.grassIndex * 997) + (page.layer * 131))) * 15.0f);
            float2 pageScale = 1f / (float2)(page.texels.zw - page.texels.xy);
            int2 destination = new int2(offsets[index], offsets[index + page.cellCount]);

            for (int y = texels.y; y < texels.w; ++y)
            {
                for (int x = texels.x; x < texels.z; ++x)
                {
                    int2 instances = scale.Split(page, density[page.Texel(x, y)], x, y);
                    float2 texel = new float2(x - page.texels.x, y - page.texels.y);
                    float2 position = terrainOrigin + (new float2(x, y) * pixelSize);
                    for (int j = 0; j < instances.x + instances.y; ++j)
                    {
                        float multiplier = (j + 1) * uniqueValue;
                        float2 jitter = randomFloat2(position * multiplier);
                        float2 pivot = position + (jitter * pixelSize);
                        int layer = j < instances.x ? 0 : 1;
                        elements[destination[layer]] = new GrassElement((texel + jitter) * pageScale, randomFloat(pivot.x), randomFloat((pivot.x + pivot.y) * multiplier), layer == 1);
                        ++destination[layer];
                    }
                }
            }
        }
    }

    [BurstCompile]
    public unsafe struct BoundCullingJob : IJob
    {
        public int length;

        [ReadOnly]
        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* planes;

        [NativeDisableUnsafePtrRestriction]
        public Aabb* sectorBounds;

        [WriteOnly]
        public NativeArray<byte> visibleMap;

        public void Execute()
        {
            for (int index = 0; index < length; ++index)
            {
                int visible = 1;
                float2 distRadius = new float2(0, 0);
                ref Aabb sectorBound = ref sectorBounds[index];

                for (int planeIndex = 0; planeIndex < 6; ++planeIndex)
                {
                    ref FrustumPlane plane = ref planes[planeIndex];
                    distRadius.x = math.dot(plane.normalDist.xyz, sectorBound.center) + plane.normalDist.w;
                    distRadius.y = math.dot(math.abs(plane.normalDist.xyz), sectorBound.extents);
                    visible = math.select(visible, 0, distRadius.x + distRadius.y < 0);
                }
                visibleMap[index] = (byte)visible;
            }
        }
    }

    [BurstCompile]
    public unsafe struct BoundCullingParallelJob : IJobParallelFor
    {
        [ReadOnly]
        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* planes;

        [NativeDisableUnsafePtrRestriction]
        public Aabb* sectorBounds;

        [WriteOnly]
        public NativeArray<byte> visibleMap;

        public void Execute(int index)
        {
            int visible = 1;
            float2 distRadius = new float2(0, 0);
            ref Aabb sectorBound = ref sectorBounds[index];

            for (int planeIndex = 0; planeIndex < 6; ++planeIndex)
            {
                ref FrustumPlane plane = ref planes[planeIndex];
                distRadius.x = math.dot(plane.normalDist.xyz, sectorBound.center) + plane.normalDist.w;
                distRadius.y = math.dot(math.abs(plane.normalDist.xyz), sectorBound.extents);
                visible = math.select(visible, 0, distRadius.x + distRadius.y < 0);
            }
            visibleMap[index] = (byte)visible;
        }
    }

    [BurstCompile]
    public unsafe struct SectionCullingJob : IJobParallelFor
    {
        // How far blades stick out of their cell. Distance fading works on pivots, so only the frustum test includes it.
        [ReadOnly]
        public float3 reach;

        [ReadOnly]
        public float4 viewOrigin;

        [ReadOnly]
        public float cullDistance;

        [ReadOnly]
        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* planes;

        [NativeDisableUnsafePtrRestriction]
        public BoundSection* sectionBounds;

        // Distance to the nearest point of each cell, or infinity for a culled one.
        [WriteOnly]
        public NativeArray<float> viewDistances;

        public void Execute(int index)
        {
            bool visible = true;
            ref Aabb box = ref sectionBounds[index].boundBox;

            for (int i = 0; i < 6; ++i)
            {
                ref FrustumPlane plane = ref planes[i];
                visible &= math.dot(plane.normalDist.xyz, box.center) + plane.normalDist.w + math.dot(math.abs(plane.normalDist.xyz), box.extents + reach) >= 0f;
            }
            float3 top = box.center + new float3(0f, box.extents.y, 0f);
            visible &= math.distance(viewOrigin.xyz, top) <= cullDistance;
            float3 outside = math.max(math.abs(viewOrigin.xyz - box.center) - box.extents, 0f);
            viewDistances[index] = visible ? math.length(outside) : float.PositiveInfinity;
        }
    }

    internal unsafe struct TreeSource
    {
        [NativeDisableUnsafePtrRestriction]
        public InstanceTransform* transforms;
        public int first;
    }

    [BurstCompile]
    internal unsafe struct TreeBuildChunksJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<TreeSource> sources;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        public NativeArray<TreeChunk> chunks;

        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<TreeElement> elements;

        public void Execute(int index)
        {
            TreeChunk chunk = chunks[index];
            TreeSource source = sources[chunk.species];
            Aabb bound = species[chunk.species].bound;
            float3 min = new float3(float.MaxValue);
            float3 max = new float3(-float.MaxValue);
            for (int i = chunk.first; i < chunk.first + chunk.count; ++i)
            {
                InstanceTransform transform = source.transforms[i - source.first];
                float4x4 rows = math.transpose(float4x4.TRS(transform.position, quaternion.EulerXYZ(transform.rotation), transform.scale));
                TreeElement element;
                element.rowX = rows.c0;
                element.rowY = rows.c1;
                element.rowZ = rows.c2;
                elements[i] = element;
                Aabb box = Geometry.CalculateWorldBound(bound, element);
                min = math.min(min, box.min);
                max = math.max(max, box.max);
            }
            chunk.box.SetMinMax(min, max);
            chunks[index] = chunk;
        }
    }

    [BurstCompile]
    internal struct TreeBuildCellsJob : IJobParallelFor
    {
        [ReadOnly]
        public NativeArray<int3> cellRanges;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<TreeElement> elements;

        [WriteOnly]
        public NativeArray<Aabb> cells;

        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<int> instanceCell;

        public void Execute(int cell)
        {
            int3 range = cellRanges[cell];
            Aabb bound = species[range.z].bound;
            float3 min = new float3(float.MaxValue);
            float3 max = new float3(-float.MaxValue);
            for (int i = range.x; i < range.x + range.y; ++i)
            {
                Aabb box = Geometry.CalculateWorldBound(bound, elements[i]);
                min = math.min(min, box.min);
                max = math.max(max, box.max);
                instanceCell[i] = cell;
            }
            Aabb cellBox = default;
            cellBox.SetMinMax(min, max);
            cells[cell] = cellBox;
        }
    }

    [BurstCompile]
    public unsafe struct TreeCullCellsJob : IJobParallelFor
    {
        public int planeCount;
        public int heightRes;
        public float maxDistance;
        public float3 viewOrigin;
        public float3 terrainPos;
        public float3 terrainSize;

        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* planes;

        [ReadOnly]
        public NativeArray<Aabb> cells;

        [ReadOnly]
        public NativeArray<float> heights;

        [WriteOnly]
        public NativeArray<byte> cellFlags;

        public void Execute(int cell)
        {
            Aabb box = cells[cell];
            float3 nearest = math.clamp(viewOrigin, box.min, box.max);
            if (!Geometry.InsidePlanes(box, planes, planeCount) || math.distancesq(viewOrigin, nearest) > maxDistance * maxDistance)
            {
                cellFlags[cell] = 0;
                return;
            }
            cellFlags[cell] = heightRes > 1 && TerrainOccludes(box) ? FoliageLogic.CellFrustum : FoliageLogic.CellVisible;
        }

        bool TerrainOccludes(in Aabb box)
        {
            float3 min = box.min;
            float3 max = box.max;
            // Rays to the corners say nothing about trees between them and a viewer standing in the cell.
            if (math.all(viewOrigin.xz >= min.xz) && math.all(viewOrigin.xz <= max.xz)) { return false; }
            for (int corner = 0; corner < 5; ++corner)
            {
                float targetX = corner == 4 ? box.center.x : ((corner & 1) == 0 ? min.x : max.x);
                float targetZ = corner == 4 ? box.center.z : ((corner & 2) == 0 ? min.z : max.z);
                float dx = targetX - viewOrigin.x;
                float dz = targetZ - viewOrigin.z;
                float boxDist = math.sqrt((dx * dx) + (dz * dz));
                if (boxDist < 0.5f) { return false; }

                float boxTopSlope = (max.y - viewOrigin.y) / boxDist;
                bool blocked = false;
                for (int s = 1; s < 8; ++s)
                {
                    float t = s / 8.0f;
                    float dist = boxDist * t;
                    if (dist < 1f) { continue; }
                    float height = SampleHeight(viewOrigin.x + (dx * t), viewOrigin.z + (dz * t));
                    float terrainSlope = (height - viewOrigin.y) / dist;
                    if (terrainSlope > boxTopSlope + 0.1f) { blocked = true; break; }
                }
                if (!blocked) { return false; }
            }
            return true;
        }

        float SampleHeight(in float worldX, in float worldZ)
        {
            float u = terrainSize.x > 0.0001f ? (worldX - terrainPos.x) / terrainSize.x : 0f;
            float v = terrainSize.z > 0.0001f ? (worldZ - terrainPos.z) / terrainSize.z : 0f;
            if (u < 0f || u > 1f || v < 0f || v > 1f) { return -float.MaxValue; }
            float fx = u * (heightRes - 1);
            float fz = v * (heightRes - 1);
            int x0 = (int)fx;
            int z0 = (int)fz;
            int x1 = math.min(x0 + 1, heightRes - 1);
            int z1 = math.min(z0 + 1, heightRes - 1);
            float tx = fx - x0;
            float tz = fz - z0;
            float h00 = heights[(z0 * heightRes) + x0];
            float h10 = heights[(z0 * heightRes) + x1];
            float h01 = heights[(z1 * heightRes) + x0];
            float h11 = heights[(z1 * heightRes) + x1];
            return math.lerp(math.lerp(h00, h10, tx), math.lerp(h01, h11, tx), tz);
        }
    }

    [BurstCompile]
    public unsafe struct TreeCullChunksJob : IJobParallelFor
    {
        public int planeCount;
        public int4 shadowPlaneCounts;
        public float maxDistance;
        public float3 viewOrigin;
        public float lodHysteresis;
        public float fadeWidth;
        public bool distanceMode;
        public bool allowFade;
        public bool reset;
        public bool activateAll;

        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* planes;

        [NativeDisableUnsafePtrRestriction]
        public FrustumPlane* shadowPlanes;

        [ReadOnly]
        public NativeArray<TreeChunk> chunks;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<TreeElement> elements;

        [ReadOnly]
        public NativeArray<int> instanceCell;

        [ReadOnly]
        public NativeArray<float> lodScreenSizes;

        [ReadOnly]
        public NativeArray<byte> cellFlags;

        [ReadOnly]
        public NativeArray<TreeFade> fades;

        public NativeArray<byte> chunkViews;

        [WriteOnly]
        public NativeArray<byte> chunkChanges;

        [NativeDisableParallelForRestriction]
        public NativeArray<uint> lodState;

        // A chunk that just lost its last view is processed once more so its counts and LOD state clear.
        public void Execute(int index)
        {
            TreeChunk chunk = chunks[index];
            uint candidates = ChunkViews(chunk);
            bool active = candidates != 0 || (chunkViews[index] & FoliageLogic.TreeViewMask) != 0 || activateAll;
            chunkViews[index] = (byte)(active ? candidates | FoliageLogic.TreeChunkActive : 0u);
            chunkChanges[index] = 0;
            if (!active) { return; }

            TreeSpecies chunkSpecies = species[chunk.species];
            TreeFade fade = fades[chunk.species];
            float* lodSizes = (float*)lodScreenSizes.GetUnsafeReadOnlyPtr() + (chunk.species * FoliageLogic.MaxTreeLod);
            byte changed = 0;
            for (int i = chunk.first; i < chunk.first + chunk.count; ++i)
            {
                int hold = -1;
                int now = -1;
                uint weight = 0;
                Aabb box = Geometry.CalculateWorldBound(chunkSpecies.bound, elements[i]);
                uint views = candidates == 0 ? 0u : InstanceViews(box, candidates, instanceCell[i]);
                int stable = reset || views == 0 ? -1 : FoliageLogic.LodStable(lodState[i]);
                if (views != 0)
                {
                    float screen = Geometry.ComputeBoundsScreenRadiusSquared(box, fade.now);
                    if (distanceMode)
                    {
                        hold = FoliageLogic.ComputeDistanceLod(screen, lodSizes, chunkSpecies.lodCount, allowFade ? chunkSpecies.ditherMask : 0u, fadeWidth, out now, out weight);
                        stable = now;
                    }
                    else
                    {
                        hold = FoliageLogic.ComputeLodIndexHysteresis(Geometry.ComputeBoundsScreenRadiusSquared(box, fade.hold), lodSizes, chunkSpecies.lodCount, stable, lodHysteresis);
                        now = FoliageLogic.ComputeLodIndexHysteresis(screen, lodSizes, chunkSpecies.lodCount, stable, lodHysteresis);
                        if (allowFade && chunkSpecies.ditherMask != 0 && stable >= 0)
                        {
                            hold = stable;
                            now = math.clamp(now, stable - 1, stable + 1);
                        }
                        if (FoliageLogic.FadePair(hold, now, chunkSpecies.ditherMask)) { changed = 1; }
                    }
                }
                lodState[i] = FoliageLogic.PackLodState(hold, now, stable, views, weight);
            }
            chunkChanges[index] = changed;
        }

        uint ChunkViews(in TreeChunk chunk)
        {
            uint views = CasterViews(chunk.box, FoliageLogic.TreeViewMask);
            float3 nearest = math.clamp(viewOrigin, chunk.box.min, chunk.box.max);
            if (!Geometry.InsidePlanes(chunk.box, planes, planeCount) || math.distancesq(viewOrigin, nearest) > maxDistance * maxDistance) { return views; }
            int lastCell = instanceCell[chunk.first + chunk.count - 1];
            for (int cell = instanceCell[chunk.first]; cell <= lastCell; ++cell)
            {
                if (cellFlags[cell] == FoliageLogic.CellVisible) { return views | 1u; }
            }
            return views;
        }

        uint InstanceViews(in Aabb box, in uint candidates, in int cell)
        {
            uint views = CasterViews(box, candidates);
            if ((candidates & 1u) != 0 && cellFlags[cell] == FoliageLogic.CellVisible && Geometry.InsidePlanes(box, planes, planeCount) &&
                math.distancesq(viewOrigin, box.center) <= maxDistance * maxDistance) { views |= 1u; }
            return views;
        }

        // Bit 0 is the camera; bit 1 + n is shadow cascade n.
        uint CasterViews(in Aabb box, in uint candidates)
        {
            uint views = 0;
            for (int cascade = 0; cascade < 4; ++cascade)
            {
                if (shadowPlaneCounts[cascade] == 0 || (candidates & (2u << cascade)) == 0) { continue; }
                if (Geometry.InsidePlanes(box, shadowPlanes + (cascade * TreeVisibilityGpu.MaxPlanes), shadowPlaneCounts[cascade])) { views |= 2u << cascade; }
            }
            return views;
        }
    }

    [BurstCompile]
    public struct TreeAdvanceFadeJob : IJob
    {
        public bool commitAll;
        public bool advance;
        public float step;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<byte> chunkChanges;

        public NativeArray<TreeFade> fades;

        public void Execute()
        {
            for (int i = 0; i < species.Length; ++i)
            {
                TreeFade fade = fades[i];
                bool commit = commitAll;
                if (!commit && advance)
                {
                    if (fade.fading != 0)
                    {
                        fade.alpha = math.min(1f, fade.alpha + step);
                        commit = fade.alpha >= 1f;
                    }
                    else if (Changed(species[i]))
                    {
                        fade.alpha = 0f;
                        fade.fading = 1;
                    }
                    else { commit = true; }
                }
                if (commit)
                {
                    fade.hold = fade.now;
                    fade.alpha = 1f;
                    fade.fading = 0;
                }
                fade.commit = commit ? 1u : 0u;
                fades[i] = fade;
            }
        }

        bool Changed(in TreeSpecies tree)
        {
            for (int i = tree.firstChunk; i < tree.firstChunk + tree.chunkCount; ++i)
            {
                if (chunkChanges[i] != 0) { return true; }
            }
            return false;
        }
    }

    [BurstCompile]
    public unsafe struct TreeEmitCountsJob : IJobParallelFor
    {
        public int viewCount;
        public int countsPerView;
        public bool distanceMode;
        public bool allowFade;

        [ReadOnly]
        public NativeArray<TreeChunk> chunks;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<TreeFade> fades;

        [ReadOnly]
        public NativeArray<byte> chunkViews;

        [NativeDisableParallelForRestriction]
        public NativeArray<uint> lodState;

        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<int> counts;

        public void Execute(int index)
        {
            if (chunkViews[index] == 0) { return; }
            TreeChunk chunk = chunks[index];
            TreeSpecies chunkSpecies = species[chunk.species];
            TreeFade fade = fades[chunk.species];
            uint* states = (uint*)lodState.GetUnsafePtr();
            if (!distanceMode && fade.commit != 0)
            {
                for (int i = chunk.first; i < chunk.first + chunk.count; ++i) { states[i] = FoliageLogic.CommitLodState(states[i]); }
            }
            ulong* lodMasks = stackalloc ulong[FoliageLogic.MaxTreeLod * FoliageLogic.LodBucketCount];
            ulong* viewMasks = stackalloc ulong[FoliageLogic.MaxTreeView];
            FoliageLogic.GatherTreeMasks(chunk, chunkSpecies.ditherMask, allowFade && (distanceMode || fade.fading != 0), states, lodMasks, viewMasks);
            int localChunk = chunkSpecies.firstCount + index - chunkSpecies.firstChunk;
            for (int view = 0; view < viewCount; ++view)
            {
                for (int segment = 0; segment < chunkSpecies.lodCount * FoliageLogic.LodBucketCount; ++segment)
                {
                    counts[(view * countsPerView) + (segment * chunkSpecies.chunkCount) + localChunk] = math.countbits(lodMasks[segment] & viewMasks[view]);
                }
            }
        }
    }

    [BurstCompile]
    public struct TreePrefixJob : IJob
    {
        public int viewCount;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<int> counts;

        [WriteOnly]
        public NativeArray<int> offsets;

        [WriteOnly]
        public NativeArray<int2> segments;

        public void Execute()
        {
            int running = 0;
            int index = 0;
            int segment = 0;
            for (int view = 0; view < viewCount; ++view)
            {
                for (int i = 0; i < species.Length; ++i)
                {
                    TreeSpecies tree = species[i];
                    for (int s = 0; s < tree.lodCount * FoliageLogic.LodBucketCount; ++s)
                    {
                        int start = running;
                        for (int chunk = 0; chunk < tree.chunkCount; ++chunk)
                        {
                            offsets[index] = running;
                            running += counts[index];
                            ++index;
                        }
                        segments[segment] = new int2(start, running - start);
                        ++segment;
                    }
                }
            }
        }
    }

    [BurstCompile]
    public unsafe struct TreeCompactJob : IJobParallelFor
    {
        public int viewCount;
        public int countsPerView;
        public bool distanceMode;
        public bool allowFade;

        [ReadOnly]
        public NativeArray<TreeChunk> chunks;

        [ReadOnly]
        public NativeArray<TreeSpecies> species;

        [ReadOnly]
        public NativeArray<TreeFade> fades;

        [ReadOnly]
        public NativeArray<byte> chunkViews;

        [ReadOnly]
        public NativeArray<uint> lodState;

        [ReadOnly]
        public NativeArray<int> offsets;

        [WriteOnly]
        [NativeDisableParallelForRestriction]
        public NativeArray<uint> arena;

        public void Execute(int index)
        {
            if ((chunkViews[index] & FoliageLogic.TreeViewMask) == 0) { return; }
            TreeChunk chunk = chunks[index];
            TreeSpecies chunkSpecies = species[chunk.species];
            TreeFade fade = fades[chunk.species];
            uint* states = (uint*)lodState.GetUnsafeReadOnlyPtr();
            ulong* lodMasks = stackalloc ulong[FoliageLogic.MaxTreeLod * FoliageLogic.LodBucketCount];
            ulong* viewMasks = stackalloc ulong[FoliageLogic.MaxTreeView];
            FoliageLogic.GatherTreeMasks(chunk, chunkSpecies.ditherMask, allowFade && (distanceMode || fade.fading != 0), states, lodMasks, viewMasks);
            uint temporalWeight = FoliageLogic.QuantizeFadeWeight(1f - fade.alpha);
            int localChunk = chunkSpecies.firstCount + index - chunkSpecies.firstChunk;
            for (int view = 0; view < viewCount; ++view)
            {
                for (int segment = 0; segment < chunkSpecies.lodCount * FoliageLogic.LodBucketCount; ++segment)
                {
                    ulong mask = lodMasks[segment] & viewMasks[view];
                    int slot = offsets[(view * countsPerView) + (segment * chunkSpecies.chunkCount) + localChunk];
                    bool fadeBucket = (segment % FoliageLogic.LodBucketCount) == (int)LodBucket.Fade;
                    while (mask != 0)
                    {
                        int instance = chunk.first + math.tzcnt(mask);
                        mask &= mask - 1;
                        uint entry = (uint)instance;
                        if (fadeBucket)
                        {
                            entry |= (distanceMode ? states[instance] >> 24 : temporalWeight) << 24;
                            if (FoliageLogic.LodNow(states[instance]) == segment / FoliageLogic.LodBucketCount) { entry |= FoliageLogic.TreeEntrySide; }
                        }
                        arena[slot] = entry;
                        ++slot;
                    }
                }
            }
        }
    }
}
