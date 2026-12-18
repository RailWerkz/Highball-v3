#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 4
#include "lights.glsl"
#include "foliage.glsl"
#include "cover.glsl"

// The far woods: from Vegetation.WoodsFrom (across the trees' last fifth where they reach no further than Medium's, else under the far
// trees, filling between those thinned out and carrying on for those under a pixel and a half), the raised canopy canopy.vert lays over the land cover's woods, out to the horizon. Broken into
// crowns about a tree's size where it's thin (its gaps the ground under it), solid where it's thick, a crown's top lighter than
// between them; lit as the trees' leaves are (foliage.glsl, normals leaned up as theirs), its colour the ground's under woods as the
// ground takes it (terrain.frag's canopy), so the two meet without a seam.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 0) out vec4 outColor;

// GroundTextures' broad noise (terrain.frag's), for the crowns.
layout(set = 0, binding = 4) uniform sampler2D broadNoise;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera; // w: where the far woods begin (Vegetation.WoodsFrom)
    vec4 sun;    // w: a number that changes every frame
    vec4 texOrigin;
} pc;

const float NoisePeriod = 32.0;

// About how many crowns to a metre across, and how far a crown's top stands out in its light.
const float CrownScale = 0.11;
const float CrownRelief = 2.5;

// How far its normals lean up (Vegetation's LeafLean, as the trees' impostors).
const float LeafLean = 0.35;

// The crowns: broad noise (its second, turned as terrain.frag's broad2), read at a crown's size; far off its mips even it out.
float crowns(vec2 p)
{
    return texture(broadNoise, mat2(0.8, 0.6, -0.6, 0.8) * p * CrownScale / NoisePeriod).g;
}

// A pixel's random number this frame (plant_common.glsl's).
float pixelRandom(vec2 fragCoord, float seed)
{
    float ign = fract(52.9829189 * fract(dot(fragCoord, vec2(0.06711056, 0.00583715))));
    return fract(ign + fract(seed * 157.31));
}

void main()
{
    // (Nearer than where they begin, the trees alone; past it, these come in a pixel at a time, under the trees still drawn.)
    float from = pc.camera.w;
    float across = length(vRelative.xz);
    if (pixelRandom(gl_FragCoord.xy, pc.sun.w) >= smoothstep(from, from * 1.25, across))
        discard;

    vec3 world = pc.camera.xyz + vRelative;
    vec4 cover, materials;
    groundAt(world.xz, cover, materials);
    float woods = canopyAt(world.xz, cover.a);
    float crown = crowns(world.xz);
    if (crown + woods < 1.0)
        discard;

    // (A crown's slope from the noise beside it, a few metres off.)
    const float Step = 3.0;
    vec2 slope = vec2(crowns(world.xz + vec2(Step, 0.0)) - crown, crowns(world.xz + vec2(0.0, Step)) - crown) / Step;
    vec3 n = normalize(normalize(vNormal) + vec3(-slope.x, 0.0, -slope.y) * CrownRelief / CrownScale);
    n = normalize(mix(n, vec3(0.0, 1.0, 0.0), LeafLean) + vec3(0.0, 1e-3, 0.0));

    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    float top = smoothstep(1.0 - woods, 1.0, crown + 0.15);

    Surface s;
    // (Shaded as the ground's canopy is: greener where the land's humid, only darker where it's arid.)
    s.albedo = cover.rgb * mix(vec3(0.55, 0.7, 0.5), vec3(0.6), clamp(materials.w, 0.0, 1.0)) * mix(0.75, 1.1, top);
    s.metallic = 0.0;
    s.roughness = 0.85;
    s.normal = n;
    s.view = -view;
    s.occlusion = mix(0.55, 1.0, top);
    s.specular = 0.3;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, PlantKind, s.normal);

    vec3 sun = pc.sun.xyz;
    float shade = foliageSunShadow(vRelative, foliageShadowNormal(n, sun), sun);
    vec3 color = shadeFoliageSun(s, sun, SunColor * shade, 1.0) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative), 1.0);
}
