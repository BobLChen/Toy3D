#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "bins.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Weighted, blended order-independent transparency. Coverage is accumulated as transmittance.
void blend(inout vec4 sum,inout float transmittance,vec3 color,float alpha,float depth)
{
    float w = clamp(450.0/(1.0+depth*depth),0.05,10.0);
    sum += vec4(color,1)*alpha*w;
    transmittance *= 1.0-alpha;
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(fogColor,p);
    if (scene.counts.y==0 && scene.wind.z>0.0)
    {
        vec2 uv = (vec2(p)+0.5)/scene.size.xy;
        vec2 lamp = project(vec3(-10,18.87,-18)-scene.origin.xyz);
        float heat = 1.0-smoothstep(0.0,0.047,length(uv-lamp));
        vec2 warp = vec2(noise2(uv*146.0+scene.eyeTime.w),noise2(uv*112.0-scene.eyeTime.w))-0.5;
        ivec2 q = clamp(p+ivec2(round(warp*heat*scene.wind.z*8.0)),ivec2(0),ivec2(scene.size.xy)-1);
        s.rgb=imageLoad(fogColor,q).rgb;
    }
    if (scene.counts.y==0.0)
    {
        vec4 sum=vec4(0);
        float transmittance=1.0;
        vec2 pixel=vec2(p)+0.5;
        if (scene.fx.z>0.0)
        {
            vec3 origin=vec3(-15.55,9.72,-17.3)-scene.origin.xyz;
            vec3 ray=rayAt(pixel/scene.size.xy);
            float t=(origin.z-scene.eyeTime.z)/ray.z;
            vec2 uv=(scene.eyeTime.xy+ray.xy*t-origin.xy)/8.0+vec2(0.25,0.024);
            if (t>0.0 && t<s.a && all(greaterThanEqual(uv,vec2(0))) && all(lessThan(uv,vec2(1))))
            {
                ivec2 q=ivec2(uv*128.0);
                vec4 smoke=simulation.values[q.x+q.y*128];
                float alpha=smoke.z*0.64*smoothstep(0.0,0.2,s.a-t);
                vec3 color=vec3(0.26,0.25,0.23)*keyLight()*0.28+smoke.w*vec3(0.2,0.087,0.03);
                blend(sum,transmittance,color,alpha,t);
            }
        }
        uint base=tileStart(p/16);
        for (uint k=0u;k<min(draws.values[base],96u);k++)
        {
            uint id=draws.values[base+1u+k];
            vec4 line=simulation.values[SPRITE_BASE+id*2u];
            vec4 shape=simulation.values[SPRITE_BASE+id*2u+1u];
            if (shape.w>s.a) continue;
            vec2 d=line.zw-line.xy;
            float along=saturate(dot(d,pixel-line.xy)/max(dot(d,d),0.0001));
            vec2 local=(pixel-line.xy-along*d)/shape.x;
            float r2=dot(local,local);
            if (r2>=1.0) continue;
            float alpha=shape.y*(1.0-r2)*smoothstep(0.0,0.34,s.a-shape.w);
            vec3 color;
            if (id<SPRAY_COUNT)
            {
                int frame=clamp(int(shape.z*16.0),0,15);
                ivec2 q=clamp(ivec2((local+1.0)*16.0),ivec2(0),ivec2(31));
                vec4 sprite=effects.values[8192+frame*1024+q.y*32+q.x];
                alpha*=sprite.a;
                color=sprite.rgb*(0.12+keyLight()*0.3);
            }
            else if (id<GPU_COUNT)
                color=float(id-SPRAY_COUNT)<float(GPU_COUNT-SPRAY_COUNT)*scene.precipitation.x ? vec3(0.42,0.54,0.66) : vec3(1.42,1.53,1.87);
            else color=vec3(6,1.5,0.32);
            blend(sum,transmittance,color,alpha,shape.w);
        }
        s.rgb=mix(sum.rgb/max(sum.a,0.00001),s.rgb,transmittance);
    }
    imageStore(surfaceColor,p,s);
}
