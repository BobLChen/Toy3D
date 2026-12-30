Shader "Toy3D/PathTrace"
{
    Pass "PathTrace"
    {
        #pragma multi_compile _ RESOLVE

        Vertex
        {
            void main()
            {
                vec2 p = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
                gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
            }
        }

        Fragment
        {
        #ifndef RESOLVE
            #extension GL_EXT_ray_query : require
            #extension GL_EXT_nonuniform_qualifier : require
        #endif
            layout(location = 0) out vec4 outputColor;

            struct Pixel
            {
                vec4 radiance;
                vec4 normalDepth;
                vec4 albedo;
                vec4 ping;
                vec4 pong;
            };

            layout(std430, set = 0, binding = 4) buffer History { Pixel pixels[]; } history;

        #ifdef RESOLVE
            layout(push_constant) uniform Resolve
            {
                uvec2 size;
                uint samples;
                uint denoise;
                ivec2 offset;
                float exposure;
                int view;
                int iteration;
                float bloom;
            } display;

            #include "tracing/resolve.glsl"
        #else
            layout(push_constant) uniform Camera
            {
                mat4 inverseVP;
                uvec2 size;
                uint frame;
                uint bouncesAndView;
                vec4 skyFog;
                vec4 directionAperture;
                vec4 sunFocus;
            } camera;

            struct Point { vec4 p; vec4 n; };
            struct Material { vec4 color; vec4 emission; vec4 parameters; vec4 maps; };
            layout(set = 0, binding = 0) uniform accelerationStructureEXT scene;
            layout(std430, set = 0, binding = 1) readonly buffer Vertices { Point points[]; } vertices;
            layout(std430, set = 0, binding = 2) readonly buffer Indices { uint values[]; } indices;
            layout(std430, set = 0, binding = 3) readonly buffer Surfaces { Material items[]; } surfaces;
            layout(set = 0, binding = 5) uniform sampler2D maps[16];

            #include "tracing/geometry.glsl"
            #include "tracing/bsdf.glsl"
            #include "tracing/integrator.glsl"
        #endif
        }
    }
}
