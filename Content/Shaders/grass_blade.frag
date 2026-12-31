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
#include "grass_light.glsl"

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
layout(location = 7) flat in vec3 vSunEven;
layout(location = 8) flat in float vSkyEven;
layout(location = 0) out vec4 outColor;

// MotionVectors' image (set 5 of the plants' layout): where this point of the blade was last frame, for the temporal pass and frame
// generation; w minus its depth, so it's taken only where the blade's still what's seen.
layout(set = 5, binding = 0, rgba16f) uniform writeonly image2D motionOut;

// How much paler a blade shows where a gust bends it over; how much more the sun lights the side of it that's turned to it than the other
// (as many are turned one way as the other); and how much of the sun comes through it seen against it (foliage.glsl).
const float GustSheen = 0.15, SideLit = 0.45, LetsThrough = 2.2;

void main()
{
    float dist = length(vRelative);
    vec3 away = vRelative / max(dist, 1e-3);
    // (Bent nearly all the way up: a meadow's lit as a whole, as the ground under it is, from whichever side the sun is, not blade by
    // blade, else every blade seen from its far side goes black. What tells the blades apart is below, as much over that as under it.)
    vec3 side = normalize(vNormal);
    vec3 n = normalize(side * 0.03 + vec3(0.0, 1.0, 0.0));

    Surface s;
    s.albedo = vColour * alongColour(vAlong) * (1.0 + GustSheen * vGust);
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -away;
    // (The sky dimmed by the grass over it; the screen's occlusion only lightly: worked out over so many fine blades
    // it darkens them all, and in shade they went black.)
    s.occlusion = exp(-vDeep * SkyDims) * vSkyEven * mix(1.0, screenOcclusion(vRelative), 0.35);
    s.specular = 0.2;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz + pc.cameraLow.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    vec3 direct = shadeFoliageSun(s, sun, SunColor * sunThrough(vDeep, sun) * vSunEven * (1.0 + SideLit * dot(side.xz, sun.xz)) * foliageSunShadow(vRelative, foliageShadowNormal(n, sun), sun), LetsThrough);
    vec3 color = direct + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), vRelative), 1.0);
    imageStore(motionOut, ivec2(gl_FragCoord.xy), vec4(vBack, -gl_FragCoord.z));
}
