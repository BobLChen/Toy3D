#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "history.glsl"
layout(local_size_x = 8, local_size_y = 8) in;
vec3 ycocg(vec3 c) { return vec3(dot(c,vec3(0.25,0.5,0.25)),(c.r-c.b)*0.5, (c.g*2.0-c.r-c.b)*0.25); }
vec3 rgb(vec3 c) { return vec3(c.x+c.y-c.z,c.x+c.z,c.x-c.y-c.z); }

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.zw)))) return;
    if (scene.options.x==0.0 && cmd.value.x==0u)
    {
        // Native rendering is a one-to-one copy. Even tiny fractional weights contaminate ID and coverage views.
        vec4 value = imageLoad(surfaceColor,p);
        if (any(isnan(value)) || any(isinf(value))) value = vec4(0);
        if (evenFrame()) imageStore(historyA,p,value);
        else imageStore(historyB,p,value);
        return;
    }
    vec2 uv = (vec2(p)+0.5)/scene.size.zw;
    vec2 pos = uv*scene.size.xy + scene.jitter.xy - 0.5;
    ivec2 center = ivec2(round(pos));
    ivec2 limit = ivec2(scene.size.xy)-1;
    vec4 s = imageLoad(surfaceColor,clamp(center,ivec2(0),limit));
    vec3 lo = vec3(65504), hi = vec3(-65504);
    vec3 sum = vec3(0);
    vec3 firstMoment=vec3(0),secondMoment=vec3(0);
    ivec2 nearest=clamp(center,ivec2(0),limit);
    float nearestDepth=s.a;
    float total = 0.0;
    for (int y=-1;y<=1;y++)
    for (int x=-1;x<=1;x++)
    {
        ivec2 q = center + ivec2(x,y);
        q=clamp(q,ivec2(0),limit);
        vec4 sampleValue=imageLoad(surfaceColor,q);
        vec3 tap=sampleValue.rgb;
        vec3 yc=ycocg(tap);
        firstMoment+=yc;
        secondMoment+=yc*yc;
        lo=min(lo,yc);
        hi=max(hi,yc);
        if (sampleValue.a<nearestDepth) { nearestDepth=sampleValue.a; nearest=q; }
        vec2 d = abs(pos-vec2(center+ivec2(x,y)));
        float w = max(0.0,1.0-d.x)*max(0.0,1.0-d.y);
        sum += tap*w;
        total += w;
    }
    vec3 resolved = sum/max(total,0.001);
    vec3 mu=firstMoment/9.0;
    vec3 sigma=sqrt(max(secondMoment/9.0-mu*mu,vec3(0)));
    lo=max(lo,mu-1.4*sigma);
    hi=min(hi,mu+1.4*sigma);
    vec2 v=texelFetch(motionMap,nearest,0).xy;
    if (s.a > 4500.0 || readZ(uv)==1.0)
        v = velocity(scene.eyeTime.xyz+rayAt(uv)*s.a,uv);
    vec2 oldUV = uv+v;
    if (cmd.value.x==0u && scene.jitter.w==0.0 && all(greaterThanEqual(oldUV,vec2(0))) && all(lessThanEqual(oldUV,vec2(1))))
    {
        vec4 old = sampleHistory(oldUV,!evenFrame());
        float similar = 1.0-smoothstep(0.015,0.1,abs(s.a-old.a)/max(0.01,s.a));
        vec3 clipped = rgb(clamp(ycocg(old.rgb),lo,hi));
        float residual=abs(dot(old.rgb-resolved,LUMA))/max(0.05,dot(old.rgb+resolved,LUMA));
        float mixWeight=mix(0.92,0.48,saturate(length(v*scene.size.zw)*0.095))*similar;
        mixWeight*=1.0-0.65*smoothstep(0.2,0.95,residual);
        resolved = mix(resolved,clipped,mixWeight);
    }
    if (any(isnan(resolved)) || any(isinf(resolved))) resolved = vec3(0);
    vec4 outPixel = vec4(clamp(resolved,0.0,enabled(F_HDR) ? 60000.0 : 1.0),s.a);
    if (evenFrame()) imageStore(historyA,p,outPixel);
    else imageStore(historyB,p,outPixel);
}
