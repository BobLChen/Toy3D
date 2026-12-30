#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Exact corner values for the low cloud octaves. The analytic path covers the rest of the world.
void main()
{
    uvec2 cell=gl_GlobalInvocationID.xy;
    vec2 p=vec2(cell+uvec2(0,16));
    metering.lattice[cell.x+128u*cell.y]=vec4(hash(p),hash(p+vec2(1,0)),hash(p+vec2(0,1)),hash(p+1.0));
}
