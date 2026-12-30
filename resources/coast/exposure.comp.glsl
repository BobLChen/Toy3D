#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x = 256) in;
shared float logs[256];
void main()
{
    uint i = gl_LocalInvocationIndex;
    float sum = 0.0;
    for (uint j=i;j<4096u;j+=256u)
    {
        vec2 uv = (vec2(j%64u,j/64u)+0.5)/64.0;
        float l = dot(imageLoad(surfaceColor,ivec2(uv*scene.size.xy)).rgb,LUMA);
        sum += log2(clamp(l,0.002,20.0));
    }
    logs[i] = sum;
    barrier();
    for (uint stride=128u;stride>0u;stride>>=1u)
    {
        if (i<stride) logs[i] += logs[i+stride];
        barrier();
    }
    if (i==0u)
    {
        float target = clamp(0.27/exp2(logs[0]/4096.0),0.18,7.0);
        float old = metering.values[0];
        float stepSize = scene.jitter.w>0.0 ? 1.0 : 1.0-exp(-max(0.016,scene.origin.w)*2.0);
        metering.values[0] = scene.options.y>0.0 ? mix(old,target,stepSize) : 1.0;
    }
}
