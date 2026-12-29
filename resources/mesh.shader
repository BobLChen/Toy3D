Shader "Toy3D/Mesh"
{
    Pass "Forward"
    {
        #pragma multi_compile _ GRAYSCALE BGR
        #pragma shader_feature UNLIT

        Vertex
        {
            layout(location = 0) in vec3 position;
            layout(location = 1) in vec3 normal;
            layout(location = 2) in vec2 uv;
            layout(location = 3) in vec4 column0;
            layout(location = 4) in vec4 column1;
            layout(location = 5) in vec4 column2;
            layout(location = 6) in vec4 column3;
            layout(location = 7) in vec4 tint;
            layout(location = 8) in vec2 tiling;

            layout(push_constant, std430) uniform Scene
            {
                mat4 viewProjection;
                vec4 lightDirection;
                vec4 lightColor;
            } scene;

            layout(location = 0) out vec2 texcoord;
            layout(location = 1) out vec4 color;

            void main()
            {
                mat4 model = mat4(column0, column1, column2, column3);
                gl_Position = scene.viewProjection * model * vec4(position, 1.0);
                texcoord = uv * tiling;
                vec3 n = normalize(transpose(inverse(mat3(model))) * normal);
                float diffuse = max(dot(n, scene.lightDirection.xyz), 0.0);
                vec3 lighting = vec3(0.24) + diffuse * scene.lightColor.rgb;
            #ifdef UNLIT
                lighting = vec3(1.0);
            #endif
                color = tint * vec4(lighting, 1.0);
            }
        }

        Fragment
        {
            layout(location = 0) in vec2 texcoord;
            layout(location = 1) in vec4 color;
            layout(set = 0, binding = 0) uniform sampler2D albedo;
            layout(location = 0) out vec4 outputColor;

            void main()
            {
                vec4 sampleColor = color * texture(albedo, texcoord);
            #ifdef GRAYSCALE
                sampleColor.rgb = vec3(dot(sampleColor.rgb, vec3(0.2126, 0.7152, 0.0722)));
            #elif defined(BGR)
                sampleColor.rgb = sampleColor.bgr;
            #endif
                outputColor = sampleColor;
            }
        }
    }
}
