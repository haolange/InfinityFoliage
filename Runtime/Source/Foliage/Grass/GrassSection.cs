using System;
using UnityEngine;
using Unity.Mathematics;

namespace Landscape.FoliagePipeline
{
    // position: 16 bits per axis across the page. shape: yaw in bits 0-15, size in bits 16-30, bit 31 marks the fading layer.
    public struct GrassElement
    {
        public uint position;
        public uint shape;

        // Position, yaw and size are fractions in [0, 1). Positions round down, so an instance never leaves its cell.
        public GrassElement(in float2 pagePosition, in float yaw, in float size, in bool fading)
        {
            uint2 steps = math.min((uint2)(pagePosition * 65536f), 65535u);
            position = steps.x | (steps.y << 16);
            shape = math.min((uint)(yaw * 65536f), 65535u) | (math.min((uint)(size * 32768f), 32767u) << 16) | (fading ? 0x80000000u : 0u);
        }
    }

    internal static class GrassShaderID
    {
        internal static int PageTransform = Shader.PropertyToID("_GrassPageTransform");
        internal static int SizeRange = Shader.PropertyToID("_GrassSizeRange");
        internal static int FadeDensity = Shader.PropertyToID("_ScaleDensity");
        internal static int FadeDistance = Shader.PropertyToID("_AlphaFadeness");
        internal static int InstanceOffset = Shader.PropertyToID("_InstanceOffset");
        internal static int ElementBuffer = Shader.PropertyToID("_GrassElementBuffer");
        internal static int TerrainHeightmap = Shader.PropertyToID("_TerrainHeightmap");
        internal static int TerrainHeightTransform = Shader.PropertyToID("_TerrainHeightTransform");
        internal static int TerrainPivotScaleY = Shader.PropertyToID("_TerrainPivotScaleY");
    }

    [Serializable]
    public class GrassSection
    {
        [HideInInspector]
        public int count;
    }
}
