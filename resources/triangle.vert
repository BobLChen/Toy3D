#version 450

layout(location = 0) in vec2 position;
layout(location = 1) in vec3 color;
layout(location = 0) out vec3 vertexColor;

layout(push_constant, std430) uniform DrawConstants
{
    vec2 positionScale;
} drawConstants;

void main()
{
    gl_Position = vec4(position * drawConstants.positionScale, 0.0, 1.0);
    vertexColor = color;
}
