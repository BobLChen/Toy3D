#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#define COAST_DEFERRED_LIGHTING
#include "material.glsl"
#include "visibility.glsl"
layout(local_size_x=8,local_size_y=8) in;
float sunVisibility(ivec2 p, vec3 x, vec3 normal)
{
    float center=imageLoad(fogColor,p).r;
    if (scene.raySettings.w==0.0) return center;
    float sum=4.0*center, total=4.0;
    float tolerance=max(0.006,0.0015*viewDistance(x));
    for (int j=-1;j<=1;++j)
    for (int i=-1;i<=1;++i)
    {
        ivec2 q=p+ivec2(i,j);
        if ((i==0 && j==0) || any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,ivec2(scene.size.xy)))) continue;
        if (dot(normal,texelFetch(normalMap,q,0).xyz)<0.97) continue;
        vec3 point=worldAt((vec2(q)+0.5)/scene.size.xy,texelFetch(depthMap,q,0).r);
        if (abs(dot(normal,point-x))>tolerance) continue;
        float w=(i==0 || j==0) ? 2.0 : 1.0;
        sum+=w*imageLoad(fogColor,q).r;
        total+=w;
    }
    return sum/total;
}

// Project the first two density octaves of the moving cloud deck along the sun.
float cloudTransmission(vec3 world,vec3 light)
{
    if (scene.precipitation.w<=0.0 || scene.sky.x<=0.0 || light.y<=0.03) return 1.0;
    vec2 at=world.xz+light.xz*((805.0-world.y)/light.y)-scene.wind.xy*scene.eyeTime.w*2.0;
    vec3 pos=vec3(at.x*0.00158,805.0*0.00232,at.y*0.00158);
    float density=0.0;
    for (int i=0;i<2;i++)
    {
        vec2 p=pos.xz+vec2(19.37,41.73)*floor(pos.y);
        float v=mix(noise2(p),noise2(p+vec2(19.37,41.73)),smoothstep(0.0,1.0,fract(pos.y)));
        density+=v*(i==0 ? 0.51 : 0.25);
        pos*=2.17;
    }
    float limit=0.74-scene.sky.x*0.73-min(1.0,scene.sky.w)*0.19;
    return 1.0-scene.precipitation.w*smoothstep(limit-0.08,limit+0.14,density);
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec2 uv = (vec2(p)+0.5)/scene.size.xy;
    vec3 ray = rayAt(uv);
    float z = texelFetch(depthMap,p,0).r;
    int view = int(scene.counts.y);
    vec3 light = scene.sun.y<0.0 ? -scene.sun.xyz : scene.sun.xyz;
    vec3 result;
    float dist = 6000.0;
    if (z==1.0)
    {
        float mu = dot(ray,light);
        result = skyLookup(ray);
        float disc = smoothstep(0.999905,0.999932,mu);
        result += keyLight() * (disc*12.0 + 0.42*pow(max(0.0,mu),1300.0));
        if (scene.sun.y<0.0)
        {
            vec2 star = ray.xz * 1050.0;
            result += smoothstep(0.9991,1.0,hash(floor(star))) * (1.0-smoothstep(0.0,0.36,length(fract(star)-0.5)));
        }
        if (view!=0) result = vec3(0);
    }
    else
    {
        vec3 x = worldAt(uv,z);
        dist = viewDistance(x);
        vec4 a = texelFetch(colorMap,p,0);
        vec4 n = texelFetch(normalMap,p,0);
        vec3 normal = normalize(n.xyz);
        // Forward materials already include their direct shadow term.
        bool needsShadow = enabled(F_Deferred) || view==7 || view==13;
        int layer = needsShadow ? cascade(x) : -1;
        float trace = scene.lighting.y==3.0 ? 1.0-smoothstep(70.0,84.0,dist) : 0.0;
        float shadow = trace==1.0 ? 0.0 : sampleShadow(x,normal,light,layer,vec2(p));
        if (trace>0.0) shadow = mix(shadow,sunVisibility(p,x,normal),trace);
        shadow*=cloudTransmission(x+scene.origin.xyz,light);
        result = enabled(F_Deferred) ? shade(x,a,n,light,ray,shadow) : a.rgb;
        if (view==1 || view==11 || inspecting(F_Dissolve)) result = a.rgb;
        if (view==2) result = normal*0.5+0.5;
        if (view==3) result = vec3(a.a);
        if (view==4) result = vec3(1.0-exp(-dist/65.0));
        if (view==5) result = vec3(0.5+texelFetch(motionMap,p,0).xy*25.0,0.5);

        if (view==7)
        {
            result = vec3(0.2);
            if (layer>=0)
            {
                vec3 colors[4]=vec3[4](vec3(1,0,0),vec3(0,1,0),vec3(0,0,1),vec3(0.2));
                result=mix(colors[layer],colors[layer+1],cascadeFade(x,layer));
            }
            result *= 0.23+0.74*shadow;
        }
        if (view==13)
        {
            result = vec3(shadow);
            if (inspecting(F_PBR)) result = n.a<0.0 ? a.rgb : brdf(normal,light,-ray,a.rgb,a.a,n.a);
            if (inspecting(F_IBL)) result = ambient(normal,-ray,a,n.a);
            if (inspecting(F_RayTracing))
            {
                result=vec3(0);
                if ((scene.diagnostic.z&4u)!=0u)
                {
                    vec2 visibility=imageLoad(fogColor,p).rg;
                    result=vec3(1.0-visibility,dot(imageLoad(waterColor,p).rgb,LUMA));
                }
            }
        }
    }
    if (view==6 || inspecting(F_HiZ))
    {
        float block = enabled(F_HiZ) ? pyramid.z[addressOf(scene.diagnostic.y,uv)] : z;
        result = vec3(orthographic() ? sqrt(block) : pow(block,550.0));
    }
    if (inspecting(F_RenderGraph)) result = graphView(uv);
    if (inspecting(F_GPUDriven)) result = commandView(uv);
    if (inspecting(F_FrustumCulling) || inspecting(F_OcclusionCulling)) result = visibilityMap(uv);
    if (inspecting(F_Deferred))
    {
        // Albedo / normal / roughness and metallic / motion and depth.
        vec2 q = fract(uv*2.0);
        vec4 a = textureLod(colorMap,q,0);
        vec4 n = textureLod(normalMap,q,0);
        vec2 v = textureLod(motionMap,q,0).xy;
        result = uv.y < 0.5 ? (uv.x < 0.5 ? a.rgb : n.xyz*0.5+0.5) :
            (uv.x < 0.5 ? vec3(a.a,n.a,0) : vec3(v*15.0+0.5,orthographic() ? sqrt(readZ(q)) : pow(readZ(q),550.0)));
    }
    imageStore(directColor,p,vec4(clamp(result,vec3(0),vec3(60000)),dist));
}
