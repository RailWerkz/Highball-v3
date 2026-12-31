#version 450
// A light seen from far off (far_light.vert): a small point in its own colour, times its strength, no brighter than shows its
// colour well (a lit lens's own brightness, model.frag's, spread it into a blob); dimmed by the air between, hidden as much as what's in front of it covers it.

layout(set = 0, binding = 0) uniform sampler2D worldDepth;

#include "atmosphere.glsl"
#include "shadows.glsl"

// What the picture measured last frame: its alpha the exposure it gave (none yet, nought).
layout(set = 4, binding = 0) uniform sampler2D measured;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 screen;
    vec4 eye;
} pc;

layout(location = 0) in vec2 vLocal;
layout(location = 1) flat in vec4 vLight;
layout(location = 2) flat in vec3 vPlace;
layout(location = 3) flat in vec3 vAt;

layout(location = 0) out vec4 outColor;

// How bright its middle is; and model.frag's LensSpared.
const float PointBright = 4.0, LensSpared = 0.85;

// How much of it shows past what's drawn: looked at in the middle and round it. Its own lamp's and mast's no more than so far in front.
float shows()
{
    const vec2 round_[5] = vec2[](vec2(0.0), vec2(1.0, 0.3), vec2(-0.3, 1.0), vec2(-1.0, -0.3), vec2(0.3, -1.0));
    float own = max(1.0, vAt.z * 0.001);
    float seen = 0.0;
    for (int k = 0; k < 5; k++)
    {
        float depth = textureLod(worldDepth, vAt.xy + round_[k] / pc.screen.xy, 0.0).r;
        float ahead = depth <= 0.0 ? 1e9 : pc.screen.w / depth;
        seen += ahead > vAt.z - own ? 0.2 : 0.0;
    }
    return seen;
}

void main()
{
    float shape = exp(-dot(vLocal, vLocal)) * (1.0 - smoothstep(2.0, 2.6, length(vLocal)));
    float seen = shows();
    if (seen <= 0.0 || shape <= 0.0)
        discard;
    float dist = length(vPlace);
    vec3 through = throughHaze(vPlace / dist, dist, pc.eye.x);
    // (And the light in the air's fog, as far out as that goes: throughHaze's weather takes over from there.)
    if (shadow.air.w > 0.5)
    {
        float t = log(max(vAt.z, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
        through *= textureLod(airVolume, vec3(vAt.xy, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0).a;
    }
    float exposure = max(texelFetch(measured, ivec2(0), 0).a, 1.0);
    outColor = vec4(vLight.rgb * through * (vLight.w * seen * shape * PointBright / pow(exposure, LensSpared)), 1.0);
}
