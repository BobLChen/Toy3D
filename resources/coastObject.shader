Shader "Toy3D/CoastObject"
{
    Pass "Deferred"
    {
        #pragma multi_compile _ SHADOW FORWARD TRANSPARENT

        Vertex
        {
            #define COAST_GRAPHICS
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
            layout(location = 15) in float amount;
            layout(location = 7) flat out float dissolve;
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
                model[3].xyz-=scene.origin.xyz;
                point = (model*vec4(position,1)).xyz;
                direction = normalize(transpose(inverse(mat3(model)))*normal);
                texcoord = uv*tiling;
                color = tint;
                dissolve = amount;
            #ifdef SHADOW
                gl_Position = scene.lightVP[cmd.value.y]*vec4(point,1);
            #else
                mat4 oldModel = mat4(previous0,previous1,previous2,previous3);
                oldModel[3].xyz-=scene.origin.xyz;
                oldPoint = (oldModel*vec4(position,1)).xyz;
                surface = material;
                radiance = emission;
                gl_Position = scene.vp*vec4(point,1);
            #endif
            }
        }

        Fragment
        {
            #define COAST_GRAPHICS
            #include "coast/common.glsl"
        #if defined(FORWARD) || defined(TRANSPARENT)
            #include "coast/material.glsl"
        #endif
            layout(location = 0) in vec3 point;
            layout(location = 1) in vec3 direction;
            layout(location = 2) in vec2 texcoord;
            layout(location = 3) in vec4 color;
            layout(location = 7) flat in float dissolve;
            layout(set = 1, binding = 0) uniform sampler2D albedo;
        #ifndef SHADOW
            layout(location = 6) in vec3 oldPoint;
            layout(location = 4) flat in vec2 surface;
            layout(location = 5) flat in vec3 radiance;
            layout(location = 0) out vec4 base;
            layout(location = 1) out vec4 orientation;
        #ifndef TRANSPARENT
            layout(location = 2) out vec2 motion;
        #endif
        #endif
            void main()
            {
                float mask=1.0;
                if (dissolve>0.0 || inspecting(F_Dissolve))
                {
                    mask=dissolveMask(point+scene.origin.xyz);
                    if (removed(mask,dissolve)) discard;
                }
                vec2 mapUV = texcoord;
                vec4 layerColor = vec4(1);
            #ifndef SHADOW
                vec2 response = surface;
                vec3 glow = radiance;
                vec3 shadingNormal = normalize(direction);
            #endif
                // Evaluate surface graph here.
                vec4 sampleColor = layerColor * color * texture(albedo,mapUV);
            #ifdef TRANSPARENT
                float alpha=saturate(sampleColor.a);
                ivec2 pixel=ivec2(gl_FragCoord.xy);
                float distance=viewDistance(point);
                if (alpha<=0.0 || distance>=imageLoad(fogColor,pixel).a ||
                    gl_FragCoord.z>=texelFetch(depthMap,pixel,0).r) discard;
                vec3 ray=viewRay(point);
                vec3 normal=shadingNormal*(gl_FrontFacing ? 1.0 : -1.0);
                vec3 light=scene.sun.y<0.0 ? -scene.sun.xyz : scene.sun.xyz;
                float shadow=sampleShadow(point,normal,light,cascade(point),vec2(pixel));
                vec3 tint=clamp(sampleColor.rgb,0.0,1.0);
                vec3 shaded=shade(point,vec4(tint,saturate(response.x)),vec4(normal,response.y),light,ray,shadow);
                shaded+=glow*tint;
                if (inspecting(F_WorldPartition) || inspecting(F_WorldStreaming)) shaded=color.rgb;
                float weight=enabled(F_OIT) ? clamp(450.0/(1.0+distance*distance),0.05,10.0) : 1.0;
                base=vec4(clamp(shaded,0.0,1000.0),1)*alpha*weight;
                orientation=vec4(-log(max(0.00001,1.0-alpha)),0,0,alpha);
            #else
                if (sampleColor.a < 0.5) discard;
            #ifndef SHADOW
                base = vec4(clamp(sampleColor.rgb,0.0,1.0),saturate(response.x));
                orientation = vec4(shadingNormal,saturate(response.y));
                if (any(greaterThan(glow,vec3(0))))
                {
                    base.rgb = clamp(glow*sampleColor.rgb,0.0,60000.0);
                    orientation.w = -1.0;
                }
            #ifdef FORWARD
                base.rgb = forwardLight(point,base,orientation);
            #endif
                if (inspecting(F_WorldPartition) || inspecting(F_WorldStreaming)) base.rgb=color.rgb;
                if (inspecting(F_Dissolve)) base.rgb=dissolveView(mask,dissolve);
                motion = velocity(scene.jitter.w>0.0 ? point : oldPoint,gl_FragCoord.xy/scene.size.xy);
            #endif
            #endif
            }
        }
    }
}
