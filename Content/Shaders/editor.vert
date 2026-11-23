#version 450
#include "editor.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec4 inColor;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec4 vColor;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    vRelative = relative;
    vNormal = inNormal;
    vColor = inColor;
    // Lines are drawn a fraction nearer than they are: the same place on screen, but over the ground they lie on.
    gl_Position = pc.viewProjection * vec4(relative * (1.0 - pc.offset.w), 1.0);
}
