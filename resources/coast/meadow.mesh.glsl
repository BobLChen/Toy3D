#version 460
#extension GL_EXT_mesh_shader : require
#extension GL_GOOGLE_include_directive : require
#include "common.glsl"
#include "geometry.glsl"

layout(local_size_x = 8) in;
layout(triangles, max_vertices = 24, max_primitives = 8) out;
layout(location = 0) out vec4 positionKind[];
layout(location = 1) out vec4 normalBlend[];
layout(location = 2) out vec4 tint[];
layout(location = 3) out vec4 aux[];

void main()
{
    SetMeshOutputsEXT(24,8);
    uint blade = gl_LocalInvocationIndex;
    Item item = objects.values[draws.values[256u + cmd.value.z * 65536u + gl_WorkGroupID.x]];
    for (uint k = 0u; k < 3u; k++)
    {
        uint i = blade * 3u + k;
        VertexData v = grass(item, i);
        gl_MeshVerticesEXT[i].gl_Position = scene.vp * vec4(v.positionKind.xyz,1);
        positionKind[i] = v.positionKind;
        normalBlend[i] = v.normalBlend;
        tint[i] = v.tint;
        aux[i] = v.aux;
    }
    gl_PrimitiveTriangleIndicesEXT[blade] = blade * 3u + uvec3(0,1,2);
}
