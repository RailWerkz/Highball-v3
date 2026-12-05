#version 450

// A live cab screen's drawing (LiveScreen): its colour times ImGui's texture there (its fonts', a white pixel under its shapes).

layout(set = 0, binding = 0) uniform sampler2D tex;

layout(location = 0) in vec2 inUv;
layout(location = 1) in vec4 inColour;

layout(location = 0) out vec4 outColour;

void main()
{
    outColour = inColour * texture(tex, inUv);
}
