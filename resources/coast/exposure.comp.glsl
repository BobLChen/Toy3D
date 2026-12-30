#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x = 256) in;
shared uint bins[256];
void main()
{
    uint i=gl_LocalInvocationIndex;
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
