#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "history.glsl"
#include "bloom.glsl"
layout(local_size_x=8,local_size_y=8) in;
void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,glowExtent()))) return;
    int stepIndex=int(cmd.value.x);
    vec3 result=vec3(0);
    if (stepIndex==0)
    {
        for (int i=0;i<16;i++)
        {
            vec3 tap=pixelAt(p*4+ivec2(i%4,i/4),evenFrame()).rgb;
            float brightness=dot(tap,LUMA);
            result+=min(vec3(32),tap)*max(0.0,1.0-1.05/max(brightness,0.001));
        }
        result/=16.0;
    }
    else
    {
        float total=0.0;
        for (int i=-12;i<=12;i++)
        {
            float w=exp(-float(i*i)*0.022);
            result+=w*bloomRead(p+(stepIndex==1?ivec2(i,0):ivec2(0,i)),stepIndex-1);
            total+=w;
        }
        result/=total;
    }
    simulation.values[glowIndex(p,stepIndex&1)]=vec4(result,1);
}
