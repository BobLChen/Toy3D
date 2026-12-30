#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
layout(local_size_x=8,local_size_y=8) in;

float integrate(float n,float h)
{
    return 0.25*(cos(n)+2.0*h*sin(n)-cos(2.0*h-n));
}

// Reject a connection that would pass behind a visible foreground surface.
float connectSurfaces(vec3 from,vec3 to)
{
    for (int i=1;i<4;i++)
    {
        vec3 at=mix(from,to,float(i)*0.25);
        vec2 uv=project(at);
        float z=readZ(uv);
        if (z<1.0 && viewDistance(worldAt(uv,z))+0.055<viewDistance(at)) return 0.0;
    }
    vec2 uv=abs(project(to)*2.0-1.0);
    return 1.0-smoothstep(0.9,1.0,max(uv.x,uv.y));
}

void indirectLight(ivec2 p,vec2 uv,vec3 x,vec3 normal,vec3 v,bool gather,out float ao,out vec3 gi)
{
    int mode = int(scene.lighting.x);
    float radius = scene.lightParameters.x;
    float depth=readZ(uv);
    float span = length(worldAt(uv+vec2(0,1.0/scene.size.y),depth)-x);
    float pixels = clamp(radius/max(span,1e-5),2.0,128.0);
    float phase = hash(vec2(p)+mod((scene.options.x==0.0 ? 0.0 : scene.jitter.z),8.0))*PI;
    vec3 incoming=vec3(0);
    float obscured=0.0,vis=0.0,full=0.0;
    for (int i=0;i<4;i++)
    {
        float a = phase+float(i)*(PI/4.0);
        vec2 axis = vec2(cos(a),sin(a));
        vec3 t = normalize(worldAt(uv+axis/scene.size.xy,depth)-x);
        vec3 plane = normalize(cross(v,t));
        vec3 tangent = cross(plane,v);
        vec3 projected = normal-plane*dot(normal,plane);
        float angle = atan(dot(projected,tangent),max(0.0001,dot(projected,v)));
        vec2 horizon = vec2(-1);
        for (int side=0;side<2;side++)
        {
            float baseElevation = (side==0?1.0:-1.0)*angle;
            float maxElevation = baseElevation;
            // Interleave two extra GTAO taps around each of the five indirect-light samples.
            int subdivisions=mode==3 ? 3 : 1;
            ivec2 previous=ivec2(-1);
            for (int j=0;j<5*subdivisions;j++)
            {
                float stepSize = ((float(j)+0.5)/float(subdivisions)+0.35*phase/PI)*0.2;
                vec2 offset = axis*(side==0?-1.0:1.0)*(1.0+stepSize*stepSize*pixels);
                ivec2 q = p+ivec2(round(offset));
                if (any(lessThan(q,ivec2(0))) || any(greaterThanEqual(q,ivec2(scene.size.xy)))) continue;
                // A repeated horizon tap cannot change the maximum. Keep the five radiance weights.
                bool bounce=gather && (mode!=3 || j%3==1);
                if (mode==3 && !bounce && all(equal(q,previous))) continue;
                previous=q;
                float d = texelFetch(depthMap,q,0).r;
                if (d==1.0) continue;
                vec3 delta = worldAt((vec2(q)+0.5)/scene.size.xy,d)-x;
                float r2 = dot(delta,delta);
                if (r2<0.000001 || r2>radius*radius) continue;
                float r=sqrt(r2);
                vec3 direction = delta/r;
                float attenuation = 1.0-(r*r)/(radius*radius);
                float cosN = max(0.0,dot(direction,normal)-0.045);
                if (mode==1) obscured += (cosN>0.03 ? attenuation : 0.0)/40.0;
                if (mode==2)
                {
                    float elevation=asin(clamp(dot(v,direction),-1.0,1.0))-0.035;
                    if (elevation>maxElevation)
                    {
                        float rise=sin(elevation)-sin(maxElevation);
                        obscured+=rise*attenuation/8.0;
                        maxElevation=elevation;
                    }
                }
                if (mode==3)
                {
                    // sin(asin(d)-bias) without two transcendental operations per horizon sample.
                    float dV=clamp(dot(v,direction),-1.0,1.0);
                    float sine=dV*cos(0.035)-sqrt(max(0.0,1.0-dV*dV))*sin(0.035);
                    // Fade only near the radius. Applying the full falloff to the projected horizon
                    // squares the attenuation when the visible arc is integrated.
                    float horizonWeight=1.0-smoothstep(0.8*radius,radius,r);
                    horizon[side]=max(horizon[side],mix(sin(baseElevation),sine,horizonWeight));
                }
                if (bounce)
                {
                    float emit = max(0.0,-dot(texelFetch(normalMap,q,0).xyz,direction));
                    if (cosN*emit>0.002)
                        incoming += min(vec3(5),imageLoad(directColor,q).rgb)*emit*cosN*attenuation*
                            connectSurfaces(x,x+delta);
                }
            }
        }
        if (mode==3)
        {
            vec2 h = acos(clamp(horizon,-1.0,1.0))*vec2(-1,1);
            h = clamp(h,angle-PI*0.5,angle+PI*0.5);
            vis += length(projected)*(integrate(angle,h.x)+integrate(angle,h.y));
            full += length(projected)*(integrate(angle,angle-PI*0.5)+integrate(angle,angle+PI*0.5));
        }
    }
    gi = incoming*(3.8/40.0);
    ao = mode==3 ? clamp(vis/max(full,1e-5),0.08,1.0) : max(0.08,1.0-obscured);
}

void main()
{
    ivec2 p=ivec2(gl_GlobalInvocationID.xy);
    if (any(greaterThanEqual(p,ivec2(scene.size.xy)))) return;
    int debug=int(scene.counts.y);
    if (debug!=0 && (debug<8 || debug>10)) return;
    float depth=texelFetch(depthMap,p,0).r;
    if (depth==1.0) return;
    vec2 uv=(vec2(p)+0.5)/scene.size.xy;
    float dist=imageLoad(directColor,p).a;
    vec3 gi=vec3(0);
    float ao=1.0;
    bool trace=(int(scene.lighting.w)&4)!=0;
    bool useTrace=trace && !inspecting(F_SSGI);
    bool screenGI=scene.lighting.z>0.0 && !inspecting(F_GI) && (!useTrace || dist>90.0);
    if (dist<185.0 && ((scene.lighting.x>0.0 && scene.lighting.x<4.0) || screenGI))
    {
        vec3 x=worldAt(uv,depth);
        vec3 n=normalize(texelFetch(normalMap,p,0).xyz);
        indirectLight(p,uv,x,n,-viewRay(x),screenGI,ao,gi);
        if (!screenGI) gi=vec3(0);
        float fade=smoothstep(145.0,185.0,dist);
        ao=mix(ao,1.0,fade);
        gi*=1.0-fade;
    }
    if (scene.lighting.x==4.0) ao=imageLoad(fogColor,p).g;
    if (useTrace)
    {
        // Avoid counting the same light twice where both estimates cover the same path.
        gi=gi*smoothstep(90.0,110.0,dist)+imageLoad(waterColor,p).rgb;
    }
    imageStore(fogColor,p,vec4(gi,ao));
}
