#version 450

layout(location = 0) in vec3 vertexColor;
layout(location = 0) out vec4 outputColor;

layout(set = 0, binding = 0, std140) uniform Material
{
    vec4 tint;
    float exposure;
    float saturation;
} material;

void main()
{
    float luminance = dot(vertexColor, vec3(0.2126, 0.7152, 0.0722));
    vec3 color = mix(vec3(luminance), vertexColor, material.saturation);
    outputColor = vec4(color * material.exposure, 1.0) * material.tint;
#if CLAMP_OUTPUT
    outputColor = clamp(outputColor, 0.0, 1.0);
#endif
}
