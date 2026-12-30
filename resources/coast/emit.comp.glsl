#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_CULL
#include "common.glsl"
#include "bins.glsl"
layout(local_size_x=64) in;

void bin(uint id,vec3 head,vec3 tail,float size,float alpha,float frame)
{
    vec4 a=scene.vp*vec4(head,1);
    vec4 b=scene.vp*vec4(tail,1);
    if (a.w<=0.2 || b.w<=0.2 || alpha<=0.0) return;
    vec2 start=(0.5+0.5*a.xy/a.w)*scene.size.xy;
    vec2 end=(0.5+0.5*b.xy/b.w)*scene.size.xy;
    if (length(start-end)>scene.size.y*0.3) return;
    float radius=clamp(size*scene.size.y/a.w,0.62,48.0);
    vec2 minCorner=min(start,end)-radius;
    vec2 maxCorner=max(start,end)+radius;
    if (any(lessThan(maxCorner,vec2(0))) || any(greaterThanEqual(minCorner,scene.size.xy))) return;
    ivec2 lo=ivec2(max(vec2(0),minCorner))/16;
    ivec2 hi=ivec2(min(scene.size.xy-1.0,maxCorner))/16;
    simulation.values[SPRITE_BASE+2u*id]=vec4(start,end);
    simulation.values[SPRITE_BASE+2u*id+1u]=vec4(radius,alpha,frame,length(head-scene.eyeTime.xyz));
    for (int j=lo.y;j<=hi.y;j++)
    for (int i=lo.x;i<=hi.x;i++)
    {
        uint base=tileStart(ivec2(i,j));
        uint slot=atomicAdd(draws.values[base],1u);
        if (slot<96u) draws.values[base+1u+slot]=id;
    }
}

void main()
{
    uint id=gl_GlobalInvocationID.x;
    if (id>=GPU_COUNT)
    {
        if (scene.fx.y==0.0) return;
        uint index=id-GPU_COUNT;
        if ((index%8u)!=0u && scene.fx.w==0.0) return;
        vec4 a=effects.values[5120u+2u*index];
        vec4 b=effects.values[5121u+2u*index];
        bin(id,a.xyz,b.xyz,b.w*0.018,(1.0-a.w)*b.w*0.74,0.0);
        return;
    }
    bool spray=id<SPRAY_COUNT;
    float intensity=scene.sky.w;
    bool rain=float(id-SPRAY_COUNT)<float(GPU_COUNT-SPRAY_COUNT)*scene.precipitation.x;
    if (spray ? scene.fx.x==0.0 || scene.sea.x<-1000.0 :
        scene.counts.w==0.0 || float(id-SPRAY_COUNT)>=float(GPU_COUNT-SPRAY_COUNT)*intensity) return;
    uint idx=PARTICLE_BASE+id*2u;
    vec4 particle=simulation.values[idx];
    vec4 velocity=simulation.values[idx+1u];
    vec2 seed=vec2(float(id)*0.693, float(id)*1.137);
    float dt=scene.origin.w;
    vec3 eye=scene.eyeTime.xyz;
    bool spawn=scene.jitter.w>0.0 || particle.w>=1.0 || velocity.w<=0.0;
    if (!spray && (rain!=(velocity.w<4.0))) spawn=true;
    if (!spray && (particle.y<eye.y-12.0 || length(particle.xz-eye.xz)>30.0)) spawn=true;
    if (spawn)
    {
        float initial=scene.jitter.w>0.0 ? hash(seed+8.0) : 0.0;
        seed+=floor(scene.eyeTime.w);
        if (spray)
        {
            float angle=hash(seed)*PI*2.0;
            vec2 position=vec2(-10,-18)+vec2(cos(angle),sin(angle))*9.1;
            vec2 flow=effects.values[24576u+(id&63u)+((id>>4u)&63u)*64u].xy;
            vec2 horizontal=flow*2.4+scene.wind.xy*0.62;
            particle.xyz=vec3(position.x,scene.sea.x+0.045,position.y)-scene.origin.xyz;
            velocity=vec4(horizontal.x,1.1+hash(seed+2.0)*3.0,horizontal.y,0.5+hash(seed+3.0)*0.62);
        }
        else
        {
            vec2 offset=(vec2(hash(seed),hash(seed+3.0))-0.5)*37.0;
            particle.xyz=eye+vec3(offset.x,12.0,offset.y);
            velocity=vec4(scene.wind.x,rain?-17.0:-1.35,scene.wind.y,rain?1.45:17.0);
        }
        dt+=initial*velocity.w;
        particle.w=0.0;
    }
    if (spray)
    {
        // Integrate the acceleration over this step, including a randomized age on the first frame.
        velocity.y-=9.8*dt;
        particle.y+=4.9*dt*dt;
    }
    else if (!rain)
        velocity.xz=scene.wind.xy*0.32+sin(vec2(scene.eyeTime.w*1.7)+seed)*0.58;
    particle.xyz+=dt*velocity.xyz;
    particle.w+=dt/velocity.w;
    simulation.values[idx]=particle;
    simulation.values[idx+1u]=velocity;
    if (spray && particle.y<=scene.sea.x) return;
    vec3 tail=particle.xyz;
    if (!spray && rain) tail-=velocity.xyz*0.017;
    bin(id,particle.xyz,tail,spray?0.13+particle.w*0.34:(rain?0.007:0.025),spray?0.47:(rain?0.4:0.82),particle.w);
}
