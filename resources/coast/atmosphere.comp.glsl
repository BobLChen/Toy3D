#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "shadow.glsl"
layout(local_size_x=8,local_size_y=8) in;

float noise3(vec3 p)
{
    vec2 base = p.xz+vec2(19.37,41.73)*floor(p.y);
    float t = fract(p.y);
    return mix(noise2(base),noise2(base+vec2(19.37,41.73)),t*t*(3.0-2.0*t));
}

float density(vec3 p)
{
    float h = (p.y-640.0)/410.0;
    if (h<=0.0 || h>=1.0) return 0.0;
    p.xz -= scene.wind.xy*scene.eyeTime.w*2.0;
    p *= vec3(0.00158,0.00232,0.00158);
    float n = noise3(p)*0.51 + noise3(p*2.17)*0.25 + noise3(p*4.7)*0.13 + noise3(p*11.4)*0.07;
    n += noise3(p*21.73)*0.04;
    float weather = min(1.0,scene.sky.w)*0.19;
    float threshold = 0.86-scene.sky.x*0.73-weather;
    return saturate((n-threshold)*6.0)*smoothstep(0.0,0.22,h)*(1.0-smoothstep(0.36,1.0,h));
}

vec3 clouds(vec3 eye,vec3 ray,vec3 light,vec3 background,float dither,float limit)
{
    if (abs(ray.y)<0.04 || scene.sky.x==0.0) return background;
    float t0 = (640.0-eye.y)/ray.y;
    float t1 = (1050.0-eye.y)/ray.y;
    float start = max(0.0,min(t0,t1));
    float end = min(max(t0,t1),limit);
    if (start>=end) return background;
    float stepLength = (end-start)/24.0;
    float transmission = 1.0;
    vec3 sum = vec3(0);
    float cosine = max(0.0,dot(ray,light));
    float scattering = 0.175 + 0.31*pow(cosine,7.0) + 0.53*pow(cosine,63.0);
    vec3 ambient = skyLookup(vec3(0.15,0.96,0.19))*0.61;
    for (int i=0;i<24;i++)
    {
        vec3 p = eye+ray*(start+stepLength*(dither+i));
        float d = density(p);
        if (d<0.004) continue;
        float opacity = 1.0-exp(-0.024*d*stepLength);
        float optical = 0.0;
        for (int k=0;k<4;k++) optical += density(p+light*(31.0+55.0*k));
        float sunlight = 0.12+exp(-optical*1.14);
        vec3 incoming = ambient + keyLight()*scattering*sunlight;
        sum += incoming*opacity*transmission;
        transmission *= 1.0-opacity;
        if (transmission<0.01) break;
    }
    return mix(background,sum+background*transmission,smoothstep(0.05,0.28,abs(ray.y)));
}

// Integrate a narrow rotating cone at the closest approach of the eye ray and the beam.
// Stop at the first solid or water surface. The beacon switches on around sunset.
vec3 beaconLight(vec3 eye, vec3 dir, float stop)
{
    float night=1.0-smoothstep(-0.12,0.07,scene.sun.y);
    if (night==0.0) return vec3(0);
    vec3 offset=eye+scene.origin.xyz-vec3(-10,18.87,-18);
    float angle=(scene.eyeTime.w-4.0)*0.51-0.35;
    vec3 beam=normalize(vec3(cos(angle),-0.022,sin(angle)));
    float b=dot(dir,beam);
    float t=(b*dot(beam,offset)-dot(dir,offset))/max(0.00001,1.0-b*b);
    if (t<0.0 || t>stop) return vec3(0);
    vec3 closest=offset+t*dir;
    float v=dot(closest,beam);
    float radius=0.49+max(0.0,v)*0.052;
    float r=length(closest-beam*v)/radius;
    float beamPower=exp(-r*r*1.75-max(0.0,v)/52.0)*smoothstep(0.25,1.8,v);
    float haze=noise3((eye+dir*t+scene.origin.xyz)*0.16);
    return vec3(0.185,0.134,0.068)*beamPower*night*(0.37+haze)*scene.sky.z;
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(waterColor,p);
    if (scene.counts.y==0.0 && scene.eyeTime.y>scene.sea.x)
    {
        vec2 uv = (vec2(p)+0.5)/scene.size.xy;
        vec3 dir = rayAt(uv);
        vec3 eye = scene.eyeTime.xyz;
        vec3 light = scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
        float dither = hash(vec2(p)+(scene.options.x==0.0 ? 0.0 : scene.jitter.z));
        s.rgb = clouds(eye+scene.origin.xyz,dir,light,s.rgb,dither,s.a);
        float lengthInFog = min(1400.0,s.a);
        float stepLength = lengthInFog/12.0;
        float transmittance=1.0, sunlight=0.0;
        for (int i=0;i<12;i++)
        {
            vec3 q = eye + dir*(i+dither)*stepLength;
            float mist = exp(-max(0.0,q.y)*0.028) * (0.0027*scene.sky.z+0.0035*min(1.0,scene.sky.w));
            mist *= 0.73 + noise3((q+scene.origin.xyz)*0.032)*0.57;
            float opacity = 1.0-exp(-stepLength*mist);
            int layer = cascade(q);
            float vis = 1.0;
            if (layer>=0)
            {
                vec3 l = (scene.lightVP[layer]*vec4(q,1)).xyz;
                float z = texelFetch(shadows,ivec2((l.xy*0.5+0.5+vec2(layer,0))*1024.0),0).r;
                vis = step(l.z-0.00007,z);
            }
            sunlight += transmittance*vis*opacity;
            transmittance *= 1.0-opacity;
        }
        float phase = pow(saturate(dot(dir,light)),8.0);
        vec3 haze = skyLookup(normalize(vec3(dir.x,0.085,dir.z)))*0.61;
        s.rgb = s.rgb*transmittance + haze*(1.0-transmittance) + keyLight()*(0.022+0.06*phase)*sunlight;
        s.rgb += beaconLight(eye,dir,s.a);
    }
    imageStore(fogColor,p,s);
}
