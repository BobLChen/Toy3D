Shader "Toy3D/Coast"
{
    Pass "Headland"
    {
        #pragma multi_compile _ SHADOW OUTPUT FORWARD
        Vertex
        {
        #ifdef OUTPUT
            void main()
            {
                vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
                gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
            }
        #else
            #define COAST_GRAPHICS
            #include "coast/common.glsl"
            #include "coast/geometry.glsl"
            layout(location = 0) out vec4 positionKind;
            layout(location = 1) out vec4 normalBlend;
            layout(location = 2) out vec4 tint;
            layout(location = 3) out vec4 aux;

            void main()
            {
                uint index = draws.values[256u + cmd.value.z * 65536u + cmd.value.w + uint(gl_InstanceIndex)];
            #ifdef SHADOW
                if ((index & (1u << (16u + cmd.value.y))) != 0u)
                {
                    positionKind = normalBlend = tint = aux = vec4(0);
                    gl_Position = vec4(2,2,2,1);
                    return;
                }
                index &= 65535u;
            #endif
                Item item = objects.values[index];
                VertexData v = geometry(item, cmd.value.x, uint(gl_VertexIndex));
                positionKind = v.positionKind;
                normalBlend = v.normalBlend;
                tint = v.tint;
                aux = v.aux;
            #ifdef SHADOW
                gl_Position = scene.lightVP[cmd.value.y] * vec4(v.positionKind.xyz,1);
            #else
                gl_Position = scene.vp * vec4(v.positionKind.xyz,1);
            #endif
            }
        #endif
        }
        Fragment
        {
            #define COAST_GRAPHICS
            #include "coast/common.glsl"
        #ifdef OUTPUT
            layout(location = 0) out vec4 outputColor;
            #include "coast/post.glsl"
        #else
            layout(location = 0) in vec4 positionKind;
            layout(location = 1) in vec4 normalBlend;
            layout(location = 2) in vec4 tint;
            layout(location = 3) in vec4 aux;
        #ifndef SHADOW
            layout(location = 0) out vec4 albedoRoughness;
            layout(location = 1) out vec4 normalMetal;
            layout(location = 2) out vec2 motion;
        #endif
        #ifdef FORWARD
            #include "coast/material.glsl"
        #endif
            #include "coast/surface.glsl"
        #endif
        }
    }
}
