using Unity.Mathematics;

namespace Landscape.FoliagePipeline
{
    public struct TreeElement
    {
        public float4 rowX;
        public float4 rowY;
        public float4 rowZ;
    }

    internal static class TreeShaderID
    {
        internal static int Segment = UnityEngine.Shader.PropertyToID("_TreeSegment");
        internal static int IndexBuffer = UnityEngine.Shader.PropertyToID("_TreeIndexBuffer");
        internal static int OffsetBuffer = UnityEngine.Shader.PropertyToID("_TreeOffsetBuffer");
        internal static int ElementBuffer = UnityEngine.Shader.PropertyToID("_TreeElementBuffer");
    }
}
