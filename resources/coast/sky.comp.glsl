#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "scattering.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Ray lengths and scale heights are in kilometres.
const float earth = 6360.0;
const float top=earth+80.0;
const ivec2 multiBase=ivec2(128,128);
const float groundAlbedo=0.12;

vec2 density(vec3 p)
{
    return exp(-max(0.0,length(p)-earth)/vec2(8.0,1.2));
}

float distanceToTop(vec3 p,vec3 dir)
{
    float b=dot(p,dir), r=length(p);
    float h=max(0.0,(top-r)*(top+r));
    float d=sqrt(b*b+h);
    return b>0.0 ? h/max(1e-6,b+d) : d-b;
}

float distanceToGround(vec3 p,vec3 dir)
{
    float b=dot(p,dir), r=length(p);
    float h=max(0.0,(r-earth)*(r+earth));
    float d=b*b-h;
    return (b<0.0 && d>=0.0) ? h/max(1e-6,-b+sqrt(d)) : -1.0;
}

vec3 optical(vec2 column,vec3 betaR,vec3 betaM)
{
    return betaR*column.x+1.1*betaM*column.y;
}

// Concentrate samples where the air is densest. Direct sunlight stops at the planet.
vec3 sunTransmission(vec3 p,vec3 light,vec3 betaR,vec3 betaM)
{
    if (distanceToGround(p,light)>=0.0) return vec3(0);
    float limit=distanceToTop(p,light);
    vec2 depth=vec2(0);
    for (int i=0;i<12;i++)
    {
        float t=float(i)/12.0;
        float ds=limit*float(2*i+1)/144.0;
        depth+=density(p+light*(t*t*limit+0.5*ds))*ds;
    }
    return exp(-optical(depth,betaR,betaM));
}

// Directional integral of single scattering and the response to a unit isotropic field.
// Higher orders use the convergent isotropic series. Coordinates are solar zenith cosine and height.
void bakeMultiple(ivec2 p,vec3 betaR,vec3 betaM)
{
    float x=float(p.x)/31.0*2.0-1.0;
    float y=x*abs(x);
    vec3 sun=vec3(sqrt(max(0.0,1.0-y*y)),y,0);
    float h=float(p.y)/31.0;
    vec3 eye=vec3(0,earth+max(0.001,h*h*80.0),0);
    vec3 direct=vec3(0),feedback=vec3(0);
    const int count=32;
    for (int j=0;j<count;j++)
    {
        float mu=(float(j)+0.5)*2.0/float(count)-1.0;
        float a=float(j)*2.39996323;
        float r=sqrt(1.0-mu*mu);
        vec3 dir=vec3(r*cos(a),mu,r*sin(a));
        float ground=distanceToGround(eye,dir);
        float limit=ground<0.0 ? distanceToTop(eye,dir) : ground;
        float cosine=dot(dir,sun);
        float phaseR=rayleighPhase(cosine),phaseM=miePhase(cosine,0.76);
        vec3 transmittance=vec3(1);
        for (int i=0;i<16;i++)
        {
            int k=ground>=0.0 ? 15-i : i;
            float t=float(k)/16.0;
            float ds=limit*float(2*k+1)/256.0;
            float along=t*t*limit+0.5*ds;
            vec3 pos=eye+dir*(ground>=0.0 ? limit-along : along);
            vec2 rho=density(pos)*ds;
            vec3 extinction=optical(rho,betaR,betaM);
            vec3 transmission=exp(-extinction);
            vec3 w=transmittance*(1.0-transmission)/max(vec3(1e-8),extinction);
            vec3 source=sunTransmission(pos,sun,betaR,betaM);
            direct+=w*source*(phaseR*betaR*rho.x+phaseM*betaM*rho.y);
            feedback+=w*(betaR*rho.x+betaM*rho.y);
            transmittance*=transmission;
        }
        if (ground>=0.0)
        {
            vec3 pos=eye+dir*ground;
            float irradiance=max(0.0,dot(normalize(pos),sun));
            direct+=transmittance*groundAlbedo*(irradiance/PI)*sunTransmission(pos,sun,betaR,betaM);
            feedback+=transmittance*groundAlbedo;
        }
    }
    vec3 mean=direct/float(count);
    vec3 albedo=clamp(feedback/float(count),0.0,0.99);
    imageStore(environmentMap,multiBase+p,vec4(mean/(1.0-albedo),albedo.g));
}

vec3 multiple(vec3 pos,vec3 sun)
{
    if (scene.atmosphere.w==0.0) return vec3(0);
    float c=clamp(dot(normalize(pos),sun),-1.0,1.0);
    vec2 uv=vec2(0.5+0.5*sign(c)*sqrt(abs(c)),sqrt(saturate((length(pos)-earth)/80.0)))*31.0;
    ivec2 cell=multiBase+min(ivec2(uv),ivec2(30));
    vec2 f=uv-vec2(cell-multiBase);
    return mix(mix(imageLoad(environmentMap,cell),imageLoad(environmentMap,cell+ivec2(1,0)),f.x),
        mix(imageLoad(environmentMap,cell+ivec2(0,1)),imageLoad(environmentMap,cell+1),f.x),f.y).rgb;
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    vec3 betaR=enabled(F_Rayleigh) ? vec3(0.0058,0.0135,0.0331) : vec3(0);
    vec3 betaM=enabled(F_Mie) ? vec3(0.013*scene.sky.y) : vec3(0);
    if (cmd.value.x==1u) { bakeMultiple(p,betaR,betaM); return; }
    bool diagnostic=inspecting(F_AtmosphericScattering)||inspecting(F_Rayleigh)||inspecting(F_Mie);
    if (!enabled(F_AtmosphericScattering))
    {
        vec3 base=mix(vec3(0.045,0.068,0.113),vec3(0.31,0.49,0.73),smoothstep(-0.12,0.48,scene.sun.y));
        imageStore(environmentMap,p,vec4(diagnostic ? vec3(0) : base,1));
        return;
    }
    vec2 a=((vec2(p)+0.5)/vec2(256,128)-vec2(0.5,0))*vec2(2*PI,PI);
    vec3 dir=vec3(sin(a.x)*sin(a.y),cos(a.y),-cos(a.x)*sin(a.y));
    vec3 eye=vec3(0,earth+clamp(scene.eyeTime.y*0.001,0.001,79.99),0);
    vec3 light=scene.sun.xyz;
    float ground=distanceToGround(eye,dir);
    float limit=ground>=0.0 ? ground : distanceToTop(eye,dir);
    float mu=clamp(dot(dir,light),-1.0,1.0);
    float phaseR=rayleighPhase(mu), phaseM=miePhase(mu,0.76);
    vec3 r=vec3(0),m=vec3(0),T=vec3(1);
    if (!enabled(F_RayMarching))
    {
        vec2 column=vec2(8,1.2)*density(eye);
        vec2 slant=ground<0.0 ? column/max(dir.y,0.09) : density(eye+dir*limit*0.5)*limit;
        vec2 path=slant*0.5+column/max(light.y,0.13);
        vec3 incoming=exp(-optical(path,betaR,betaM))*smoothstep(-0.12,0.0,light.y);
        r=incoming*slant.x*phaseR;
        m=incoming*slant.y*phaseM;
        T=exp(-optical(slant,betaR,betaM));
    }
    else for (int i=0;i<32;i++)
    {
        int k=ground>=0.0 ? 31-i : i;
        float t=float(k)/32.0;
        float ds=limit*float(2*k+1)/1024.0;
        float along=t*t*limit+0.5*ds;
        vec3 pos=eye+dir*(ground>=0.0 ? limit-along : along);
        vec2 rho=density(pos)*ds;
        vec3 transmission=exp(-optical(rho,betaR,betaM));
        vec3 weight=T*sqrt(transmission);
        vec3 sun=sunTransmission(pos,light,betaR,betaM);
        vec3 sky=multiple(pos,light);
        r+=weight*rho.x*(sun*phaseR+sky);
        m+=weight*rho.y*(sun*phaseM+sky);
        T*=transmission;
    }
    vec3 molecular=19.0*r*betaR;
    vec3 aerosol=19.0*m*betaM;
    vec3 c=molecular+aerosol;
    if (diagnostic)
    {
        vec3 component=inspecting(F_Rayleigh) ? molecular : inspecting(F_Mie) ? aerosol : c;
        imageStore(environmentMap,p,vec4(component,T.g));
        return;
    }
    if (ground>=0.0)
        c+=T*vec3(0.055,0.074,0.082)*max(0.06,light.y+0.28);
    c+=vec3(0.003,0.007,0.021)+vec3(0.012,0.018,0.03)*max(0.0,-light.y);
    float rain=min(1.0,scene.sky.w);
    c=mix(c,vec3(0.73,0.81,0.93)*dot(c,LUMA),rain*0.79);
    c*=1.0-0.44*rain;
    imageStore(environmentMap,p,vec4(c,T.g));
}
