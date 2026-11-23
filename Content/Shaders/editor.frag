#version 450
#include "editor.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec4 vColor;

layout(location = 0) out vec4 outColor;

void main()
{
    vec3 n = normalize(vNormal);
    float light = 0.35 + 0.65 * max(dot(n, normalize(pc.sun.xyz)), 0.0);
    // Colours that glow (alpha above 1: track, picked things) aren't shaded, so they read the same from any side.
    vec3 lit = vColor.a > 1.5 ? vColor.rgb : vColor.rgb * light;
    float haze = 1.0 - exp(-length(vRelative) * pc.haze.w);
    outColor = vec4(mix(lit, pc.haze.rgb, haze), 1.0);
}
