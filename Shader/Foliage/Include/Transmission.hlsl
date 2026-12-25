#ifndef _TransmissionInclude_
#define _TransmissionInclude_

float3 Transmission(float3 subsurfaceColor, float3 L, float3 V, float3 N, float3 H, float occlusion, float thickness) 
{
    float InScatter = pow(saturate(dot(L, -V)), 12) * lerp(3, 0.1, thickness);
    float NormalContribution = saturate(dot(N, H) * thickness + 1 - thickness);
    float BackScatter = occlusion * NormalContribution / (PI * 2);
    return subsurfaceColor * lerp(BackScatter, 1, InScatter);
}
#endif