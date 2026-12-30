#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x = 8, local_size_y = 8) in;
void main()
{
    uint mip = cmd.value.x;
    uvec2 src = uvec2(scene.size.xy);
    for (uint j = 1u; j < mip; j++) src = (src + 1u) / 2u;
    uvec2 size = mip == 0u ? src : (src + 1u) / 2u;
    uvec2 p = gl_GlobalInvocationID.xy;
    if (any(greaterThanEqual(p, size))) return;
    float d = 0.0;
    if (mip == 0u) d = texelFetch(depthMap, ivec2(p), 0).r;
    else
    {
        for (uint j = 0u; j < 4u; j++)
        {
            uvec2 q = min(2u * p + uvec2(j & 1u, j / 2u), src - 1u);
            d = max(d, pyramid.z[cmd.value.z + q.x + q.y * src.x]);
        }
    }
    pyramid.z[cmd.value.y + p.y * size.x + p.x] = d;
}
