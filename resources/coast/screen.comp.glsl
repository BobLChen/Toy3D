#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "reflection.glsl"
layout(local_size_x=8,local_size_y=8) in;

vec4 indirectAt(ivec2 p, vec3 normal, float distance)
{
    bool diffuse=scene.lighting.z>0.0 || (int(scene.lighting.w)&4)!=0;
    if (!diffuse && scene.lighting.x==0.0) return vec4(0,0,0,1);
    if (scene.raySettings.w==0.0) return imageLoad(fogColor,p);
    int radius=diffuse ? 2 : 1;
    float falloff=diffuse ? 0.38 : 1.0;
    vec4 sum=vec4(0);
    float total=0.0;
    for (int y=-radius;y<=radius;y++)
    for (int x=-radius;x<=radius;x++)
    {
        ivec2 q=clamp(p+ivec2(x,y),ivec2(0),ivec2(scene.size.xy)-1);
        if (texelFetch(depthMap,q,0).r==1.0) continue;
        float dz=abs(imageLoad(directColor,q).a-distance);
        float cosine=saturate(dot(texelFetch(normalMap,q,0).xyz,normal));
        float weight=exp2(-falloff*float(x*x+y*y)-dz/max(0.03,0.012*distance))*pow(cosine,20.0);
        sum+=imageLoad(fogColor,q)*weight;
        total+=weight;
    }
    return total>0.0001 ? sum/total : imageLoad(fogColor,p);
}

void main()
{
    ivec2 p = ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    vec4 s = imageLoad(directColor,p);
    vec2 uv = (vec2(p)+0.5)/scene.size.xy;
    float depth = texelFetch(depthMap,p,0).r;
    int debug = int(scene.counts.y);
    if (depth<1.0 && (debug==0 || (debug>=8 && debug<=10)))
    {
        vec3 x = worldAt(uv,depth);
        vec3 ray = viewRay(x);
        vec3 n = normalize(texelFetch(normalMap,p,0).xyz);
        vec4 base = texelFetch(colorMap,p,0);
        vec4 incoming=indirectAt(p,n,s.a);
        vec3 gi=incoming.rgb,reflection=vec3(0);
        float ao=scene.lighting.x==0.0 ? 1.0 : incoming.a;
        float metal=texelFetch(normalMap,p,0).a;
        if (metal>=0.0) s.rgb=s.rgb*mix(0.28,1.0,ao)+gi*min(base.rgb,vec3(1))*(1.0-metal);
        if ((int(scene.lighting.w)&1)!=0 && base.a<0.68 && metal>=0.0 && x.y>=scene.sea.x)
        {
            ivec2 hit;
            vec3 direction = reflect(ray,n);
            if (march(x+n*0.036,direction,scene.raySettings.z,hit))
            {
                float confidence=hitConfidence(hit)*(1.0-smoothstep(0.25,0.68,base.a));
                vec3 reflected = imageLoad(directColor,hit).rgb;
                reflection=reflected*confidence;
                vec3 f0=mix(vec3(0.04),min(base.rgb,vec3(1)),metal);
                vec3 f=f0+(1.0-f0)*pow(1.0-saturate(dot(n,-ray)),5.0);
                vec3 env=(int(scene.lighting.w)&2)!=0 ? skyLookup(direction) : vec3(0);
                s.rgb=max(vec3(0),s.rgb+(reflected-env)*f*confidence);
            }
        }
        if (debug==8) s.rgb=vec3(ao);
        if (debug==9) s.rgb=inspecting(F_SSGI) ? log2(1.0+gi*32.0) : gi;
        if (debug==10) s.rgb=reflection;
    }
    imageStore(surfaceColor,p,s);
}
