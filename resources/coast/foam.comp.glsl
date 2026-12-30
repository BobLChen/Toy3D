#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "waves.glsl"
layout(local_size_x=8,local_size_y=8) in;

// The directional swell and short waves have non-integral periods. Match both sides of the
// transport grid with a smooth overlap before advection, leaving the central field unchanged.
vec3 rowWave(vec2 p,float blend)
{
    vec3 a=seaSurface(p,0.0);
    if (blend>0.0) a=mix(a,seaSurface(p-vec2(tileLength,0),0.0),blend);
    return a;
}

vec3 periodicWave(vec2 p)
{
    vec2 t=smoothstep(vec2(0.75),vec2(1.0),p/tileLength);
    vec3 wave=rowWave(p,t.x);
    if (t.y>0.0) wave=mix(wave,rowWave(p-vec2(0,tileLength),t.x),t.y);
    return wave;
}

void main()
{
    ivec2 cell=ivec2(gl_GlobalInvocationID.xy);
    vec2 p=vec2(cell)*(tileLength/float(waveGrid));
    vec3 wave=periodicWave(p);
    float height=smoothstep(0.09,0.34,wave.x);
    float slope=smoothstep(0.155,0.38,length(wave.yz));
    float source=height*(0.28+0.72*slope);
    vec2 velocity=0.15*scene.wind.xy-0.44*wave.yz;
    float coverage=source;
    int next=foamBank();
    if (cmd.value.x==0u)
    {
        float dt=uintBitsToFloat(cmd.value.y);
        float old=dt==0.0 ? waves.samples[waveCount*3-next+waveIndex(cell)].x :
            sampleWave(p-velocity*dt,waveCount*3-next).x;
        float decay=log(2.0)/scene.absorption.w;
        float injection=2.8*source;
        float equilibrium=injection/(decay+injection);
        coverage=dt==0.0 ? old : mix(equilibrium,old,exp(-(injection+decay)*dt));
    }
    waves.samples[next+waveIndex(cell)]=vec4(saturate(coverage),source,velocity);
}
