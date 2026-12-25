#version 450

layout(location = 0) out vec3 vertexColor;

layout(push_constant, std430) uniform DrawConstants
{
    vec2 positionScale;
} drawConstants;

const vec2 positions[] = vec2[](
    vec2(0.00, -0.69),
    vec2(0.71, 0.54),
    vec2(-0.71, 0.54)
);

const vec3 colors[] = vec3[](
    vec3(0.20, 0.53, 1.00),
    vec3(0.13, 0.88, 0.49),
    vec3(1.00, 0.16, 0.31)
);

void main()
{
    gl_Position = vec4(positions[gl_VertexIndex] * drawConstants.positionScale, 0.0, 1.0);
    vertexColor = colors[gl_VertexIndex];
}
