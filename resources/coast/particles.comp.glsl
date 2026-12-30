#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "bins.glsl"
#include "field.glsl"
#include "ribbonCoverage.glsl"
layout(local_size_x=8,local_size_y=8) in;

void blend(inout vec4 sum,inout float transmittance,vec3 color,float alpha,float depth)
{
    alpha=saturate(alpha);
    if (enabled(F_OIT))
    {
        float w=clamp(450.0/(1.0+depth*depth),0.05,10.0);
        sum+=vec4(color,1)*alpha*w;
    }
    else sum=vec4(mix(sum.rgb,color,alpha),1);
    transmittance*=1.0-alpha;
}

vec4 frameTexel(ivec2 q,int frame)
{
    ivec2 p=clamp(q,ivec2(0),ivec2(31));
    return effects.values[8192+clamp(frame,0,15)*1024+p.y*32+p.x];
}

vec4 spriteAt(vec2 uv,int frame)
{
    vec2 pos=uv*32.0-0.5;
    ivec2 p=ivec2(floor(pos));
    vec2 t=fract(pos);
    return mix(mix(frameTexel(p,frame),frameTexel(p+ivec2(1,0),frame),t.x),
        mix(frameTexel(p+ivec2(0,1),frame),frameTexel(p+1,frame),t.x),t.y);
}

float softness(float distance)
{
    return enabled(F_SoftParticle) ? smoothstep(0.0,scene.particles.z,distance) : 1.0;
}

vec2 distortion(vec2 uv)
{
    vec2 lamp=project(vec3(-10,18.87,-18)-scene.origin.xyz);
    float heat=1.0-smoothstep(0.0,0.047,length(uv-lamp));
    vec2 warp=vec2(noise2(uv*146.0+scene.eyeTime.w),noise2(uv*112.0-scene.eyeTime.w))-0.5;
    return warp*heat*scene.wind.z;
}

float flowNoise(vec2 uv)
{
    vec2 v=flowMap(uv)*0.14;
    float first=fract(scene.eyeTime.w*0.34);
    float second=fract(first+0.5);
    float weight=abs(first*2.0-1.0);
    return mix(noise2((uv-first*v)*37.0),noise2((uv-second*v)*37.0),weight);
}

vec3 inspectField(vec2 uv)
{
    if (!enabled(scene.diagnostic.x)) return vec3(0);
    if (inspecting(F_Flipbook))
    {
        ivec2 cell=min(ivec2(uv*4.0),ivec2(3));
        vec4 sprite=spriteAt(fract(uv*4.0),cell.x+cell.y*4);
        return sprite.rgb*sprite.a;
    }
    if (inspecting(F_FlowMap)) return vec3(0.5+0.5*flowMap(uv),flowNoise(uv));
    if (inspecting(F_Noise)) return vec3(fbm(uv*9.0+scene.simulation.x*0.03125));
    if (inspecting(F_VectorField)) return 0.5+0.5*vectorField(vec3(uv,fract(scene.eyeTime.w*0.03125)));
    if (inspecting(F_FluidSimulation) && scene.fx.z>0.0)
    {
        ivec2 p=clamp(ivec2(vec2(uv.x,1.0-uv.y)*128.0),ivec2(0),ivec2(127));
        vec4 fluid=simulation.values[p.y*128+p.x];
        return vec3(0.5+fluid.xy/90.0,fluid.z);
    }
    return vec3(0);
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s=imageLoad(fogColor,p);
    vec2 uv=(vec2(p)+0.5)/scene.size.xy;
    bool debug=scene.counts.y==16.0;
    if ((scene.counts.y!=0.0 && !debug) || inspecting(F_Dissolve)) { imageStore(surfaceColor,p,s); return; }
    if (inspecting(F_Flipbook) || inspecting(F_FlowMap) || inspecting(F_Noise) ||
        inspecting(F_FluidSimulation) || inspecting(F_VectorField))
    {
        imageStore(surfaceColor,p,vec4(inspectField(uv),s.a));
        return;
    }
    vec2 warp=distortion(uv);
    if (inspecting(F_Distortion))
    {
        imageStore(surfaceColor,p,vec4(abs(warp)*32.0,length(warp)*16.0,s.a));
        return;
    }
    if (!debug && scene.wind.z>0.0)
    {
        ivec2 q=clamp(p+ivec2(round(warp*8.0)),ivec2(0),ivec2(scene.size.xy)-1);
        vec4 sampleColor=imageLoad(fogColor,q);
        if (sampleColor.a>=s.a*0.94) s.rgb=sampleColor.rgb;
    }
    vec4 sum=vec4(0);
    float transmittance=1.0;
    if (scene.simulation.z>0.0 && (!debug || inspecting(F_OIT)))
    {
        sum=min(imageLoad(waterColor,p),vec4(65504));
        transmittance=enabled(F_OIT) ? exp(-texelFetch(colorMap,p,0).r) : 1.0-sum.a;
    }
    vec2 pixel=vec2(p)+0.5;
    if (scene.fx.z>0.0 && (!debug || inspecting(F_OIT) || inspecting(F_SoftParticle)))
    {
        vec3 origin=scene.emitter.xyz-scene.origin.xyz;
        vec3 ray=rayAt(uv);
        float t=abs(ray.z)<1e-6 ? -1.0 : (origin.z-scene.eyeTime.z)/ray.z;
        vec2 pos=(scene.eyeTime.xy+ray.xy*t-origin.xy)/8.0+vec2(0.25,0.024);
        if (t>0.0 && t<s.a && all(greaterThanEqual(pos,vec2(0))) && all(lessThan(pos,vec2(1))))
        {
            ivec2 q=ivec2(pos*128.0);
            vec4 smoke=simulation.values[q.x+q.y*128];
            float alpha=smoke.z*0.64*softness(s.a-t);
            vec3 color=vec3(0.26,0.25,0.23)*keyLight()*0.28+smoke.w*vec3(0.2,0.087,0.03);
            blend(sum,transmittance,color,alpha,t);
        }
    }
    uint base=tileStart(p/16);
    vec3 diagnostic=vec3(0);
    // Iterate only occupied words. IDs are stable regardless of the order in which workgroups emitted them.
    for (uint group=0u;group<9u;group++)
    {
        uint words=draws.values[base+1u+group];
        while (words!=0u)
        {
            uint word=group*32u+uint(findLSB(words));
            words&=words-1u;
            uint bits=draws.values[base+10u+word];
            while (bits!=0u)
            {
                uint id=word*32u+uint(findLSB(bits));
                bits&=bits-1u;
                bool cpu=id>=GPU_COUNT;
                if ((inspecting(F_CPUParticle) || inspecting(F_Ribbon) || inspecting(F_Trail)) && !cpu) continue;
                if ((inspecting(F_GPUParticle) || inspecting(F_ComputeParticles)) && cpu) continue;
                vec4 line=simulation.values[SPRITE_BASE+id*2u];
                vec4 shape=simulation.values[SPRITE_BASE+id*2u+1u];
                if (shape.w>s.a) continue;
                vec2 local;
                float coverage;
                if (shape.x<0.0)
                {
                    vec2 coord;
                    if (!ribbonUV(id-GPU_COUNT,pixel,coord)) continue;
                    local=vec2(coord.x*2.0-1.0,0);
                    coverage=1.0-local.x*local.x;
                    if (inspecting(F_Ribbon)) diagnostic=max(diagnostic,vec3(coord,0.35));
                }
                else
                {
                    vec2 d=line.zw-line.xy;
                    float along=saturate(dot(d,pixel-line.xy)/max(dot(d,d),0.0001));
                    local=(pixel-line.xy-along*d)/shape.x;
                    coverage=1.0-dot(local,local);
                }
                if (coverage<=0.0) continue;
                float fade=softness(s.a-shape.w);
                float alpha=shape.y*coverage*fade;
                vec3 color;
                if (id<SPRAY_COUNT)
                {
                    color=vec3(0.76,0.9,1.0);
                    if (enabled(F_Flipbook))
                    {
                        float index=saturate(shape.z)*15.0;
                        int frame=int(index);
                        vec4 sprite=mix(spriteAt(local*0.5+0.5,frame),spriteAt(local*0.5+0.5,frame+1),fract(index));
                        alpha*=sprite.a;
                        color=sprite.rgb;
                    }
                    else alpha*=1.0-shape.z;
                    color*=0.12+keyLight()*0.3;
                }
                else if (!cpu)
                    color=float(id-SPRAY_COUNT)<float(GPU_COUNT-SPRAY_COUNT)*scene.precipitation.x ?
                        vec3(0.42,0.54,0.66) : vec3(1.42,1.53,1.87);
                else color=vec3(6,1.5,0.32);
                if (inspecting(F_Trail) && scene.fx.w>0.0) diagnostic=max(diagnostic,vec3(1.0-shape.z,shape.z,coverage));
                if (inspecting(F_SoftParticle) && enabled(F_SoftParticle)) diagnostic=max(diagnostic,vec3(1.0-fade,fade,coverage));
                if (inspecting(F_ComputeParticles) && enabled(F_ComputeParticles))
                {
                    vec3 v=simulation.values[PARTICLE_BASE+id*2u+1u].xyz;
                    diagnostic=max(diagnostic,vec3(0.5+0.2*v.x,0.5+0.05*v.y,shape.z));
                }
                blend(sum,transmittance,color,alpha,shape.w);
            }
        }
    }
    if (debug)
    {
        if (inspecting(F_CPUParticle) || inspecting(F_GPUParticle)) diagnostic=sum.rgb/max(sum.a,0.00001)*(1.0-transmittance);
        if (inspecting(F_OIT) && enabled(F_OIT))
            diagnostic=vec3(1.0-transmittance,min(1.0,sum.a*0.5),min(1.0,float(draws.values[base])/96.0));
        s.rgb=diagnostic;
    }
    else if (enabled(F_OIT)) s.rgb=mix(sum.rgb/max(sum.a,0.00001),s.rgb,transmittance);
    else s.rgb=sum.rgb+s.rgb*transmittance;
    if (!debug) s.rgb=clamp(s.rgb,0.0,enabled(F_HDR) ? 60000.0 : 1.0);
    imageStore(surfaceColor,p,s);
}
