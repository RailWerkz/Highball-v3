#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "foliage.glsl"
#include "plant_common.glsl"
#include "impostor.glsl"

// A far tree as its impostor (impostor.glsl), lit as plant.frag lights the tree's own leaves: its baked colour times its instance's
// tint, its baked normal leaned up as the leaves' is, the sun taken as leaves take it (foliage.glsl).
//
// The baked normal is the average of the normals its texel covered, not made to length 1: where the leaves in a texel point many
// ways it's short (SmartImposter's normal spread), and the sun's share is taken down by how far they disagree, so a clump isn't lit
// as if every leaf in it faced the sun.

layout(location = 0) in vec3 vRelative;
layout(location = 1) flat in vec3 vCentre;
layout(location = 2) flat in float vRadius;
layout(location = 3) flat in vec3 vTint;
layout(location = 4) flat in vec2 vTurn;
layout(location = 5) flat in vec2 vFade;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D depthMap;

void main()
{
    // (The footprint before anything's discarded, while every pixel still runs.)
    vec3 o = intoModel((vRelative - vCentre) / vRadius, vTurn);
    float footprint = max(length(dFdx(o)), length(dFdy(o)));
    if (fadedOut(vFade, gl_FragCoord.xy))
        discard;
    vec3 d = intoModel(normalize(vRelative), vTurn);
    vec2 randoms = vec2(pixelRandom(gl_FragCoord.xy + vec2(37.0, 17.0), pc.camera.w), pixelRandom(gl_FragCoord.xy + vec2(-23.0, 61.0), pc.camera.w));
    vec2 uv;
    vec3 hit;
    vec4 albedo;
    if (!impostorHit(albedoMap, depthMap, o, d, randoms, footprint, uv, hit, albedo))
        discard;

    vec2 grad = vec2(footprint * 0.5 / Frames, 0.0);
    vec3 baked = textureGrad(depthMap, uv, grad, grad.yx).rgb * 2.0 - 1.0;
    float agree = clamp(length(baked), 0.0, 1.0);
    vec3 n = outOfModel(baked / max(agree, 1e-3), vTurn);

    vec3 relative = vCentre + outOfModel(hit, vTurn) * vRadius;
    float dist = length(relative);
    vec3 away = relative / max(dist, 1e-3);
    n = normalize(mix(n, vec3(0.0, 1.0, 0.0), pc.band.w) + vec3(0.0, 1e-3, 0.0));

    // Its height in the model (at a size of 1), as plant.frag's: darker low down.
    float height = pc.cameraLow.w + hit.y * pc.sun.w;

    Surface s;
    s.albedo = albedo.rgb * vTint;
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -away;
    s.occlusion = mix(0.55, 1.0, clamp(height * 1.4, 0.0, 1.0));
    s.specular = 0.3;

    weatherSurface(s, relative, relative + pc.camera.xyz + pc.cameraLow.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    float shade = sunShadow(relative, foliageShadowNormal(n, sun), sun) * mix(0.6, 1.0, agree);
    vec3 color = shadeFoliageSun(s, sun, SunColor * shade, 1.0) + shadeSky(s, sun) + shadeLocalLights(s, relative);

    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), relative), 1.0);
}
