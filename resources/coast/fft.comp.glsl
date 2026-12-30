#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=128) in;
shared vec2 row[128];

vec2 multiplyComplex(vec2 a, vec2 b) { return vec2(a.x*b.x-a.y*b.y,a.x*b.y+a.y*b.x); }

vec2 spectralAmplitude(vec2 k,float energy)
{
    float phase = hash(k+27.3)*2.0*PI;
    float amplitude = sqrt(-log(max(0.000001,hash(k*3.73+1.0)))*energy);
    return amplitude*vec2(cos(phase),sin(phase));
}

vec2 spectrum(ivec2 index)
{
    ivec2 freq = ((index+64)%128)-64;
    if (all(equal(freq,ivec2(0))) || any(equal(freq,ivec2(-64)))) return vec2(0);
    vec2 k = vec2(freq)*(2.0*PI/48.0);
    float k2 = dot(k,k);
    vec2 wind = scene.wind.xy;
    if (dot(wind,wind)<1e-8) return vec2(0);
    float scale = 6.0 + length(wind)*1.7;
    float alignment = dot(k,normalize(wind));
    float phillips = 0.000003 * exp(-1.0/(k2*scale*scale)-0.025*k2)
        * (0.17+0.83*alignment*alignment/k2)/(k2*k2);
    float theta = sqrt(9.81*length(k))*scene.eyeTime.w;
    vec2 forward = vec2(cos(theta),sin(theta));
    vec2 conjugate = vec2(1,-1);
    return multiplyComplex(spectralAmplitude(k,phillips),forward)
        + multiplyComplex(spectralAmplitude(-k,phillips),forward)*conjugate;
}

void main()
{
    uint line = gl_WorkGroupID.x;
    uint i = gl_LocalInvocationIndex;
    bool first = cmd.value.x==0u;
    uint address = first ? line*128u+i : i*128u+line;
    // Convert continuous mode coefficients into the unnormalized DFT input.
    vec2 f = first ? spectrum(ivec2(i,line))*(128.0*128.0) : waves.samples[address].xy;
    vec2 frequency = first ? f : waves.samples[address].zw;
    row[bitfieldReverse(i)>>25u] = f;
    barrier();
    // Radix-2 inverse butterflies. The continuous spectrum is scaled before inversion.
    for (uint width=1u;width<128u;width*=2u)
    {
        if (i<64u)
        {
            uint k = i%width;
            uint a = 2u*(i-k)+k;
            float theta = PI*float(k)/float(width);
            vec2 even = row[a];
            vec2 odd = multiplyComplex(row[a+width],vec2(cos(theta),sin(theta)));
            row[a] = even+odd;
            row[a+width] = even-odd;
        }
        barrier();
    }
    waves.samples[address] = vec4(row[i]/128.0,frequency);
}
