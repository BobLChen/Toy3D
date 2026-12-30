// Forward surface for the standard mesh layout. The Coast variants use coastObject.shader.
Pass "Forward"
{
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
        layout(location = 9) in vec2 material;
        layout(location = 10) in vec3 emission;
        layout(push_constant, std430) uniform Scene
        {
            mat4 viewProjection;
            vec4 lightDirection;
            vec4 lightColor;
        } scene;
        layout(location = 0) out vec3 point;
        layout(location = 1) out vec3 direction;
        layout(location = 2) out vec2 texcoord;
        layout(location = 3) out vec4 color;
        layout(location = 4) flat out vec2 surface;
        layout(location = 5) flat out vec3 radiance;
        layout(location = 6) flat out vec4 lightTime;
        layout(location = 7) flat out vec3 sunlight;
        layout(location = 8) out vec3 toEye;
        void main()
        {
            mat4 model = mat4(column0, column1, column2, column3);
            point = (model * vec4(position, 1)).xyz;
            direction = normalize(transpose(inverse(mat3(model))) * normal);
            texcoord = uv * tiling;
            color = tint;
            surface = material;
            radiance = emission;
            lightTime = vec4(scene.lightDirection.xyz,scene.lightColor.w);
            sunlight = scene.lightColor.rgb;
            gl_Position = scene.viewProjection * vec4(point, 1);
            vec4 nearPoint = inverse(scene.viewProjection) * vec4(gl_Position.xy, 0, gl_Position.w);
            toEye = nearPoint.xyz / max(nearPoint.w, 1e-6) - point;
        }
    }
    Fragment
    {
        layout(location = 0) in vec3 point;
        layout(location = 1) in vec3 direction;
        layout(location = 2) in vec2 texcoord;
        layout(location = 3) in vec4 color;
        layout(location = 4) flat in vec2 surface;
        layout(location = 5) flat in vec3 radiance;
        layout(location = 6) flat in vec4 lightTime;
        layout(location = 7) flat in vec3 sunlight;
        layout(location = 8) in vec3 toEye;
        layout(set = 0, binding = 0) uniform sampler2D albedo;
        layout(location = 0) out vec4 outputColor;
        void main()
        {
            vec2 mapUV = texcoord;
            vec4 layerColor = vec4(1);
            vec2 response = surface;
            vec3 glow = radiance;
            vec3 shadingNormal = normalize(direction);
            // Evaluate surface graph here.
            vec4 sampleColor = layerColor * color * texture(albedo, mapUV);
            if (sampleColor.a < 0.5) discard;
            float diffuse = max(dot(shadingNormal, lightTime.xyz), 0.0);
            vec3 halfVector = normalize(lightTime.xyz + normalize(toEye));
            float spec = pow(max(dot(shadingNormal, halfVector),0), mix(160.0, 4.0, response.x));
            vec3 lit = (vec3(0.24) + diffuse * sunlight) * sampleColor.rgb * (1 - response.y);
            lit += mix(vec3(0.04), sampleColor.rgb, response.y) * sunlight * spec * diffuse;
            if (any(greaterThan(glow,vec3(0)))) lit = glow * sampleColor.rgb;
            outputColor = vec4(lit, sampleColor.a);
        }
    }
}
