#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "foliage.glsl"
#include "plant_common.glsl"

// A plant's model (plant.vert), its texture (set 0) cut out by its alpha, lit as the world is (the sun, shadowed, the sky and the
// lamps), in the haze: darker low down, where it shades itself. Bark (no lean) is lit on the side seen; leaves and grass keep their
// soft normals whichever way they're seen, and take the sun as leaves do (foliage.glsl: wrapped round, and through them).

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec3 vTint;
layout(location = 4) in float vHeight;
layout(location = 5) flat in vec2 vFade;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;

// A cut-out's alpha raised with its mip level: averaging thin blades and leaves into a smaller mip thins their alpha out, so with a
// fixed cut-off far grass and canopies would wear away. A quarter more for every level down keeps them about as full as close to
// (Golus 2017).
float holdCoverage(float alpha, sampler2D map, vec2 uv)
{
    return alpha * (1.0 + max(textureQueryLod(map, uv).x, 0.0) * 0.25);
}

// Below this (its coverage held up with distance) a texel's a hole.
const float Cutoff = 0.4;

void main()
{
    // (The map's read before anything's discarded, so its mip is taken in uniform control flow.)
    vec4 map = texture(albedoMap, vUv);
    float alpha = holdCoverage(map.a, albedoMap, vUv);
    if (fadedOut(vFade, gl_FragCoord.xy) || alpha < Cutoff)
        discard;

    float dist = length(vRelative);
    vec3 away = vRelative / max(dist, 1e-3);
    vec3 n = normalize(vNormal + vec3(0.0, 1e-4, 0.0));
    bool solid = pc.band.w < 0.1;
    if (solid && dot(n, away) > 0.0)
        n = -n;

    Surface s;
    s.albedo = map.rgb * vTint;
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -away;
    s.occlusion = mix(0.55, 1.0, clamp(vHeight * 1.4, 0.0, 1.0));
    s.specular = 0.3;

    vec3 sun = pc.sun.xyz;
    vec3 direct;
    if (solid)
        direct = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun));
    else
        direct = shadeFoliageSun(s, sun, SunColor * sunShadow(vRelative, foliageShadowNormal(n, sun), sun));
    vec3 color = direct + shadeSky(s, sun) + shadeLocalLights(s, vRelative);

    outColor = vec4(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), 1.0);
}
