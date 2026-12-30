#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "scattering.glsl"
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
    bool diagnostic=inspecting(F_AtmosphericScattering)||inspecting(F_Rayleigh)||inspecting(F_Mie);
    if (!enabled(F_AtmosphericScattering))
    {
        vec3 base=mix(vec3(0.045,0.068,0.113),vec3(0.31,0.49,0.73),smoothstep(-0.12,0.48,scene.sun.y));
        imageStore(environmentMap,p,vec4(diagnostic ? vec3(0) : base,1));
        return;
    }
    float altitude = dir.y;
    dir.y = max(0.013,dir.y);
    dir = normalize(dir);
    vec3 eye = vec3(0,earth+clamp(scene.eyeTime.y*0.001,0.001,79.99),0);
    vec3 light = scene.sun.xyz;
    float ds = max(0.0,distanceTo(eye,dir,earth+80.0))/32.0;
    vec3 betaR = enabled(F_Rayleigh) ? vec3(0.0058,0.0135,0.0331) : vec3(0);
    vec3 betaM = enabled(F_Mie) ? vec3(0.013 * scene.sky.y) : vec3(0);
    vec2 depth = vec2(0);
    vec3 r = vec3(0), m = vec3(0);
    if (!enabled(F_RayMarching))
    {
        // Plane-parallel fallback with finite air mass at grazing angles.
        vec2 column=vec2(8,1.2)*density(eye);
        vec2 slant=column/max(dir.y,0.09);
        vec2 toSun=column/max(light.y,0.13);
        vec2 path=slant*0.5+toSun;
        vec3 transmittance=exp(-betaR*path.x-betaM*1.1*path.y)*smoothstep(-0.12,0.0,light.y);
        r=transmittance*slant.x;
        m=transmittance*slant.y;
    }
    else for (int i=0; i<32; i++)
    {
        vec3 pos = eye + (i+0.5)*ds*dir;
        vec2 sampleDensity = density(pos)*ds;
        depth += sampleDensity;
        float horizon=dot(pos,light);
        if (horizon<0.0 && dot(pos,pos)-horizon*horizon<earth*earth) continue;
        float dt = max(0.0,distanceTo(pos,light,earth+80.0))/12.0;
        vec2 lightDepth = vec2(0);
        bool blocked = false;
        for (int k=0;k<12;k++)
        {
            vec3 q = pos+light*(k+0.5)*dt;
            if (length(q)<earth) { blocked = true; break; }
            lightDepth += density(q)*dt;
        }
        if (!blocked)
        {
            vec2 path = depth - sampleDensity*0.5 + lightDepth;
            vec3 transmittance = exp(-betaR*path.x-betaM*1.1*path.y);
            r += transmittance*sampleDensity.x;
            m += transmittance*sampleDensity.y;
        }
    }
    float mu = clamp(dot(dir,light),-1.0,1.0);
    vec3 molecular=19.0*r*betaR*rayleighPhase(mu);
    vec3 aerosol=19.0*m*betaM*miePhase(mu,0.76);
    vec3 c=molecular+aerosol;
    if (diagnostic)
    {
        vec3 component=inspecting(F_Rayleigh) ? molecular : inspecting(F_Mie) ? aerosol : c;
        imageStore(environmentMap,p,vec4(component,1));
        return;
    }
    c += vec3(0.003,0.007,0.021) + vec3(0.012,0.018,0.03) * max(0.0,-light.y);
    float rain = min(1.0,scene.sky.w);
    c = mix(c, vec3(0.73,0.81,0.93)*dot(c,LUMA),rain*0.79);
    c *= 1.0-0.44*rain;
    c = mix(c,vec3(0.055,0.074,0.082)*max(0.06,light.y+0.28),smoothstep(0.0,0.19,-altitude));
    imageStore(environmentMap,p,vec4(c,1));
}
