#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_BAKE
#define IMPOSTOR_BAKE
#include "common.glsl"
#include "geometry.glsl"
layout(local_size_x=8,local_size_y=8) in;

// Eight orthographic views of the actual 112-triangle pine. Each 8x8 tile reuses projected vertices.
shared vec4 projected[336];
shared vec4 shading[336];

void main()
{
    uvec2 pixel=gl_GlobalInvocationID.xy;
    uint frame=pixel.y/96u;
    float angle=float(frame)*(PI/4.0);
    vec3 front=vec3(sin(angle),0,cos(angle)), right=vec3(front.z,0,-front.x);
    Item tree=Item(vec4(0,0,0,1.25),vec4(1,0,0.5,2),vec4(0.049,0.118,0.057,0.5));
    for (uint i=gl_LocalInvocationIndex;i<336u;i+=64u)
    {
        VertexData v=geometry(tree,2u,i);
        vec3 p=v.positionKind.xyz;
        projected[i]=vec4(dot(p,right),p.y,dot(p,front),v.aux.y);
        shading[i]=vec4(dot(v.normalBlend.xyz,right),v.normalBlend.y,v.tint.g/0.118,v.aux.x);
    }
    barrier();
    vec2 samplePos=((vec2(pixel.x,pixel.y%96u)+0.5)/vec2(48,96)-0.5)*vec2(0.64,1.1)-vec2(0,0.03);
    float best=-2.0;
    vec4 value=vec4(0);
    for (int i=0;i<336;i+=3)
    {
        vec2 a=projected[i].xy;
        vec2 v=projected[i+1].xy-a, w=projected[i+2].xy-a, r=samplePos-a;
        float det=v.x*w.y-v.y*w.x;
        if (abs(det)<1e-8) continue;
        vec2 st=vec2(r.x*w.y-r.y*w.x,v.x*r.y-v.y*r.x)/det;
        vec3 uvw=vec3(1.0-st.x-st.y,st);
        if (any(lessThan(uvw,vec3(0)))) continue;
        vec4 at=projected[i]*uvw.x+projected[i+1]*uvw.y+projected[i+2]*uvw.z;
        if (at.z<=best) continue;
        vec4 attr=shading[i]*uvw.x+shading[i+1]*uvw.y+shading[i+2]*uvw.z;
        bool trunk=i<48;
        if (!trunk && at.w<0.02+0.22*noise2(vec2(attr.w*11,at.w*22))+0.17*hash(vec2(pixel))) continue;
        best=at.z;
        value=vec4(attr.xy,trunk ? -1.0 : attr.z,1);
    }
    pages.texels[TREE_BASE+pixel.y*48u+pixel.x]=value;
}
