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
        #ifndef SHADOW
            layout(location = 9) in vec2 material;
            layout(location = 10) in vec3 emission;
            layout(location = 11) in vec4 previous0;
            layout(location = 12) in vec4 previous1;
            layout(location = 13) in vec4 previous2;
            layout(location = 14) in vec4 previous3;
            layout(location = 6) out vec3 oldPoint;
            layout(location = 4) flat out vec2 surface;
            layout(location = 5) flat out vec3 radiance;
        #endif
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
                mat4 oldModel = mat4(previous0,previous1,previous2,previous3);
                oldPoint = (oldModel*vec4(position,1)).xyz-scene.origin.xyz;
                surface = material;
                radiance = emission;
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
            layout(location = 6) in vec3 oldPoint;
            layout(location = 4) flat in vec2 surface;
            layout(location = 5) flat in vec3 radiance;
            layout(location = 0) out vec4 base;
            layout(location = 1) out vec4 orientation;
            layout(location = 2) out vec2 motion;
        #endif
            void main()
            {
                vec4 sampleColor = color * texture(albedo,texcoord);
                if (sampleColor.a < 0.5) discard;
            #ifndef SHADOW
                base = vec4(clamp(sampleColor.rgb,0.0,1.0),saturate(surface.x));
                orientation = vec4(normalize(direction),saturate(surface.y));
                if (any(greaterThan(radiance,vec3(0))))
                {
                    base.rgb = clamp(radiance*sampleColor.rgb,0.0,60000.0);
                    orientation.w = -1.0;
                }
            #ifdef FORWARD
                base.rgb = forwardLight(point,base,orientation);
            #endif
                motion = velocity(scene.jitter.w>0.0 ? point : oldPoint,gl_FragCoord.xy/scene.size.xy);
            #endif
            }
        }
    }
}
