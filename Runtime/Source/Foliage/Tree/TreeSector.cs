using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;

namespace Landscape.FoliagePipeline
{
    internal class TreeLodBatch
    {
        public int[] materialIndices;
        public int[] forwardPasses;
        public int[] depthPasses;
        public int[] shadowPasses;
        public bool[] alphaClips;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int PassIndex(in FoliageDrawPass pass, in int submesh, in LodBucket bucket)
        {
            if (pass == FoliageDrawPass.Forward) { return forwardPasses[submesh]; }
            if (pass == FoliageDrawPass.Shadow) { return shadowPasses[submesh]; }
            return alphaClips[submesh] || bucket == LodBucket.Fade ? depthPasses[submesh] : -1;
        }
    }

    [Serializable]
    public class TreeSector
    {
        public FoliageMesh tree;
        public int treeIndex;
        [NonSerialized]
        public List<InstanceTransform> transforms;
        [NonSerialized]
        internal TreeLodBatch[] batches;

#if UNITY_EDITOR
        // Sorts the candidates into runtime order and returns the size of each occupied cell.
        public int[] SortTransforms(in int numSection, in int sectorSize, in float3 terrainPosition)
        {
            float sectionSize = sectorSize / (float)numSection;
            ulong[] keys = new ulong[transforms.Count];
            InstanceTransform[] sorted = transforms.ToArray();
            for (int i = 0; i < sorted.Length; ++i)
            {
                float3 local = sorted[i].position - terrainPosition;
                int cell = FoliageLogic.CellFromLocal(local.x, local.z, sectionSize, numSection);
                uint cellKey = FoliageLogic.Morton2((uint)(cell / numSection), (uint)(cell % numSection));
                keys[i] = ((ulong)cellKey << 32) | FoliageLogic.MortonFromLocal(local.x, local.z, sectorSize);
            }
            Array.Sort(keys, sorted);
            transforms = new List<InstanceTransform>(sorted);

            var cellCounts = new List<int>(numSection * numSection);
            for (int i = 0; i < keys.Length; ++i)
            {
                if (i == 0 || (keys[i] >> 32) != (keys[i - 1] >> 32)) { cellCounts.Add(0); }
                ++cellCounts[cellCounts.Count - 1];
            }
            return cellCounts.ToArray();
        }
#endif

        internal uint BuildBatches()
        {
            if (tree.meshes == null || tree.materials == null || tree.lodInfos == null || tree.meshes.Length != tree.lodInfos.Length ||
                tree.meshes.Length == 0 || tree.meshes.Length > FoliageLogic.MaxTreeLod)
            {
                throw new InvalidOperationException("Tree LOD mesh layout is invalid. Rebake this Terrain.");
            }
            uint ditherMask = 0;
            batches = new TreeLodBatch[tree.meshes.Length];
            for (int i = 0; i < batches.Length; ++i)
            {
                Mesh mesh = tree.meshes[i];
                int[] slots = tree.lodInfos[i].materialSlot;
                if (mesh == null || mesh.subMeshCount <= 0 || slots == null || slots.Length < mesh.subMeshCount)
                {
                    throw new InvalidOperationException("Tree LOD submesh layout is invalid. Rebake this Terrain.");
                }

                int submeshCount = mesh.subMeshCount;
                TreeLodBatch batch = new TreeLodBatch();
                batch.materialIndices = new int[submeshCount];
                batch.forwardPasses = new int[submeshCount];
                batch.depthPasses = new int[submeshCount];
                batch.shadowPasses = new int[submeshCount];
                batch.alphaClips = new bool[submeshCount];
                bool dither = true;
                for (int j = 0; j < submeshCount; ++j)
                {
                    int slot = slots[j];
                    if (slot < 0 || slot >= tree.materials.Length || tree.materials[slot] == null)
                    {
                        throw new InvalidOperationException("Tree LOD material slot is invalid. Rebake this Terrain.");
                    }
                    Material material = tree.materials[slot];
                    batch.materialIndices[j] = slot;
                    batch.forwardPasses[j] = material.FindPass("ForwardLit-Instance");
                    batch.depthPasses[j] = material.FindPass("FoliageDepth");
                    batch.shadowPasses[j] = material.FindPass("FoliageShadow");
                    batch.alphaClips[j] = material.GetTag("RenderType", false) == "TransparentCutout";
                    dither &= batch.forwardPasses[j] >= 0;
                }
                if (dither) { ditherMask |= 1u << i; }
                batches[i] = batch;
            }
            return ditherMask;
        }
    }
}
