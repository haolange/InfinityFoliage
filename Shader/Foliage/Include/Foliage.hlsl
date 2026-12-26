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

struct GrassInstance
{
    bool fading;
    float4x4 matrixWorld;
};

int _InstanceOffset;
float4 _GrassPageTransform; // center of the first quantization interval in xy, step in zw
float4 _GrassSizeRange;     // width range in xy, height range in zw
StructuredBuffer<uint2> _GrassElementBuffer;

// Element: page position in x (16 bits per axis); yaw in bits 0-15, size in bits 16-30 and the fading layer in bit 31 of y.
GrassInstance LoadGrassInstance(uint instanceId)
{
    uint2 element = _GrassElementBuffer[instanceId + _InstanceOffset];
    float2 pivot = _GrassPageTransform.xy + (float2(element.x & 0xffffu, element.x >> 16) * _GrassPageTransform.zw);
    float size = ((element.y >> 16) & 0x7fffu) / 32768.0;
    float width = lerp(_GrassSizeRange.x, _GrassSizeRange.y, size);
    float height = lerp(_GrassSizeRange.z, _GrassSizeRange.w, size);
    float sine, cosine;
    sincos((element.y & 0xffffu) * (TWO_PI / 65536.0), sine, cosine);

    GrassInstance instance;
    instance.fading = (element.y >> 31) != 0;
    instance.matrixWorld = float4x4(
        cosine * width, 0.0, sine * width, pivot.x,
        0.0, height, 0.0, 0.0,
        -sine * width, 0.0, cosine * width, pivot.y,
        0.0, 0.0, 0.0, 1.0);
    return instance;
}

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
