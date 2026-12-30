Shader "Toy3D/CoastObject"
{
    Pass "Deferred"
    {
        #pragma multi_compile _ SHADOW FORWARD

        Vertex
        {
            #include "coast/common.glsl"
            layout(location = 0) in vec3 position;
            layout(location = 1) in vec3 normal;
            layout(location = 2) in vec2 uv;
            layout(location = 3) in vec4 column0;
            layout(location = 4) in vec4 column1;
            layout(location = 5) in vec4 column2;
            layout(location = 6) in vec4 column3;
            layout(location = 7) in vec4 tint;
            layout(location = 8) in vec2 tiling;
            layout(location = 0) out vec3 point;
            layout(location = 1) out vec3 direction;
            layout(location = 2) out vec2 texcoord;
            layout(location = 3) out vec4 color;

            void main()
            {
                mat4 model = mat4(column0,column1,column2,column3);
                point = (model*vec4(position,1)).xyz-scene.origin.xyz;
                direction = normalize(transpose(inverse(mat3(model)))*normal);
                texcoord = uv*tiling;
                color = tint;
            #ifdef SHADOW
                gl_Position = scene.lightVP[cmd.value.y]*vec4(point,1);
            #else
                gl_Position = scene.vp*vec4(point,1);
            #endif
            }
        }

        Fragment
        {
            #include "coast/common.glsl"
        #ifdef FORWARD
            #include "coast/material.glsl"
        #endif
            layout(location = 0) in vec3 point;
            layout(location = 1) in vec3 direction;
            layout(location = 2) in vec2 texcoord;
            layout(location = 3) in vec4 color;
            layout(set = 1, binding = 0) uniform sampler2D albedo;
        #ifndef SHADOW
            layout(location = 0) out vec4 base;
            layout(location = 1) out vec4 orientation;
            layout(location = 2) out vec2 motion;
        #endif
            void main()
            {
                vec4 sampleColor = color * texture(albedo,texcoord);
                if (sampleColor.a < 0.5) discard;
            #ifndef SHADOW
                base = vec4(sampleColor.rgb,0.55);
                orientation = vec4(normalize(direction),0);
            #ifdef FORWARD
                base.rgb = forwardLight(point,base,orientation);
            #endif
                motion = velocity(point,gl_FragCoord.xy/scene.size.xy);
            #endif
            }
        }
    }
}
