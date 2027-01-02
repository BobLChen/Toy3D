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

vec2 distortion(vec2 uv,float depth)
{
    if (scene.wind.z<=0.0) return vec2(0);
    vec4 clip=scene.vp*vec4(scene.distortion.xyz,1);
    if (clip.w<=0.0 || (orthographic() && clip.z<0.0)) return vec2(0);
    float distance=viewDistance(scene.distortion.xyz);
    float radius=scene.distortion.w;
    float coverage=smoothstep(distance-radius,distance,depth);
    vec2 p=(uv-(clip.xy/clip.w*0.5+0.5))*scene.size.xy/scene.size.y;
    float heat=1.0-smoothstep(0.0,0.5*radius*scene.fieldParameters.w/clip.w,length(p));
    if (heat*coverage==0.0) return vec2(0);
    vec2 warp=vec2(noise2(noiseCoordinates(uv*146.0+scene.eyeTime.w)),
                   noise2(noiseCoordinates(uv*112.0-scene.eyeTime.w)))-0.5;
    return warp*heat*coverage*scene.wind.z;
}

float flowNoise(vec2 uv)
{
    vec2 v=flowMap(uv)*0.14;
    float first=fract(scene.eyeTime.w*scene.fieldParameters.x);
    float second=fract(first+0.5);
    float weight=abs(first*2.0-1.0);
    return mix(noise2(noiseCoordinates((uv-first*v)*37.0)),noise2(noiseCoordinates((uv-second*v)*37.0)),weight);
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
    if (inspecting(F_Noise)) return vec3(fbm(noiseCoordinates(uv*9.0)));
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
    vec2 warp=distortion(uv,s.a);
    if (inspecting(F_Distortion))
    {
        imageStore(surfaceColor,p,vec4(abs(warp)*32.0,length(warp)*16.0,s.a));
        return;
    }
    if (!debug && scene.wind.z>0.0)
    {
        ivec2 q=clamp(p+ivec2(round(warp*8.0)),ivec2(0),ivec2(scene.size.xy)-1);
        if (any(notEqual(q,p)))
        {
            vec4 sampleColor=imageLoad(fogColor,q);
            if (abs(sampleColor.a-s.a)<max(0.12,s.a*0.06)) s.rgb=sampleColor.rgb;
        }
    }
    vec4 sum=vec4(0);
    float transmittance=1.0;
    if (scene.simulation.z>0.0 && (!debug || inspecting(F_OIT)))
    {
        sum=min(imageLoad(waterColor,p),vec4(65504));
        transmittance=enabled(F_OIT) ? exp(-texelFetch(colorMap,p,0).r) : 1.0-sum.a;
    }
    // On idle frames there may be no tile storage, or masks left by an earlier frame.
    uint base=tileStart(p/16);
    uint tileCount=0u;
    if (cmd.value.x!=0u) tileCount=draws.values[base];
    float stop=s.a;
    if (enabled(F_SoftParticle) && (tileCount>0u || scene.fx.z>0.0))
    {
        // Restore the unquantized surface distance. Retain a nearer water interface from the ocean pass.
        float z=texelFetch(depthMap,p,0).r;
        if (z<1.0)
        {
            float opaque=viewDistance(worldAt(uv,z));
            if (opaque<=stop*1.001) stop=opaque;
        }
    }
    vec2 pixel=vec2(p)+0.5;
    vec3 diagnostic=vec3(0);
    if (scene.fx.z>0.0 && (!debug || inspecting(F_OIT) || inspecting(F_SoftParticle)))
    {
        vec3 origin=scene.emitter.xyz-scene.origin.xyz;
        vec3 ray=rayAt(uv);
        vec3 eye=rayOrigin(uv);
        float t=abs(ray.z)<1e-6 ? -1.0 : (origin.z-eye.z)/ray.z;
        vec2 pos=(eye.xy+ray.xy*t-origin.xy)/8.0+vec2(0.25,0.024);
        if (t>0.0 && t<stop && all(greaterThanEqual(pos,vec2(0))) && all(lessThan(pos,vec2(1))))
        {
            ivec2 q=ivec2(pos*128.0);
            vec4 smoke=simulation.values[q.x+q.y*128];
            float fade=softness(stop-t);
            float detail=enabled(F_FlowMap) ? 0.75+0.5*flowNoise(pos) : 1.0;
            float alpha=smoke.z*detail*0.64*fade;
            if (inspecting(F_SoftParticle) && enabled(F_SoftParticle) && smoke.z>0.001)
                diagnostic=vec3(1.0-fade,fade,smoke.z);
            vec3 color=vec3(0.26,0.25,0.23)*keyLight()*0.28+smoke.w*vec3(0.2,0.087,0.03);
            blend(sum,transmittance,color,alpha,t);
        }
    }
    // Iterate only occupied words. IDs are stable regardless of the order in which workgroups emitted them.
    uint groups=tileCount>0u ? 9u : 0u;
    for (uint group=0u;group<groups;group++)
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
                float depth=shape.w;
                vec2 local;
                float coverage;
                if (shape.x<0.0)
                {
                    vec2 coord;
                    float clipDepth;
                    if (!ribbonUV(id-GPU_COUNT,pixel,coord,clipDepth)) continue;
                    vec3 forward=vec3(scene.vp[0].w,scene.vp[1].w,scene.vp[2].w);
                    if (orthographic()) depth=clipDepth;
                    else if (dot(forward,forward)>0.5)
                        depth=clipDepth/max(0.001,dot(forward,rayAt(uv)));
                    if (depth>stop) continue;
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
                if (depth>stop || coverage<=0.0) continue;
                float fade=softness(stop-depth);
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
                blend(sum,transmittance,color,alpha,depth);
            }
        }
    }
    if (debug)
    {
        if (inspecting(F_CPUParticle) || inspecting(F_GPUParticle)) diagnostic=sum.rgb/max(sum.a,0.00001)*(1.0-transmittance);
        if (inspecting(F_OIT) && enabled(F_OIT))
            diagnostic=vec3(1.0-transmittance,min(1.0,sum.a*0.5),min(1.0,float(tileCount)/96.0));
        s.rgb=diagnostic;
    }
    else if (enabled(F_OIT)) s.rgb=mix(sum.rgb/max(sum.a,0.00001),s.rgb,transmittance);
    else s.rgb=sum.rgb+s.rgb*transmittance;
    if (!debug) s.rgb=clamp(s.rgb,0.0,enabled(F_HDR) ? 60000.0 : 1.0);
    imageStore(surfaceColor,p,s);
}
