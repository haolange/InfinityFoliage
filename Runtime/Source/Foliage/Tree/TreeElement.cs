namespace Landscape.FoliagePipeline
{
    internal static class TreeShaderID
    {
        internal static int IndexBuffer = UnityEngine.Shader.PropertyToID("_TreeIndexBuffer");
        internal static int ElementBuffer = UnityEngine.Shader.PropertyToID("_TreeElementBuffer");
        internal static int LodFactor = UnityEngine.Shader.PropertyToID("_LODFactor");
        internal static int LodFadeEnable = UnityEngine.Shader.PropertyToID("_LodFadeEnable");
        internal static int FadeStateBuffer = UnityEngine.Shader.PropertyToID("_TreeFadeState");
        internal static int LodWeightBuffer = UnityEngine.Shader.PropertyToID("_LodWeightBuffer");
    }
}
