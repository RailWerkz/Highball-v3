#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "foliage.glsl"
#include "plant_common.glsl"
#include "plant_maps.glsl"

// A plant's model (plant.vert), its maps (set 0: plant_maps.glsl) cut out, lit as the world is (the sun, shadowed, the sky and the
// lamps), in the haze. Bark (no lean) is lit on the side seen; leaves and grass keep their normals whichever way they're seen, and
// take the sun as leaves do (foliage.glsl: and a little through them).
//
// Its maps as our trees' (pc.sun.w 1) or a PNG's (0): see plant_maps.glsl. A PNG's plant is darker low down, where it shades itself.
// Our trees' bark takes all its maps; their leaves only their colour, cut-out and light through, lit on their (leaned) mesh normals:
// a normal map laid on cut-out cards by a frame from the screen's derivatives turns half of every card from the light, and an
// occlusion map darkens the crown again on top of its own shadows, so a tree's far side goes near black.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec3 vTint;
layout(location = 4) in float vHeight;
layout(location = 5) flat in vec2 vFade;
layout(location = 6) flat in vec4 vSeason;
layout(location = 7) flat in vec2 vLeaves;
layout(location = 0) out vec4 outColor;


void main()
{
    // (The maps read before anything's discarded, so their mips are taken in uniform control flow.)
    PlantSample m = samplePlant(vUv, vTint, vRelative, normalize(vNormal + vec3(0.0, 1e-4, 0.0)));
    if (fadedOut(vFade, gl_FragCoord.xy) || m.alpha < PlantCutoff || leafFallen(vUv, vLeaves.x))
        discard;

    float dist = length(vRelative);
    vec3 away = vRelative / max(dist, 1e-3);
    vec3 mesh = normalize(vNormal + vec3(0.0, 1e-4, 0.0));
    bool solid = pc.band.w < 0.1;
    vec3 n = m.normal;
    if (solid && dot(n, away) > 0.0)
    {
        n = -n;
        mesh = -mesh;
    }

    bool oursBark = m.ours && solid;
    Surface s;
    s.albedo = solid ? m.albedo : leafInSeason(m.albedo, vSeason, vLeaves);
    s.metallic = 0.0;
    s.roughness = oursBark ? m.roughness : 0.85;
    s.normal = m.ours && !solid ? mesh : n;
    s.view = -away;
    s.occlusion = (oursBark ? m.occlusion : mix(0.55, 1.0, clamp(vHeight * 1.4, 0.0, 1.0))) * screenOcclusion(vRelative);
    s.specular = oursBark ? 1.0 : 0.3;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz + pc.cameraLow.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    vec3 direct;
    if (solid)
        direct = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun));
    else
        direct = shadeFoliageSun(s, sun, SunColor * foliageSunShadow(vRelative, foliageShadowNormal(mesh, sun), sun), m.through);
    vec3 color = direct + shadeSky(s, sun) + shadeLocalLights(s, vRelative);

    outColor = vec4(applyAir(applyFog(color, away, dist, pc.camera.y + pc.cameraLow.y, sun), vRelative), 1.0);
}
