#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "reflection.glsl"
#include "shadow.glsl"
layout(local_size_x=8,local_size_y=8) in;

#include "waves.glsl"

// Exact unpolarized dielectric reflectance including the critical angle.
float dielectric(float cosI,float eta)
{
    float sinT2=eta*eta*(1.0-cosI*cosI);
    if (sinT2>=1.0) return 1.0;
    float cosT=sqrt(1.0-sinT2);
    float rs=(eta*cosI-cosT)/max(1e-6,eta*cosI+cosT);
    float rp=(cosI-eta*cosT)/max(1e-6,cosI+eta*cosT);
    return 0.5*(rs*rs+rp*rp);
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(surfaceColor,p);
    vec2 uv = (vec2(p)+0.5)/scene.size.xy;
    vec3 ray = rayAt(uv);
    vec3 eye = rayOrigin(uv);
    bool oceanView = scene.counts.y==15.0;
    if (inspecting(F_FFTOcean) || inspecting(F_GerstnerWave))
    {
        vec2 at=(uv-0.5)*tileLength;
        vec3 value=vec3(0);
        if (inspecting(F_FFTOcean) && (int(scene.sea.w)&1)!=0) value=0.5+fourier(at)*scene.sea.y;
        if (inspecting(F_GerstnerWave) && (int(scene.sea.w)&2)!=0) value=0.5+gerstner(at);
        imageStore(waterColor,p,vec4(value,s.a));
        return;
    }
    float dy=abs(ray.y)<1e-5 ? (ray.y<0.0 ? -1e-5 : 1e-5) : ray.y;
    float waterline=scene.sea.x;
    if (abs(eye.y-waterline)<2.0*scene.sea.y)
        waterline+=seaSurface(eye.xz+scene.origin.xz,0.0).x;
    bool below=eye.y<waterline;
    float t=(waterline-eye.y)/dy;
    vec3 light = scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
    vec3 deep = vec3(0.009,0.107,0.133) * (0.09+smoothstep(-0.05,0.4,scene.sun.y));
    vec3 absorption = scene.absorption.xyz;
    bool debug = scene.counts.y!=0.0 && scene.counts.y!=10.0 && !oceanView;
    if (oceanView) s.rgb=vec3(0);
    if ((below || inspecting(F_Underwater)) && !enabled(F_Underwater)) { imageStore(waterColor,p,s); return; }
    if (below && inspecting(F_Underwater)) s.rgb=exp(-absorption*s.a);
    if (!debug && t>0.0 && t<min(4000.0,s.a+6.0) && scene.sea.x>-1000.0)
    {
        vec3 wave;
        float actual=t;
        for (int i=0;i<4;i++)
        {
            wave=seaSurface(eye.xz+scene.origin.xz+ray.xz*actual,t);
            float error=eye.y+dy*actual-scene.sea.x-wave.x;
            if (abs(error)<0.0005 || i==3) break;
            float slope=dy-dot(ray.xz,wave.yz);
            float delta=error/(abs(slope)>0.01 ? slope : dy);
            actual=max(0.001,actual-clamp(delta,-0.45*t,0.45*t));
        }
        t=actual;
        vec3 x = eye+ray*t;
        if (t<s.a)
        {
            vec3 n = normalize(vec3(-wave.y,1,-wave.z));
            // Short-lived expanding capillary rings on rainy water, in world coordinates.
            if (scene.precipitation.x>0.0 && t<65.0)
            {
                vec2 grid=(x.xz+scene.origin.xz)*2.8;
                vec2 cell=floor(grid);
                vec2 jitter=vec2(hash(cell+8.3),hash(cell+31.9))-0.5;
                vec2 d=fract(grid)-0.5-jitter*0.26;
                float r=length(d);
                float age=fract(scene.eyeTime.w*1.7+hash(cell));
                float band=(r-0.33*age)*18.0;
                float ripple=sin(band*2.8)*exp(-band*band)*sin(age*PI)*(1.0-smoothstep(0.3,0.37,r));
                n.xz+=0.09*scene.precipitation.x*ripple*d/max(r,0.001)*(1.0-smoothstep(25.0,65.0,t));
            }
            n = normalize(mix(n,vec3(0,1,0),0.89*smoothstep(100.0,820.0,t)));
            if (below) n=-n;
            float path = s.a-t;
            vec2 offset = n.xz * (0.056*saturate(path*0.4));
            ivec2 q = clamp(ivec2((uv+offset)*scene.size.xy),ivec2(0),ivec2(scene.size.xy)-1);
            vec4 bent = imageLoad(surfaceColor,q);
            if (bent.a<=t) bent=s;
            vec3 transmission = exp(-absorption*max(0.0,bent.a-t));
            vec3 refraction = mix(deep,bent.rgb,transmission);
            vec3 reflected = reflect(ray,n);
            vec3 reflection = below ? deep : skyLookup(reflected), ssr=vec3(0);
            if ((int(scene.lighting.w)&1)!=0 && t<160.0)
            {
                ivec2 hit;
                if (march(x+n*0.095,reflected,0.42,hit))
                {
                    float fade=hitConfidence(hit)*(1.0-smoothstep(128.0,160.0,t));
                    ssr=vec3(0.15,0.72,1.0)*fade;
                    reflection=mix(reflection,imageLoad(surfaceColor,hit).rgb,fade);
                }
            }
            float fresnel=dielectric(saturate(dot(n,-ray)),below ? 1.333 : 1.0/1.333);
            if (below)
            {
                vec3 outgoing=refract(ray,n,1.333);
                refraction=fresnel==1.0 ? vec3(0) : skyLookup(outgoing);
            }
            // Resolve short wind ripples in the sun glitter without destabilizing SSR hits.
            vec3 specularRay=reflected;
            if ((int(scene.sea.w)&1)!=0 && t<95.0 && dot(reflected,light)>0.83)
            {
                vec2 location=x.xz+scene.origin.xz;
                vec2 slope=fourier(location*2.4+scene.eyeTime.w*0.45).yz;
                slope+=fourier(location*6.1-scene.eyeTime.w*0.81).yz*0.55;
                float fade=(1.0-smoothstep(28.0,95.0,t))*smoothstep(0.83,0.93,dot(reflected,light));
                specularRay=reflect(ray,normalize(n-vec3(slope.x,0,slope.y)*min(0.55,2.4*scene.sea.y)*fade));
            }
            float sun = max(0.0,dot(specularRay,light));
            float visibility = sampleShadow(x,vec3(0,1,0),light,cascade(x),vec2(p));
            vec3 glint = keyLight()*(pow(sun,850.0)*3.7 + pow(sun,54.0)*0.055)*visibility;
            vec2 flow = x.xz + scene.origin.xz - scene.eyeTime.w*vec2(0.51,0.07);
            float shore = 1.0-smoothstep(0.06,2.7,path);
            vec2 crest=vec2(0);
            if ((int(scene.sea.w)&4)!=0) crest=sampleWave(x.xz+scene.origin.xz,foamBank()).xy;
            float strength=(shore+crest.x)*scene.sea.z;
            float foam=0.0;
            // The five octaves sum to at most 0.52*(1-0.49^5)/(1-0.49) < 1.
            if (strength*1.89>0.55)
            {
                float froth=fbm(flow*1.94+wave.yz);
                foam=smoothstep(0.55,1.26,strength*(0.18+froth*1.71));
                foam*=0.54+0.46*noise2(flow*12.0);
            }
            vec3 foamLight = (skyLookup(vec3(0.1,0.99,0.03))+keyLight()*(0.049+visibility*light.y/PI))*0.93;
            s.rgb = mix(mix(refraction,reflection,fresnel)+glint,foamLight,foam);
            s.rgb = max(vec3(0),s.rgb);
            if (scene.counts.y==10.0) s.rgb=inspecting(F_SSR) ? ssr : reflection;
            if (inspecting(F_Foam)) s.rgb=vec3(crest.y,crest.x,scene.sea.z>0.0 ? shore : 0.0);
            if (inspecting(F_Underwater) && enabled(F_Underwater))
                s.rgb=vec3(fresnel,exp(-absorption.y*(below?t:path)),1.0-fresnel);
            s.a = t;
        }
    }
    if (below && !debug && !oceanView && !inspecting(F_SSR)) s.rgb=mix(deep,s.rgb,exp(-absorption*s.a));
    imageStore(waterColor,p,s);
}
