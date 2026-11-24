#version 450
#include "editor.glsl"

// What's picked: a see-through tint laid over it, its colour from the vertex (alpha: how much it covers).
layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vColor;

layout(location = 0) out vec4 outColor;

void main()
{
    outColor = vColor;
}
