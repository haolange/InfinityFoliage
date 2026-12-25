#ifndef _FoliageBufferInclude
#define _FoliageBufferInclude

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

SamplerState Global_bilinear_clamp_sampler;

struct TreeElement
{
    float4 rowX;
    float4 rowY;
    float4 rowZ;
};

struct TreeInstance
{
    float4x4 matrixWorld;
    float lodFactor;
};

int _TreeSegment;
StructuredBuffer<uint> _TreeOffsetBuffer;
StructuredBuffer<uint> _TreeIndexBuffer;
StructuredBuffer<TreeElement> _TreeElementBuffer;

// SV_InstanceID excludes the indirect start instance on DirectX, so each draw reads the start of its segment.
// Entry: candidate in bits 0-22, incoming side in bit 23, outgoing weight in bits 24-31.
TreeInstance LoadTreeInstance(uint instanceId)
{
    uint entry = _TreeIndexBuffer[_TreeOffsetBuffer[_TreeSegment] + instanceId];
    TreeElement element = _TreeElementBuffer[entry & 0x7fffffu];
    float weight = (entry >> 24) / 255.0;

    TreeInstance instance;
    instance.matrixWorld = float4x4(element.rowX, element.rowY, element.rowZ, float4(0.0, 0.0, 0.0, 1.0));
    instance.lodFactor = (entry & 0x800000u) != 0u ? -weight : weight;
    return instance;
}

struct GrassElement
{
     float4x4 matrix_World;
};
int _InstanceOffset;
StructuredBuffer<GrassElement> _GrassElementBuffer;

float4 _FoliageSHAr, _FoliageSHAg, _FoliageSHAb;
float4 _FoliageSHBr, _FoliageSHBg, _FoliageSHBb, _FoliageSHC;

float3 SampleFoliageSH(float3 normalWS)
{
    float3 irradiance = SHEvalLinearL0L1(normalWS, _FoliageSHAr, _FoliageSHAg, _FoliageSHAb);
    irradiance += SHEvalLinearL2(normalWS, _FoliageSHBr, _FoliageSHBg, _FoliageSHBb, _FoliageSHC);
#ifdef UNITY_COLORSPACE_GAMMA
    irradiance = LinearToSRGB(irradiance);
#endif
    return max(irradiance, 0.0);
}

float3 TransformFoliageNormal(float4x4 matrixWorld, float3 normalOS)
{
    float3 x = matrixWorld._m00_m10_m20;
    float3 y = matrixWorld._m01_m11_m21;
    float3 z = matrixWorld._m02_m12_m22;
    float3 normalWS = cross(y, z) * normalOS.x + cross(z, x) * normalOS.y + cross(x, y) * normalOS.z;
    return normalize(normalWS * (dot(x, cross(y, z)) < 0.0 ? -1.0 : 1.0));
}

#endif
