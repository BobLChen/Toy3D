#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "history.glsl"
#include "bloom.glsl"
layout(local_size_x=8,local_size_y=8) in;
void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    int level=int(cmd.value.y);
    if (any(greaterThanEqual(p,glowExtent(level)))) return;
    vec3 result=vec3(0);
    if (cmd.value.x==0u)
    {
        float threshold=scene.film.x;
        float knee=max(0.001,threshold*0.35);
        float total=0.0;
        for (int i=0;i<16;i++)
        {
            ivec2 pixel=p*4+ivec2(i%4,i/4);
            if (any(greaterThanEqual(pixel,ivec2(scene.size.zw)))) continue;
            vec3 tap=pixelAt(pixel,evenFrame()).rgb;
            float brightness=dot(tap,LUMA);
            float soft=clamp(brightness-threshold+knee,0.0,2.0*knee);
            float excess=max(brightness-threshold,soft*soft/(4.0*knee));
            result+=min(vec3(64),tap)*saturate(excess/max(brightness,0.0001));
            total+=1.0;
        }
        result/=max(1.0,total);
    }
    else if (cmd.value.x<=3u)
    {
        for (int i=0;i<4;i++) result+=0.25*bloomRead(p*2+ivec2(i%2,i/2),level-1);
    }
    else
    {
        vec3 wide=vec3(0);
        for (int j=-1;j<=1;j++)
        for (int i=-1;i<=1;i++)
        {
            float w=float((2-abs(i))*(2-abs(j)))/16.0;
            wide+=w*bloomLinear((vec2(p)+0.5)*0.5-0.5+vec2(i,j),level+1);
        }
        result=mix(bloomRead(p,level),wide,0.72);
    }
    simulation.values[glowIndex(p,level)]=vec4(result,1);
}
