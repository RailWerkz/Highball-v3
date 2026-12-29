#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// The chain link fences' posts and rails near by, round (FenceMeshes.DrawRound): till they're a few pixels wide, where their ribbons
// take over (fence.frag). Their small parts too, as long as the pipe they're on (fence_fitting.vert).

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

// The galvanized steel (sig_galv_tile): its colour, its normals, and its occlusion, roughness and metal; how many metres it goes over, and
// what its colour and its roughness come to on the whole.
layout(set = 0, binding = 0) uniform sampler2D steelColor;
layout(set = 0, binding = 1) uniform sampler2D steelNormal;
layout(set = 0, binding = 2) uniform sampler2D steelSurface;
const float SteelMetres = 0.4;
const vec3 SteelMean = vec3(0.2626, 0.2592, 0.2563);
const float SteelRough = 0.669;

#include "fence.glsl"
#include "fence_lit.glsl"

void main()
{
    if (int(vMaterial.x + 0.5) != Tie && pipePixels(vMaterial.y, length(vRelative)) < RoundPixels)
        discard;
    vec3 n = normalize(vNormal);
    n = dot(n, vRelative) > 0.0 ? -n : n;
    vec3 tone = vec3(1.0);
    float rough = ZincRough;

    // The steel's own marks, fading out before its pipe's a ribbon with none (read before any branch, for its mips).
    vec2 uv = vUv / SteelMetres;
    vec3 steel = texture(steelColor, uv).rgb;
    vec2 tilt = texture(steelNormal, uv).xy * 2.0 - 1.0;
    float worn = texture(steelSurface, uv).g;
    vec3 dp1 = dFdx(vRelative), dp2 = dFdy(vRelative);
    vec2 duv1 = dFdx(vUv), duv2 = dFdy(vUv);
    if (!painted() && int(vMaterial.x + 0.5) != Tie)
    {
        float near = smoothstep(RoundPixels, RoundPixels * 3.0, pipePixels(vMaterial.y, length(vRelative)));
        tone = mix(vec3(1.0), pow(steel / SteelMean, vec3(1.7)), near);
        rough = clamp(ZincRough + (worn - SteelRough) * 1.5 * near, 0.2, 0.9);
        vec3 dp2perp = cross(dp2, n), dp1perp = cross(n, dp1);
        vec3 t = dp2perp * duv1.x + dp1perp * duv2.x, b = dp2perp * duv1.y + dp1perp * duv2.y;
        float scale = inversesqrt(max(max(dot(t, t), dot(b, b)), 1e-12)) * (dot(cross(dp1, dp2), n) < 0.0 ? -1.0 : 1.0);
        n = normalize(n + (t * tilt.x - b * tilt.y) * scale * near);
    }

    outColor = vec4(litMetal(vRelative, n, rough, tone), 1.0);
}
