using System;
using Unity.Mathematics;

namespace Landscape.FoliagePipeline
{
    [Serializable]
    public struct InstanceTransform
    {
        public float3 position;
        public float3 rotation;
        public float3 scale;

        public InstanceTransform(float3 position, float3 rotation, float3 scale)
        {
            this.scale = scale;
            this.rotation = rotation;
            this.position = position;
        }
    }

    // The structs below mirror TreeVisibility.compute.
    public struct TreeChunk
    {
        public Aabb box;
        public int first;
        public int speciesCount;

        public int species { get { return speciesCount & 0xFFFF; } }
        public int count { get { return speciesCount >> 16; } }
    }

    public struct TreeSpecies
    {
        public Aabb bound;
        public int lodCount;
        public uint ditherMask;
        public int firstChunk;
        public int chunkCount;
        public int firstCount;
        public int firstSegment;
    }

    public struct TreeFade
    {
        public float4 hold;
        public float4 now;
        public float alpha;
        public uint fading;
        public uint commit;
        public uint pad;
    }
}
