#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "shadow.glsl"
#include "scattering.glsl"
layout(local_size_x=8,local_size_y=8) in;

float noise3(vec3 p)
{
    vec2 base = p.xz+vec2(19.37,41.73)*floor(p.y);
    float t = fract(p.y);
    return mix(noise2(base),noise2(base+vec2(19.37,41.73)),t*t*(3.0-2.0*t));
}

float cachedLayer(vec2 p)
{
    vec2 cell=floor(p)-vec2(0,16);
    if (any(lessThan(cell,vec2(0))) || any(greaterThanEqual(cell,vec2(128,256)))) return noise2(p);
    vec4 values=metering.lattice[int(cell.x)+128*int(cell.y)];
    vec2 f=fract(p);
    f=f*f*(3.0-2.0*f);
    return mix(mix(values.x,values.y,f.x),mix(values.z,values.w,f.x),f.y);
}

float lowOctave(vec3 p)
{
    if (!enabled(F_Noise)) return 0.5;
    vec2 base=p.xz+vec2(19.37,41.73)*floor(p.y);
    float t=fract(p.y);
    return mix(cachedLayer(base),cachedLayer(base+vec2(19.37,41.73)),t*t*(3.0-2.0*t));
}

float density(vec3 p)
{
    float h = (p.y-640.0)/410.0;
    if (h<=0.0 || h>=1.0) return 0.0;
    p.xz -= scene.wind.xy*scene.eyeTime.w*2.0;
    p *= vec3(0.00158,0.00232,0.00158);
    float weather = min(1.0,scene.sky.w)*0.19;
    float threshold = 0.86-scene.sky.x*0.73-weather;
    // Each remaining octave is nonnegative. Bound both empty and fully saturated samples.
    float opaque = threshold + 1.0/6.0;
    float shape = smoothstep(0.0,0.22,h)*(1.0-smoothstep(0.36,1.0,h));
    float n = lowOctave(p)*0.51 + lowOctave(p*2.17)*0.25;
    if (n+0.24<=threshold) return 0.0;
    if (n>=opaque) return shape;
    n+=noise3(p*4.7)*0.13;
    if (n+0.11<=threshold) return 0.0;
    if (n>=opaque) return shape;
    n+=noise3(p*11.4)*0.07 + noise3(p*21.73)*0.04;
    return saturate((n-threshold)*6.0)*smoothstep(0.0,0.22,h)*(1.0-smoothstep(0.36,1.0,h));
}

vec3 clouds(vec3 eye,vec3 ray,vec3 light,vec3 background,float dither,float limit,out float opacityTotal,out float samples,out float sunlit)
{
    opacityTotal=0.0;
    sunlit=0.0;
    samples=0.0;
    if (!enabled(F_RayMarching) || !enabled(F_VolumetricCloud) || scene.sky.x==0.0) return background;
    if (abs(ray.y)<1e-5 && (eye.y<640.0 || eye.y>1050.0)) return background;
    bool inside=eye.y>=640.0 && eye.y<=1050.0;
    if (!inside && abs(ray.y)<=0.05 && !inspecting(F_RayMarching)) return background;
    float dy=abs(ray.y)<1e-5 ? 1e-5 : ray.y;
    float t0 = (640.0-eye.y)/dy;
    float t1 = (1050.0-eye.y)/dy;
    float start = max(0.0,min(t0,t1));
    float end = min(max(t0,t1),limit);
    if (start>=end) return background;
    int steps=int(scene.atmosphere.y);
    float stepLength = (end-start)/float(steps);
    float transmission = 1.0;
    vec3 sum = vec3(0);
    float cosine = max(0.0,dot(ray,light));
    float scattering = 0.175 + 0.31*pow(cosine,7.0) + 0.53*pow(cosine,63.0);
    vec3 ambient = skyLookup(vec3(0.15,0.96,0.19))*0.61;
    for (int i=0;i<steps;i++)
    {
        vec3 p = eye+ray*(start+stepLength*(dither+i));
        samples+=1.0;
        float d = density(p);
        if (d<0.004) continue;
        float opacity = 1.0-exp(-0.024*d*stepLength);
        float shadowLength=min(1200.0,max(0.0,1050.0-p.y)/max(light.y,0.001));
        float optical=0.0;
        for (int k=0;k<6;k++)
        {
            float a=float(k)/6.0, b=float(k+1)/6.0;
            float width=shadowLength*(b*b-a*a);
            optical+=density(p+light*(a*a*shadowLength+width*0.5))*width;
            if (optical>230.0) break;
        }
        float direct=exp(-optical*0.024);
        sunlit+=direct*opacity*transmission;
        float sunlight=0.12+0.88*direct;
        vec3 incoming = ambient + keyLight()*scattering*sunlight;
        sum += incoming*opacity*transmission;
        transmission *= 1.0-opacity;
        if (transmission<0.01) break;
    }
    float fade=inside ? 1.0 : smoothstep(0.05,0.28,abs(ray.y));
    sunlit*=fade;
    opacityTotal=fade*(1.0-transmission);
    return mix(background,sum+background*transmission,fade);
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

// Integrate inverse-square point light falloff through a finite segment of mist.
// Clip the segment at opaque geometry or water to avoid halos through foreground objects.
vec3 lampMist(vec3 eye,vec3 ray,float stop,float extinction)
{
    if (scene.precipitation.z<=0.0 || extinction<=0.0) return vec3(0);
    vec3 sum=vec3(0);
    for (int i=0;i<min(16,int(scene.lightCount.x));++i)
    {
        LocalLamp lamp=scene.lamps[i];
        if (lamp.radianceOuter.w>-1.0) continue;
        vec3 delta=lamp.positionRange.xyz-eye;
        float along=dot(ray,delta);
        float r=lamp.positionRange.w*0.52;
        if (along<0.0 || along>stop+r) continue;
        float d2=max(0.0,dot(delta,delta)-along*along);
        if (d2>=r*r) continue;
        float extent=sqrt(r*r-d2);
        float a=max(0.0,along-extent);
        float b=min(stop,along+extent);
        if (a>=b) continue;
        float d=sqrt(d2+0.19);
        float integral=(atan((b-along)/d)-atan((a-along)/d))/d;
        float falloff=1.0-d2/(r*r);
        float height=exp(-0.028*max(0.0,lamp.positionRange.y));
        sum+=lamp.radianceOuter.rgb*integral*falloff*falloff*height*exp(-extinction*a);
    }
    return sum*(scene.precipitation.z*extinction/(4.0*PI));
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(waterColor,p);
    bool debug=scene.counts.y==14.0;
    if (scene.counts.y!=0.0 && !debug) { imageStore(fogColor,p,s); return; }
    vec2 uv=(vec2(p)+0.5)/scene.size.xy;
    vec3 dir=rayAt(uv);
    vec3 eye=rayOrigin(uv);
    vec3 light=scene.sun.y>=0.0 ? scene.sun.xyz : -scene.sun.xyz;
    if (inspecting(F_AtmosphericScattering)||inspecting(F_Rayleigh)||inspecting(F_Mie))
        s.rgb=skyLookup(dir);
    else if (inspecting(F_DayNight))
    {
        vec3 color=skyLookup(dir);
        float sun=pow(saturate(dot(dir,scene.sun.xyz)),128.0);
        float moon=pow(saturate(dot(dir,-scene.sun.xyz)),128.0);
        s.rgb=color*0.32+vec3(1,0.56,0.14)*sun+vec3(0.15,0.33,1)*moon;
        // The lower strip shows the entire day and a live time marker.
        if (uv.y>0.86)
        {
            float altitude=sin(1.12*sin((uv.x-0.25)*2.0*PI));
            s.rgb=mix(vec3(0.045,0.102,0.26),vec3(1,0.61,0.16),smoothstep(-0.09,0.22,altitude));
            if (abs(uv.x-scene.sun.w/24.0)*scene.size.x<1.5) s.rgb=vec3(1);
            if (!enabled(F_DayNight)) s.rgb=vec3(dot(s.rgb,LUMA));
        }
    }
    else if (inspecting(F_Weather))
    {
        float slope=readZ(uv)==1.0 ? 0.0 : saturate(texelFetch(normalMap,p,0).y);
        s.rgb=vec3(scene.precipitation.y,slope*(scene.precipitation.x+scene.precipitation.y),scene.precipitation.x);
    }
    else if (eye.y>scene.sea.x)
    {
        float dither=debug ? 0.5 : hash(vec2(p)+(scene.options.x==0.0 ? 0.0 : scene.jitter.z));
        float cloudOpacity, cloudSteps, cloudSun;
        s.rgb=clouds(eye+scene.origin.xyz,dir,light,s.rgb,dither,s.a,cloudOpacity,cloudSteps,cloudSun);
        float distance=min(1400.0,s.a);
        float mist=enabled(F_HeightFog) ? 0.00185*scene.sky.z+0.0018*scene.sky.w : 0.0;
        float heightDepth=mist*columnDensity(eye.y,dir.y,distance,1.0/0.028);
        float densityScale=enabled(F_RayMarching) && enabled(F_VolumetricFog) ?
            0.00082*scene.atmosphere.x+0.0017*scene.sky.w : 0.0;
        float transmittance=1.0, sunlight=0.0, samples=0.0;
        int steps=int(scene.atmosphere.z);
        float stepLength=distance/float(steps);
        if (densityScale>0.0)
        for (int i=0;i<steps;i++)
        {
            vec3 q=eye+dir*(i+dither)*stepLength;
            samples+=1.0;
            float extinction=densityScale*exp(-max(0.0,q.y)*0.028);
            if (extinction*stepLength<0.000001)
            {
                if (dir.y>=0.0) { samples=float(steps); break; }
                continue;
            }
            extinction*=0.48+noise3((q+scene.origin.xyz)*0.032)*1.04;
            float opacity=1.0-exp(-stepLength*extinction);
            int layer=cascade(q);
            float vis=1.0;
            if (layer>=0)
            {
                vec3 l=(scene.lightVP[layer]*vec4(q,1)).xyz;
                float z=texelFetch(shadows,ivec2((l.xy*0.5+0.5+vec2(layer,0))*1024.0),0).r;
                vis=step(l.z-0.00007,z);
            }
            sunlight+=transmittance*vis*opacity;
            transmittance*=1.0-opacity;
            if (transmittance<0.005) break;
        }
        float mu=dot(dir,light);
        float phase=pow(saturate(mu),8.0);
        vec3 haze=skyLookup(normalize(vec3(dir.x,0.085,dir.z)))*0.61;
        float heightT=exp(-heightDepth);
        float totalT=heightT*transmittance;
        s.rgb=s.rgb*totalT+haze*(1.0-totalT)+keyLight()*(0.022+0.06*phase)*
            (sunlight*heightT+0.55*(1.0-heightT));
        s.rgb+=lampMist(eye,dir,s.a,densityScale);
        if (beaconEnabled() && densityScale>0.0) s.rgb+=beaconLight(eye,dir,s.a);
        if (inspecting(F_VolumetricCloud)) s.rgb=vec3(cloudOpacity,cloudSun,max(0.0,cloudOpacity-cloudSun));
        if (inspecting(F_HeightFog)) s.rgb=vec3(1.0-heightT);
        if (inspecting(F_VolumetricFog)) s.rgb=vec3(1.0-transmittance,sunlight,1.0-transmittance-sunlight);
        if (inspecting(F_RayMarching)) s.rgb=vec3(cloudSteps/96.0,samples/96.0,(cloudOpacity+1.0-transmittance)*0.5);
    }
    else if (debug) s.rgb=vec3(0);
    imageStore(fogColor,p,vec4(max(s.rgb,vec3(0)),s.a));
}
