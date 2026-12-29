Shader "Toy3D/Triangle"
{
    Properties
    {
        tint ("Tint", Color) = (1, 1, 1, 1)
        exposure ("Exposure", Range(0, 4)) = 1
#ifndef GRAYSCALE
        saturation ("Saturation", Range(0, 2)) = 1
#endif
    }

    Pass "Forward"
    {
        #pragma multi_compile _ GRAYSCALE BGR
        #pragma shader_feature UNCLAMPED

        Vertex
        {
            layout(location = 0) in vec2 position;
            layout(location = 1) in vec3 color;
            layout(location = 0) out vec3 vertexColor;

            layout(push_constant, std430) uniform DrawConstants
            {
                vec2 positionScale;
                vec2 translation;
                vec2 rotationScale;
            } drawConstants;

            void main()
            {
                vec2 r = drawConstants.rotationScale;
                vec2 transformed = mat2(r.x, r.y, -r.y, r.x) * position + drawConstants.translation;
                gl_Position = vec4(transformed * drawConstants.positionScale, 0.0, 1.0);
                vertexColor = color;
            }
        }

        Fragment
        {
            layout(location = 0) in vec3 vertexColor;
            layout(location = 0) out vec4 outputColor;

            #ifdef GRAYSCALE
            #define MATERIAL_BINDING 1
            #else
            #define MATERIAL_BINDING 0
            #endif
            layout(set = 0, binding = MATERIAL_BINDING, std140) uniform Material
            {
                vec4 tint;
                float exposure;
            #ifndef GRAYSCALE
                float saturation;
            #endif
            } material;

            void main()
            {
                float luminance = dot(vertexColor, vec3(0.2126, 0.7152, 0.0722));
            #ifdef GRAYSCALE
                vec3 color = vec3(luminance);
            #else
                vec3 color = mix(vec3(luminance), vertexColor, material.saturation);
            #ifdef BGR
                color = color.bgr;
            #endif
            #endif
                outputColor = vec4(color * material.exposure, 1.0) * material.tint;
            #ifndef UNCLAMPED
                outputColor = clamp(outputColor, 0.0, 1.0);
            #endif
            }
        }
    }
}
