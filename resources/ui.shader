Shader "Toy3D/UI"
{
    Pass "Composite"
    {
        #pragma multi_compile _ UI_DEPTH

        Vertex
        {
            layout(push_constant, std430) uniform Panel { mat4 transform; } panel;
            layout(location = 0) out vec2 uv;
            #ifdef UI_DEPTH
            layout(location = 1) out vec4 clip;
            #endif

            void main()
            {
                const vec2 corners[6] = vec2[6](vec2(0,0), vec2(1,0), vec2(0,1),
                                                vec2(0,1), vec2(1,0), vec2(1,1));
                uv = corners[gl_VertexIndex];
                gl_Position = panel.transform * vec4(uv, 0, 1);
                #ifdef UI_DEPTH
                clip = gl_Position;
                #endif
            }
        }

        Fragment
        {
            layout(location = 0) in vec2 uv;
            layout(set = 0, binding = 0) uniform sampler2D canvas;
            #ifdef UI_DEPTH
            layout(location = 1) in vec4 clip;
            layout(set = 1, binding = 0) uniform sampler2D sceneDepth;
            #endif
            layout(location = 0) out vec4 color;

            void main()
            {
                #ifdef UI_DEPTH
                vec2 screen = clip.xy / clip.w * 0.5 + 0.5;
                if (gl_FragCoord.z > textureLod(sceneDepth, screen, 0).r) discard;
                #endif
                vec4 texel = texture(canvas, uv);
                vec3 rgb = texel.rgb / max(texel.a, 1.0 / 255.0);
                vec3 linear = mix(rgb / 12.92, pow((rgb + 0.055) / 1.055, vec3(2.4)), greaterThan(rgb, vec3(0.04045)));
                color = vec4(linear * texel.a, texel.a);
            }
        }
    }
}
