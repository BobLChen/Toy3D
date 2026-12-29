#version 450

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
