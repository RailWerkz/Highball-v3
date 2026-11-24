#version 450
// The clear sky behind everything, drawn where nothing else is (at the far plane, against the world's depth), with the sun's disc.
#include "world.glsl"

layout(location = 0) in vec2 vNdc;
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Push
{
    vec4 right;   // camera right * tan(half fov x)
    vec4 up;      // camera up * tan(half fov y)
    vec4 forward;
    vec4 sun;
} pc;

void main()
{
    vec3 dir = normalize(pc.forward.xyz + vNdc.x * pc.right.xyz + vNdc.y * pc.up.xyz);
    vec3 sun = pc.sun.xyz;
    // The sun: a disc half a degree across, softened at its edge.
    float disc = smoothstep(cos(0.0093), cos(0.0093 * 0.8), dot(dir, sun));
    vec3 color = analyticSky(dir, sun) + SunColor * 25.0 * disc;
    // Below the horizon, the same haze the land fades into.
    color = mix(color, airHaze(dir, sun), smoothstep(0.0, -0.004, dir.y));
    outColor = display(color);
}
