Shader "Toy3D/Blit"
{
    Pass "Fullscreen"
    {
        Vertex
        {
            layout(location = 0) out vec2 uv;

            void main()
            {
                uv = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
                gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
            }
        }

        Fragment
        {
            layout(location = 0) in vec2 uv;
            layout(location = 0) out vec4 color;
            layout(set = 0, binding = 0) uniform sampler2D sourceColor;
            layout(push_constant, std430) uniform Parameters { vec4 gain; } effect;

            void main()
            {
                color = texture(sourceColor, uv) * effect.gain;
            }
        }
    }
}
