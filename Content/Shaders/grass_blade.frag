#version 450
// (Its depth tested before it runs, so only the blade that's seen writes its motion; nothing's cut out of a blade, so that's safe.)
layout(early_fragment_tests) in;
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "foliage.glsl"
#include "plant_common.glsl"

// A blade of grass (grass_blade.vert), solid (nothing cut out, so what's behind it is never shaded): the sun and the sky dimmed by the
// grass they come through to reach it (sunThrough), a little darker at its foot and lighter toward its tip, about its grass's colour (grass_colour.glsl: grass_blades.comp worked it out); paler where
// a gust bends it over; lit as the plants' leaves are (the sun, shadowed, and a
// little through it; the sky; the lamps), turned to face the eye whichever side's seen, in the haze.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in float vAlong;
layout(location = 3) flat in vec3 vColour;
layout(location = 4) flat in float vGust;
layout(location = 5) in vec3 vBack;
layout(location = 6) in float vDeep;
layout(location = 0) out vec4 outColor;

// MotionVectors' image (set 5 of the plants' layout): where this point of the blade was last frame, for the temporal pass and frame
// generation; w minus its depth, so it's taken only where the blade's still what's seen.
layout(set = 5, binding = 0, rgba16f) uniform writeonly image2D motionOut;

// A blade's colour at its foot and its tip over its grass's (which is about what it is along most of it, and what's seen of it from
// further off); and how much paler it shows where a gust bends it over.
const float Foot = 0.75, Tip = 1.2;
const float GustSheen = 0.15;
// A blade yellows a little toward its tip, its oldest part, and is a fuller green toward its foot.
const vec3 TipHue = vec3(1.12, 1.00, 0.80), FootHue = vec3(0.92, 1.02, 0.98);

// The sun's light left where it's come down through so much grass (vDeep, along its slant: a low sun crosses more of it, so it lights only
// the tips): what comes straight between the blades (Beer's law), and what's come through them or off them, which gets deeper in and is
// greener for it. The slant's held to that of a sun 14 degrees up, and the sky's light, from all over, dimmed less.
const float Scattered = 0.4, ScatterDims = 0.35, SkyDims = 0.35, LowestSun = 0.25;
const vec3 ScatterTint = vec3(0.90, 1.08, 0.55);

vec3 sunThrough(float deep, vec3 sun)
{
    float path = deep / max(sun.y, LowestSun);
    float straight = exp(-path);
    return vec3(straight) + ScatterTint * max(exp(-path * ScatterDims) - straight, 0.0) * Scattered;
}

void main()
{
    float dist = length(vRelative);
    vec3 away = vRelative / max(dist, 1e-3);
    // (Turned to the eye, then bent most of the way up: a meadow's lit as a whole, as the ground under it is, not blade by blade, else
    // every blade seen from its far side goes black.)
    vec3 n = normalize(vNormal);
    if (dot(n, away) > 0.0)
        n = -n;
    // (Leaned well up: from its side away from the sun a blade's still lit much as the meadow round it is, not left to the sky alone.)
    n = normalize(n + vec3(0.0, 2.5, 0.0));

    float along = smoothstep(0.0, 1.0, vAlong);
    Surface s;
    s.albedo = vColour * mix(Foot, Tip, along) * mix(FootHue, TipHue, along) * (1.0 + GustSheen * vGust);
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -away;
    // (The sky dimmed by the grass over it; the screen's occlusion only lightly: worked out over so many fine blades
    // it darkens them all, and in shade they went black.)
    s.occlusion = exp(-vDeep * SkyDims) * mix(1.0, screenOcclusion(vRelative), 0.35);
    s.specular = 0.2;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz + pc.cameraLow.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    vec3 direct = shadeFoliageSun(s, sun, SunColor * sunThrough(vDeep, sun) * foliageSunShadow(vRelative, foliageShadowNormal(n, sun), sun), 1.0);
    vec3 color = direct + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), vRelative), 1.0);
    imageStore(motionOut, ivec2(gl_FragCoord.xy), vec4(vBack, -gl_FragCoord.z));
}
