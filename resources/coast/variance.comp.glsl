#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    ivec2 start = ivec2((p.x/1024)*1024,0);
    vec2 sum = vec2(0);
    float total = 0.0;
    for (int y=-3;y<=3;y++)
    for (int x=-3;x<=3;x++)
    {
        float weight = float((4-abs(x))*(4-abs(y)));
        float z = texelFetch(shadows,clamp(p+ivec2(x,y),start,start+1023),0).r-0.5;
        sum += vec2(z,z*z)*weight;
        total += weight;
    }
    imageStore(moments,p,vec4(sum/total,0,1));
}
