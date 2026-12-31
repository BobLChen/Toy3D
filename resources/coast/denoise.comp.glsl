#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Two edge-aware à trous passes on irradiance and visibility only. Test distance to
// the tangent plane so a sloping floor is continuous but a parallel step is not.
void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    ivec2 size=ivec2(scene.size.xy);
    if (any(greaterThanEqual(p,size))) return;
    float z=texelFetch(depthMap,p,0).r;
    if (z>=1.0) return;
    bool first=cmd.value.x==0u;
    vec3 n=normalize(texelFetch(normalMap,p,0).xyz);
    vec3 center=worldAt((vec2(p)+0.5)/scene.size.xy,z);
    float distance=viewDistance(center);
    if (distance>115.0) return;
    int stride=first ? 1 : (distance<24.0 ? 3 : 2);
    vec4 sum=vec4(0);
    float total=0.0;
    const float kernel[3]=float[3](6.0,4.0,1.0);
    for (int y=-2;y<=2;++y)
    for (int x=-2;x<=2;++x)
    {
        ivec2 q=p+stride*ivec2(x,y);
        if (any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,size))) continue;
        float depth=texelFetch(depthMap,q,0).r;
        if (depth>=1.0) continue;
        float alignment=dot(n,texelFetch(normalMap,q,0).xyz);
        if (alignment<0.85) continue;
        vec3 pos=worldAt((vec2(q)+0.5)/scene.size.xy,depth);
        if (!first && viewDistance(pos)>115.0) continue;
        float separation=abs(dot(n,pos-center));
        float w=kernel[abs(x)]*kernel[abs(y)]*smoothstep(0.85,0.995,alignment);
        w*=exp2(-separation/max(0.007,0.0025*distance));
        vec4 value=first ? imageLoad(fogColor,q) : imageLoad(surfaceColor,q);
        // Bound the influence of rare, high energy emitter hits before spreading the estimate.
        if (first) w/=1.0+1.4*max(0.0,dot(value.rgb,LUMA)-0.5);
        sum+=w*value;
        total+=w;
    }
    vec4 filtered=sum/max(total,0.00001);
    if (first) imageStore(surfaceColor,p,filtered);
    else imageStore(fogColor,p,filtered);
}
