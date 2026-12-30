#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "history.glsl"
layout(local_size_x = 256) in;
shared uint bins[256];
// This visibility probe is invariant across the entire display, including a replayed frame.
void meterFlare()
{
    metering.values[261]=0.0;
    if (scene.lens.w<=0.0 || scene.counts.y!=0.0) return;
    vec3 light = scene.sun.xyz;
    vec4 q = scene.vp * vec4(scene.eyeTime.xyz + light*1000.0,1.0);
    if (q.w <= 0.0 || light.y < 0.0) return;
    vec2 disc = q.xy/q.w*0.5+0.5;
    float border=1.0-max(abs(disc.x*2.0-1.0),abs(disc.y*2.0-1.0));
    if (border<=0.0) return;
    float occlusion=0.0;
    for (int y=-1;y<=1;y++)
    for (int x=-1;x<=1;x++)
    {
        vec2 p=disc+vec2(x,y)*1.5/scene.size.xy;
        if (readZ(p)==1.0)
            occlusion+=saturate(dot(pixelAt(ivec2(p*scene.size.zw),evenFrame()).rgb,LUMA)*0.1)/9.0;
    }
    occlusion*=smoothstep(0.0,0.1,border);
    metering.values[261]=occlusion;
    metering.values[262]=disc.x;
    metering.values[263]=disc.y;
}

void main()
{
    uint i=gl_LocalInvocationIndex;
    if (i==0u) meterFlare();
    bins[i]=0u;
    barrier();
    for (uint j=i;j<4096u;j+=256u)
    {
        vec2 uv=(vec2(j%64u,j/64u)+0.5)/64.0;
        float l=dot(imageLoad(surfaceColor,ivec2(uv*scene.size.xy)).rgb,LUMA);
        uint bucket=uint(clamp((log2(max(l,0.000244140625))+12.0)*10.666667,0.0,255.0));
        atomicAdd(bins[bucket],1u);
    }
    barrier();
    metering.values[4u+i]=float(bins[i])/4096.0;
    if (i!=0u) return;
    // Discard the darkest and brightest two percent. Weight fractional boundary bins by the included count.
    int cursor=0;
    float sum=0.0;
    for (uint k=0u;k<256u;k++)
    {
        int next=cursor+int(bins[k]);
        int included=max(0,min(4014,next)-max(82,cursor));
        sum+=float(included)*((float(k)+0.5)*(24.0/256.0)-12.0);
        cursor=next;
    }
    float mean=exp2(sum/3932.0);
    float target=clamp(0.27/mean,0.18,7.0);
    float old=metering.values[0];
    float stepSize=scene.jitter.w>0.0 || metering.values[260]!=scene.options.y ? 1.0 : 1.0-exp(-scene.origin.w*scene.film.y);
    metering.values[0]=scene.options.y>0.0 ? mix(old,target,stepSize) : 1.0;
    metering.values[1]=target;
    metering.values[2]=mean;
    metering.values[3]=stepSize;
    metering.values[260]=scene.options.y;
}
