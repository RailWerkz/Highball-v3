#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "plant_common.glsl"
#include "plant_maps.glsl"

// A rock (rock.vert), its baked maps (set 0, as a plant's: colour, unused, normal, occlusion and roughness; Tools/Vegetation/Rocks), lit as the world
// is: its colour drawn a little toward its land's, earth on it where it meets the ground, moss on top where the land's green.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec3 vGround;
layout(location = 4) in float vAbove;
layout(location = 5) flat in vec2 vFade;
layout(location = 6) flat in float vRandom;
layout(location = 0) out vec4 outColor;

const vec3 Luma = vec3(0.2126, 0.7152, 0.0722);
const float OwnBright = 0.125; // the colour map's own, about

void main()
{
    vec3 albedo = texture(albedoMap, vUv).rgb;
    vec2 bumps = texture(normalMap, vUv).rg * 2.0 - 1.0;
    vec2 finish = texture(pbrMap, vUv).rg;
    vec3 mesh = normalize(vNormal);
    mat3 frame = cotangentFrame(mesh, vRelative, vUv);
    if (fadedOut(vFade, gl_FragCoord.xy))
        discard;

    vec3 n = normalize(frame * vec3(bumps.x, -bumps.y, sqrt(1.0 - clamp(dot(bumps, bumps), 0.0, 1.0))));
    float dist = length(vRelative);
    vec3 away = vRelative / max(dist, 1e-3);
    float grain = clamp(dot(albedo, Luma) / OwnBright, 0.0, 2.0); // (about 1: dark in cracks, light where it's worn)

    // Its land's: each a little lighter or darker, its hue toward the ground's.
    vec3 hue = vGround / max(dot(vGround, Luma), 0.02);
    albedo *= mix(1.0, clamp(dot(vGround, Luma) / 0.12, 0.8, 2.4), 0.55); // (paler on pale land)
    albedo *= mix(vec3(1.0), clamp(hue, 0.5, 1.8), 0.28) * (0.82 + 0.36 * fract(vRandom * 91.7));

    // Moss, on what faces up, in from the cracks, where the ground's more green than brown.
    float green = smoothstep(1.02, 1.30, vGround.g / max(vGround.r, 1e-3));
    float moss = green * smoothstep(0.35, 0.85, n.y + (1.0 - grain) * 0.5) * smoothstep(0.35, 0.75, fract(vRandom * 23.3)) * 0.6;
    albedo = mix(albedo, vec3(0.050, 0.062, 0.022) * (0.6 + 0.4 * grain), moss);

    // Earth, splashed and heaped up its foot, higher in its hollows.
    float line = 0.05 + 0.13 * clamp(1.3 - grain, 0.0, 1.0);
    float earth = 1.0 - smoothstep(line * 0.3, line * 1.6, vAbove);
    albedo = mix(albedo, vGround * (0.65 + 0.35 * grain), earth * 0.85);

    Surface s;
    s.albedo = albedo;
    s.metallic = 0.0;
    s.roughness = mix(max(finish.g, 0.85), 0.95, max(earth, moss));
    s.normal = normalize(mix(n, mesh, earth * 0.6));
    s.view = -away;
    s.occlusion = finish.r * mix(0.55, 1.0, smoothstep(-0.02, 0.30, vAbove)) * mix(0.3, 1.0, smoothstep(-0.7, 0.35, n.y)) // (what faces down is close over the ground, out of the light off it)
        * screenOcclusion(vRelative);
    s.specular = (0.25 + 0.2 * min(grain, 1.0)) * (1.0 - 0.6 * max(earth, moss)); // (its grain, finer than its maps, hides most of them)

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz + pc.cameraLow.xyz, ModelKind, mesh);

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun)) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), vRelative), 1.0);
}
