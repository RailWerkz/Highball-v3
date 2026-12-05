#version 450

// A live cab screen's drawing (LiveScreen): ImGui's vertices, in the screen's pixels from its top-left, into its image; their colours
// (sRGB, as the interface's) made linear, as the image takes them.

layout(location = 0) in vec2 inPosition;
layout(location = 1) in vec2 inUv;
layout(location = 2) in vec4 inColour;

layout(push_constant) uniform Push
{
    vec2 scale;
    vec2 translate;
} pc;

layout(location = 0) out vec2 outUv;
layout(location = 1) out vec4 outColour;

vec3 linear(vec3 c)
{
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

void main()
{
    outUv = inUv;
    outColour = vec4(linear(inColour.rgb), inColour.a);
    gl_Position = vec4(inPosition * pc.scale + pc.translate, 0.0, 1.0);
}
