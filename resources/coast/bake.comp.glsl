#version 460
#extension GL_GOOGLE_include_directive : require
#define COAST_BAKE
#include "common.glsl"
#include "terrainMaterial.glsl"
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
        pages.texels[ATLAS_TEXELS+base+i]=groundCover(xz,height.a);
    }
}
