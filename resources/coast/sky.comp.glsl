#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Ray lengths and scale heights are in kilometres.
const float earth = 6360.0;
float distanceTo(vec3 origin, vec3 dir, float radius)
{
    float b = dot(origin,dir);
    float d = b*b + radius*radius-dot(origin,origin);
    return d < 0.0 ? -1.0 : -b+sqrt(d);
}
vec2 density(vec3 p)
{
    return exp(-max(0.0,length(p)-earth)/vec2(8.0,1.2));
}
void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    vec2 a = ((vec2(p)+0.5)/vec2(256,128) - vec2(0.5,0))*vec2(2*PI,PI);
    vec3 dir = vec3(sin(a.x)*sin(a.y),cos(a.y),-cos(a.x)*sin(a.y));
    float altitude = dir.y;
    dir.y = max(0.013,dir.y);
    dir = normalize(dir);
    vec3 eye = vec3(0,earth+max(scene.eyeTime.y*0.001,0.001),0);
    vec3 light = scene.sun.xyz;
    float ds = max(0.0,distanceTo(eye,dir,earth+80.0))/20.0;
    vec3 betaR = vec3(0.0058,0.0135,0.0331);
    vec3 betaM = vec3(0.013 * scene.sky.y);
    vec2 depth = vec2(0);
    vec3 r = vec3(0), m = vec3(0);
    for (int i=0; i<20; i++)
    {
        vec3 pos = eye + (i+0.5)*ds*dir;
        vec2 sampleDensity = density(pos)*ds;
        depth += sampleDensity;
        float dt = max(0.0,distanceTo(pos,light,earth+80.0))/8.0;
        vec2 lightDepth = vec2(0);
        bool blocked = false;
        for (int k=0;k<8;k++)
        {
            vec3 q = pos+light*(k+0.5)*dt;
            if (length(q)<earth) { blocked = true; break; }
            lightDepth += density(q)*dt;
        }
        if (!blocked)
        {
            vec2 path = depth + lightDepth;
            vec3 transmittance = exp(-betaR*path.x-betaM*1.1*path.y);
            r += transmittance*sampleDensity.x;
            m += transmittance*sampleDensity.y;
        }
    }
    float mu = dot(dir,light), g = 0.76;
    float rayleigh = 3.0/(16.0*PI)*(1.0+mu*mu);
    float mie = (1.0-g*g)/(4.0*PI*pow(1.0+g*g-2.0*g*mu,1.5));
    vec3 c = 19.0*(r*betaR*rayleigh + m*betaM*mie);
    c += vec3(0.003,0.007,0.021) + vec3(0.012,0.018,0.03) * max(0.0,-light.y);
    float rain = min(1.0,scene.sky.w);
    c = mix(c, vec3(0.73,0.81,0.93)*dot(c,LUMA),rain*0.79);
    c *= 1.0-0.44*rain;
    c = mix(c,vec3(0.055,0.074,0.082)*max(0.06,light.y+0.28),smoothstep(0.0,0.19,-altitude));
    imageStore(environmentMap,p,vec4(c,1));
}
