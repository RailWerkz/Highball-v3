#version 450

// The model viewer's picture (ModelView) on the screen: exposed, its highlights rolled off, in sRGB.

layout(location = 1) in vec2 vUv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D picture;

layout(push_constant) uniform Push
{
    vec4 look; // x: exposure
} pc;

vec3 toSrgb(vec3 c)
{
    return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, c));
}

void main()
{
    vec3 c = texture(picture, vUv).rgb * pc.look.x;
    c = c / (1.0 + c);
    outColor = vec4(toSrgb(clamp(c, 0.0, 1.0)), 1.0);
}
