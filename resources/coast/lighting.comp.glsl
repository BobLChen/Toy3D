#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "material.glsl"
#include "visibility.glsl"
layout(local_size_x=8,local_size_y=8) in;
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
        dist = length(x-scene.eyeTime.xyz);
        vec4 a = texelFetch(colorMap,p,0);
        vec4 n = texelFetch(normalMap,p,0);
        vec3 normal = normalize(n.xyz);
        int layer = cascade(x);
        float shadow = scene.lighting.y==3.0 && dist<84.0 ?
            imageLoad(fogColor,p).r : sampleShadow(x,normal,light,layer,vec2(p));
        result = enabled(F_Deferred) ? shade(x,a,n,light,ray,shadow) : a.rgb;
        if (view==1 || view==11) result = a.rgb;
        if (view==2) result = normal*0.5+0.5;
        if (view==3) result = vec3(a.a);
        if (view==4) result = vec3(1.0-exp(-dist/65.0));
        if (view==5) result = vec3(0.5+texelFetch(motionMap,p,0).xy*25.0,0.5);

        if (view==7) result = (layer<0 ? vec3(0.2) : vec3(layer==0,layer==1,layer==2))*(0.23+0.74*shadow);
    }
    if (view==6 || inspecting(F_HiZ))
    {
        float block = enabled(F_HiZ) ? pyramid.z[addressOf(scene.diagnostic.y,uv)] : z;
        result = vec3(pow(block,550.0));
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
            (uv.x < 0.5 ? vec3(a.a,n.a,0) : vec3(v*15.0+0.5,pow(readZ(q),550.0)));
    }
    imageStore(directColor,p,vec4(result,dist));
}
