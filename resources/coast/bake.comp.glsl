#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_BAKE
#include "common.glsl"
layout(local_size_x=64) in;

// Compose grass and a worn approach path into newly resident material pages only.
// Adjacent pages evaluate their shared border at identical world coordinates.
void main()
{
    vec4 page=pages.texels[DIRTY_PAGES+gl_WorkGroupID.x];
    uint base=uint(page.x)*PAGE_TEXELS;
    float size=16.0*exp2(page.w);
    for (uint i=gl_LocalInvocationIndex;i<PAGE_TEXELS;i+=64u)
    {
        vec2 xz=(page.yz+vec2(i%33u,i/33u)/32.0)*size;
        vec4 height=pages.texels[base+i];
        vec3 grass=mix(vec3(0.055,0.124,0.026),vec3(0.41,0.326,0.069),fbm(xz*0.42));
        float distanceToPath=abs(xz.x+12.25-1.96*sin((xz.y+17.0)*0.49));
        float path=1.0-smoothstep(0.25,1.1,distanceToPath+noise2(xz*2.0)*0.52);
        path*=smoothstep(-18.0,-16.0,xz.y)*(1.0-smoothstep(-11.0,-9.0,xz.y))*height.a;
        vec3 earth=vec3(0.45,0.31,0.163)*mix(0.6,1.25,noise2(xz*1.7));
        pages.texels[ATLAS_TEXELS+base+i]=vec4(mix(grass,earth,path),path);
    }
}
