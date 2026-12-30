#version 460
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "geometry.glsl"
#include "bins.glsl"
layout(local_size_x=64) in;
layout(binding=23,std430) writeonly buffer Points { vec4 vertices[]; } points;

void main()
{
    for (uint id=gl_WorkGroupID.x;id<uint(scene.counts.x);id+=gl_NumWorkGroups.x)
    {
        uint start=draws.values[TILE_BASE+id];
        if (start==0xffffffffu) continue;
        Item item=objects.values[id];
        uint kind=uint(item.shape.w);
        uint count=kind==0u ? 6144u : (kind==1u ? 192u : (kind==2u ? 336u : cmd.value.x));
        for (uint i=gl_LocalInvocationIndex;i<count;i+=64u)
        {
            VertexData v=geometry(item,kind,i);
            vec3 color=kind==0u ? mix(vec3(0.17,0.14,0.11),vec3(0.14,0.19,0.04),v.normalBlend.w) : v.tint.rgb;
            uint rgb=packUnorm4x8(vec4(color,0));
            // Each triangle stores tint in vertex 0 and the dissolve selector in vertex 1.
            float attributeValue=i%3u==1u ? (kind==5u ? -1.0 : 0.0) : float(rgb);
            points.vertices[start+i]=vec4(v.positionKind.xyz,attributeValue);
        }
    }
}
