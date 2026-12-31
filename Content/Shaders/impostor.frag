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

// A far tree as its impostor (impostor.glsl): its three frames read and blended, each weighted by how much of it the tree covers there
// (so an edge isn't darkened by a frame that misses it), lit as plant.frag lights the tree's own leaves: its baked colour times its
// instance's tint, its baked normal leaned up as the leaves' is, the sun taken as leaves take it (foliage.glsl).
//
// The baked normal is the average of the normals its texel covered, not made to length 1: where the leaves in a texel point many
// ways it's short, and the sun's share is taken down by how far they disagree, so a clump isn't lit as if every leaf in it faced the sun.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vShift;
layout(location = 2) flat in vec3 vCentre;
layout(location = 3) flat in float vSize;
layout(location = 4) flat in vec3 vTint;
layout(location = 5) flat in vec4 vTurnFade;
layout(location = 6) flat in vec4 vFrames01;
layout(location = 7) flat in vec4 vFrame2;
layout(location = 8) flat in vec4 vSeason;
layout(location = 9) flat in vec2 vLeaves;
layout(location = 0) out vec4 outColor;

// Its leaves' season, as plant.frag's (bark and leaves are baked together here: turned and thinned as a whole, a bare crown's twigs
// left grey-brown).
const vec3 BareTwigs = vec3(0.16, 0.13, 0.10);

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D coverageMap;
layout(set = 0, binding = 2) uniform sampler2D normalMap;
layout(set = 0, binding = 3) uniform sampler2D depthMap;

// Vegetation.LeafLean: how much an impostor's normals lean up, as its leaves' do.
const float ImpostorLean = 0.35;

// How much light comes through its leaves: about what our trees' maps have it (plant_maps.glsl's through), which isn't baked.
const float ImpostorThrough = 0.45;

void main()
{
    vec2 turn = vTurnFade.xy;
    // (The footprint and every read before anything's discarded, while every pixel still runs.)
    vec3 o = intoModel((vRelative - vShift - vCentre) / vSize, turn);
    float footprint = max(length(dFdx(o)), length(dFdy(o)));
    vec3 d = intoModel(normalize(vRelative), turn);
    float r = pc.sun.w, h = abs(pc.band.w), frames = framesOf(pc.band.w);

    vec3 weights = vec3(vFrame2.zw, max(1.0 - vFrame2.z - vFrame2.w, 0.0));
    FrameSample a = sampleFrame(albedoMap, coverageMap, normalMap, depthMap, vFrames01.xy, frames, o, d, r, h, footprint);
    FrameSample b = sampleFrame(albedoMap, coverageMap, normalMap, depthMap, vFrames01.zw, frames, o, d, r, h, footprint);
    FrameSample c = sampleFrame(albedoMap, coverageMap, normalMap, depthMap, vFrame2.xy, frames, o, d, r, h, footprint);

    vec3 w = weights * vec3(a.coverage, b.coverage, c.coverage);
    // (As much as the frame weighted most would have alone: an open crown's twigs fall in different places in each, and by their plain
    // average each twig was only a third there, the crown gone but its trunk, the same in all three, still standing.)
    float coverage = min((w.x + w.y + w.z) / max(max(weights.x, max(weights.y, weights.z)), 1e-3), 1.0) * (1.0 - 0.7 * vLeaves.x);
    // (Its edge dithered over the frames, which the temporal pass smooths into an edge a pixel soft.)
    if (fadedOut(vTurnFade.zw, gl_FragCoord.xy) || coverage < mix(0.3, 0.7, pixelRandom(gl_FragCoord.xy + vec2(37.0, 17.0), pc.camera.w)))
        discard;
    vec3 share = w / max(w.x + w.y + w.z, 1e-4);
    vec3 albedo = a.albedo * share.x + b.albedo * share.y + c.albedo * share.z;
    vec3 baked = a.normal * share.x + b.normal * share.y + c.normal * share.z;
    vec3 hit = a.hit * share.x + b.hit * share.y + c.hit * share.z;

    float agree = clamp(length(baked), 0.0, 1.0);
    vec3 n = outOfModel(baked / max(agree, 1e-3), turn);
    n = normalize(mix(n, vec3(0.0, 1.0, 0.0), ImpostorLean) + vec3(0.0, 1e-3, 0.0));

    vec3 relative = vCentre + vShift + outOfModel(hit, turn) * vSize;
    float dist = length(relative);
    vec3 away = relative / max(dist, 1e-3);

    // Its height in the model (at a size of 1), as plant.frag's: darker low down.
    float height = pc.cameraLow.w + hit.y;

    Surface s;
    albedo = leafInSeason(albedo, vSeason, vLeaves);
    albedo = mix(albedo, BareTwigs, vLeaves.x * 0.85);
    s.albedo = albedo * vTint;
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -away;
    s.occlusion = mix(0.55, 1.0, clamp(height * 1.4, 0.0, 1.0));
    s.specular = 0.3;

    weatherSurface(s, relative, relative + pc.camera.xyz + pc.cameraLow.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    float shade = crownSunShadow(relative, foliageShadowNormal(n, sun), sun) * mix(0.6, 1.0, agree);
    vec3 color = shadeFoliageSun(s, sun, SunColor * shade, ImpostorThrough) + shadeSky(s, sun) + shadeLocalLights(s, relative);

    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), relative), 1.0);
}
