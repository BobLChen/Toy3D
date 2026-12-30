#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x = 8, local_size_y = 8) in;
shared float tile[64];

void main()
{
    uint mip = cmd.value.x;
    uvec2 src = uvec2(scene.size.xy);
    for (uint j = 1u; j < mip; j++) src = (src + 1u) / 2u;
    uvec2 size = mip == 0u ? src : (src + 1u) / 2u;
    uvec2 p = gl_GlobalInvocationID.xy;
    bool valid=all(lessThan(p,size));
    float d = 0.0;
    if (valid && mip == 0u) d = texelFetch(depthMap, ivec2(p), 0).r;
    else if (valid)
    {
        for (uint j = 0u; j < 4u; j++)
        {
            uvec2 q = min(2u * p + uvec2(j & 1u, j / 2u), src - 1u);
            d = max(d, pyramid.z[cmd.value.z + q.x + q.y * src.x]);
        }
    }
    uint offset=cmd.value.y;
    if (valid) pyramid.z[offset + p.y * size.x + p.x] = d;
    // Each 8x8 group owns up to three further levels. Zero pads incomplete maximum reductions.
    uint lane=gl_LocalInvocationIndex;
    tile[lane]=d;
    for (uint i=0u;i<cmd.value.w;i++)
    {
        barrier();
        uint stride=1u<<i;
        uint mask=stride*2u-1u;
        offset+=size.x*size.y;
        size=(size+1u)/2u;
        p/=2u;
        if (((gl_LocalInvocationID.x|gl_LocalInvocationID.y)&mask)==0u)
        {
            float next=max(max(tile[lane],tile[lane+stride]),max(tile[lane+8u*stride],tile[lane+9u*stride]));
            tile[lane]=next;
            if (valid) pyramid.z[offset+p.y*size.x+p.x]=next;
        }
    }
}
