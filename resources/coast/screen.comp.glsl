#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "reflection.glsl"
layout(local_size_x=8,local_size_y=8) in;

float integrate(float n,float h)
{
    return 0.25*(cos(n)+2.0*h*sin(n)-cos(2.0*h-n));
}

void indirectLight(ivec2 p,vec2 uv,vec3 x,vec3 normal,vec3 v,float dist,out float ao,out vec3 gi)
{
    int mode = int(scene.lighting.x);
    float radius = clamp(0.08*dist,0.55,3.0);
    float pixels = clamp(radius*scene.size.y/dist,2.0,84.0);
    float phase = hash(vec2(p)+mod((scene.options.x==0.0 ? 0.0 : scene.jitter.z),8.0))*PI;
    vec3 incoming=vec3(0);
    float obscured=0.0,vis=0.0;
    for (int i=0;i<4;i++)
    {
        float a = phase+float(i)*(PI/4.0);
        vec2 axis = vec2(cos(a),sin(a));
        vec3 t = normalize(worldAt(uv+axis/scene.size.xy,readZ(uv))-x);
        vec3 plane = normalize(cross(v,t));
        vec3 tangent = cross(plane,v);
        vec3 projected = normal-plane*dot(normal,plane);
        float angle = atan(dot(projected,tangent),max(0.0001,dot(projected,v)));
        vec2 horizon = vec2(-1);
        for (int side=0;side<2;side++)
        {
            float maxElevation = 0.0;
            for (int j=0;j<5;j++)
            {
                float stepSize = (float(j)+0.5+0.35*phase/PI)*0.2;
                vec2 offset = axis*(side==0?-1.0:1.0)*(1.0+stepSize*stepSize*pixels);
                ivec2 q = clamp(p+ivec2(round(offset)),ivec2(0),ivec2(scene.size.xy)-1);
                float d = texelFetch(depthMap,q,0).r;
                if (d==1.0) continue;
                vec3 delta = worldAt((vec2(q)+0.5)/scene.size.xy,d)-x;
                float r = length(delta);
                if (r<0.001 || r>radius) continue;
                vec3 direction = delta/r;
                float attenuation = 1.0-(r*r)/(radius*radius);
                float cosN = max(0.0,dot(direction,normal)-0.045);
                if (mode==1) obscured += (cosN>0.03 ? attenuation : 0.0)/40.0;
                if (mode==2) maxElevation=max(maxElevation,cosN*attenuation);
                if (mode==3) horizon[side]=max(horizon[side],mix(-1.0,dot(v,direction),attenuation));
                if (scene.lighting.z>0.0)
                {
                    float emit = max(0.0,-dot(texelFetch(normalMap,q,0).xyz,direction));
                    incoming += min(vec3(5),imageLoad(directColor,q).rgb)*emit*cosN*attenuation;
                }
            }
            if (mode==2) obscured+=maxElevation/8.0;
        }
        if (mode==3)
        {
            vec2 h = acos(clamp(horizon,-1.0,1.0))*vec2(-1,1);
            h = clamp(h,angle-PI*0.5,angle+PI*0.5);
            vis += length(projected)*(integrate(angle,h.x)+integrate(angle,h.y))*0.25;
        }
    }
    gi = incoming*(3.8/40.0);
    ao = mode==3 ? clamp(vis,0.08,1.0) : max(0.08,1.0-obscured);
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
        vec3 ray = normalize(x-scene.eyeTime.xyz);
        vec3 n = normalize(texelFetch(normalMap,p,0).xyz);
        vec4 base = texelFetch(colorMap,p,0);
        vec3 gi = vec3(0), reflection = vec3(0);
        float ao = 1.0;
        if ((scene.lighting.x>0.0 || scene.lighting.z>0.0) && s.a < 185.0)
            indirectLight(p,uv,x,n,-ray,s.a,ao,gi);
        if (scene.lighting.x==4.0) ao=imageLoad(fogColor,p).g;
        if ((int(scene.lighting.w)&4)!=0) gi+=imageLoad(waterColor,p).rgb;
        s.rgb = s.rgb*mix(0.28,1.0,ao)+gi*base.rgb;
        if ((int(scene.lighting.w)&1)!=0 && base.a<0.62 && x.y>=scene.sea.x)
        {
            ivec2 hit;
            vec3 direction = reflect(ray,n);
            if (march(x+n*0.036,direction,0.21,hit))
            {
                reflection = imageLoad(directColor,hit).rgb;
                float f = 0.04+0.92*pow(1.0-saturate(dot(n,-ray)),5.0);
                s.rgb += (reflection-min(skyLookup(direction),s.rgb))*f*(1.0-base.a);
            }
        }
        if (debug==8) s.rgb=vec3(ao);
        if (debug==9) s.rgb=gi;
        if (debug==10) s.rgb=reflection;
    }
    imageStore(surfaceColor,p,s);
}
