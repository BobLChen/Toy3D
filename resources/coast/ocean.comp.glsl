#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "reflection.glsl"
#include "shadow.glsl"
layout(local_size_x=8,local_size_y=8) in;

float heightAt(ivec2 p) { ivec2 t = p & 127; return waves.samples[t.y*128+t.x].r; }

vec3 fourier(vec2 p)
{
    vec2 grid = p*(128.0/48.0);
    ivec2 cell = ivec2(floor(grid));
    vec2 f = fract(grid);
    float a=heightAt(cell), b=heightAt(cell+ivec2(1,0)), c=heightAt(cell+ivec2(0,1)), d=heightAt(cell+1);
    return vec3(mix(mix(a,b,f.x),mix(c,d,f.x),f.y),mix(b-a,d-c,f.y)*128.0/48.0,mix(c-a,d-b,f.x)*128.0/48.0);
}

void gerstner(inout vec3 wave, inout vec2 pos, vec2 dir, float wavelength, float steepness)
{
    float k = 2.0*PI / wavelength;
    float theta = dot(dir,pos)*k-sqrt(9.81*k)*scene.eyeTime.w;
    float amplitude = steepness/k;
    pos -= dir * (cos(theta)*amplitude);
    wave += vec3(amplitude*sin(theta),steepness*dir*cos(theta));
}

vec3 seaSurface(vec2 p,float distance)
{
    vec3 wave = vec3(0);
    if ((int(scene.sea.w)&2)!=0)
    {
        gerstner(wave,p,vec2(0.6,0.8),11.83,0.092);
        gerstner(wave,p,vec2(-0.8,0.6),6.3,0.098);
        gerstner(wave,p,vec2(0.28,0.96),2.92,0.082);
    }
    if ((int(scene.sea.w)&1)!=0)
    {
        wave += fourier(p)*vec3(0.68,0.74,0.74);
        wave += fourier(p*3.94+scene.eyeTime.w*0.26)*vec3(0.08,0.33,0.33);
        wave += fourier(p*18.3-scene.eyeTime.w*0.31)*vec3(0.013,0.26,0.26)*(1.0-smoothstep(30.0,130.0,distance));
    }
    return wave*scene.sea.y;
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(surfaceColor,p);
    vec2 uv = (vec2(p)+0.5)/scene.size.xy;
    vec3 ray = rayAt(uv);
    vec3 eye = scene.eyeTime.xyz;
    bool below = eye.y<scene.sea.x;
    float t = (scene.sea.x-eye.y)/(abs(ray.y)<1e-6 ? 1e-6 : ray.y);
    vec3 light = scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
    vec3 deep = vec3(0.009,0.107,0.133) * (0.09+smoothstep(-0.05,0.4,scene.sun.y));
    vec3 absorption = vec3(0.36,0.119,0.082);
    bool debug = scene.counts.y!=0.0 && scene.counts.y!=10.0;
    if (!debug && t>0.0 && t<min(4000.0,s.a+6.0) && scene.sea.x>-1000.0)
    {
        vec3 wave;
        float actual=t;
        for (int i=0;i<4;i++)
        {
            wave = seaSurface(eye.xz+scene.origin.xz+ray.xz*actual,t);
            actual = max(0.0,t+wave.x/ray.y);
        }
        t=actual;
        vec3 x = eye+ray*t;
        if (t<s.a)
        {
            vec3 n = normalize(vec3(-wave.y,1,-wave.z));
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
            vec3 reflection = skyLookup(reflected), ssr=vec3(0);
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
            float fresnel = 0.021+0.979*pow(1.0-saturate(dot(n,-ray)),5.0);
            if (below)
            {
                refraction = skyLookup(refract(ray,n,1.333));
                fresnel = max(fresnel,1.0-smoothstep(0.63,0.675,dot(n,-ray)));
                reflection = deep;
            }
            float sun = max(0.0,dot(reflected,light));
            float visibility = sampleShadow(x,vec3(0,1,0),light,cascade(x),vec2(p));
            vec3 glint = keyLight()*(pow(sun,850.0)*3.7 + pow(sun,54.0)*0.055)*visibility;
            vec2 flow = x.xz + scene.origin.xz - scene.eyeTime.w*vec2(0.51,0.07);
            float froth = fbm(flow * 1.94 + wave.yz);
            float shore = 1.0-smoothstep(0.06,2.7,path);
            float crest = smoothstep(0.24,0.45,wave.x)*0.72;
            float foam = smoothstep(0.55,1.26, (shore+crest)*scene.sea.z*(0.18+froth*1.71));
            foam *= 0.54+0.46*noise2(flow*12.0);
            vec3 foamLight = (skyLookup(vec3(0.1,0.99,0.03))+keyLight()*(0.049+visibility*light.y/PI))*0.93;
            s.rgb = mix(mix(refraction,reflection,fresnel)+glint,foamLight,foam);
            s.rgb = max(vec3(0),s.rgb);
            if (scene.counts.y==10.0) s.rgb=inspecting(F_SSR) ? ssr : reflection;
            s.a = t;
        }
    }
    if (below && !debug && !inspecting(F_SSR)) s.rgb=mix(deep,s.rgb,exp(-absorption*s.a));
    imageStore(waterColor,p,s);
}
