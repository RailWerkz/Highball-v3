#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#include "snow_mesh.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// Deep snow's surface (SnowField, snow_surface.vert): its shape the snow field's, its grain the snow's maps (KSA's) at three scales, and
// its look snow's: near white (albedo 0.86, thrown snow a little greyer and rougher, packed snow smoother), lit through as well as on
// (light scattered inside it softens the side turned from the sun, a little bluer), blue in shade from the sky alone, and glinting where
// a crystal catches the sun, as many to a pixel as its footprint holds, fading to a plain highlight past where one's bigger than a pixel.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vSnow;
layout(location = 2) flat in vec4 vInner;
layout(location = 3) flat in float vLevel;
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 corners01;
    vec4 corners23;
    vec4 camera; // camera position in world metres; w: its z wrapped to CrystalPeriod, exact
    vec4 sun;    // w: the camera's x wrapped to CrystalPeriod, exact
} pc;

// How big a crystal's cell is (metres), and how many cells hold one that faces the sun just so; the crystals are placed from where a point
// is within a square this wide (a whole number of cells: SnowField.CrystalPeriod), worked out exactly, so they hold still anywhere on
// the map.
const float CrystalCell = 0.035;
const float CrystalShare = 0.35;

// A crystal's glint at a place (world metres) on snow facing n, seen from view, lit from sun, a pixel there pixel metres across: each cell
// of a grid in three dimensions has one crystal at a random place in it (none in a regular grid, so they never line up), a tiny mirror
// turned at random off the snow's face, which flashes where the light's half-way vector meets it within a hair; it shows as a spot a
// pixel or so across, and fades out as a pixel takes in many cells (many glints averaging to the highlight shadeLight already gives).
float snowGlint(vec3 world, vec3 n, vec3 view, vec3 sun, float pixel)
{
    float near = 1.0 - smoothstep(CrystalCell * 0.8, CrystalCell * 3.0, pixel);
    if (near <= 0.0)
        return 0.0;
    vec3 p = world / CrystalCell;
    ivec3 c = ivec3(floor(p));
    uint h = weatherHashCell3(c);
    vec3 r = weatherRandom3(h);
    if (r.z > CrystalShare)
        return 0.0;
    vec3 at = vec3(c) + weatherRandom3(h * 0x9e3779b9u + 1u);
    vec3 off = p - at;
    float across = length(off - n * dot(off, n));
    float size = max(0.15, pixel / CrystalCell * 0.6);
    float spot = 1.0 - smoothstep(size * 0.5, size, across);
    if (spot <= 0.0)
        return 0.0;
    vec3 facet = normalize(n + (weatherRandom3(h * 0x85ebca6bu + 7u) - 0.5) * 0.7);
    float lined = smoothstep(0.996, 0.999, dot(facet, normalize(sun + view)));
    return spot * lined * near;
}

void main()
{
    // (Where the next level in is drawn, it's left to it; where the snow's too thin to stand over the ground, the ground's own shows,
    // whitened: terrain.frag.)
    if (vLevel > 0.5 && all(greaterThan(vRelative.xz, vInner.xy)) && all(lessThan(vRelative.xz, vInner.zw)))
        discard;
    if (vSnow.x < 0.02)
        discard;

    vec3 world = pc.camera.xyz + vRelative;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 sun = pc.sun.xyz;
    float thrown = clamp(vSnow.y, 0.0, 1.0);
    float packed = clamp(vSnow.z, 0.0, 1.0);

    // Its shape's face, from how the field's top rises across a step as wide as its vertices are apart (finer than a pixel close by).
    float e = max(levelSpacing(int(vLevel)), 0.25);
    float hx = snowFieldRead(vRelative.xz + vec2(e, 0.0), shadow.snowArea).r - snowFieldRead(vRelative.xz - vec2(e, 0.0), shadow.snowArea).r;
    float hz = snowFieldRead(vRelative.xz + vec2(0.0, e), shadow.snowArea).r - snowFieldRead(vRelative.xz - vec2(0.0, e), shadow.snowArea).r;
    vec3 n = normalize(vec3(-hx, 2.0 * e, -hz));

    // Its grain: the snow's maps at a few metres and a few times that (snowGrain), and close by at a third of a metre; thrown snow
    // lumpy (the height map's bumps, a metre or so across); packed snow smoother.
    vec2 dx = dFdx(world.xz), dy = dFdy(world.xz);
    vec2 grain = snowGrain(world.xz, dist, dx, dy) * (1.0 - packed * 0.5);
    float grainHeight = snowGrainHeight(world.xz, dx, dy);
    const float FineTile = 0.37;
    vec2 fine = (textureGrad(snowNormalMap, world.xz / FineTile, dx / FineTile, dy / FineTile).rg * 2.0 - 1.0) * vec2(1.0, -1.0);
    fine *= 1.0 - smoothstep(4.0, 15.0, dist);
    const float LumpTile = 1.3;
    vec2 lumps = (textureGrad(snowNormalMap, DriftTurn * world.xz / LumpTile, DriftTurn * dx / LumpTile, DriftTurn * dy / LumpTile).rg * 2.0 - 1.0)
        * vec2(1.0, -1.0);
    lumps = transpose(DriftTurn) * lumps * thrown * 1.4;
    vec2 bumps = grain + fine * 0.5 + lumps;
    vec3 face = normalize(n + vec3(bumps.x, 0.0, bumps.y) * 0.35);

    Surface s;
    s.albedo = vec3(0.86, 0.88, 0.92) * mix(0.9, 1.0, grainHeight) * mix(1.0, 0.86, thrown) * (1.0 - packed * 0.04);
    s.metallic = 0.0;
    s.roughness = clamp(mix(0.62, 0.8, thrown) - packed * 0.08, 0.3, 0.9);
    s.normal = face;
    s.view = -view;
    s.occlusion = screenOcclusion(vRelative) * mix(0.88, 1.0, grainHeight);
    s.specular = 1.0;

    // (None past where its shape turns from the sun, fading in over the first few degrees it faces it: the shadow's taken only where its
    // shape faces the sun (sunShadow: none to take, facing away), so where a plowed bank's or a lump's back faced just away from a low
    // sun, the grain's bumps that faced it caught it as if in full sun, white and glinting patches in the bank's shadow round the true
    // shadow beside them.)
    float lit = sunShadow(vRelative, n, sun) * trackGroundShadow(vRelative, n, sun) * smoothstep(0.0, 0.12, dot(n, sun));
    vec3 color = shadeLight(s, sun, SunColor * lit) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    // (Light scattered inside it: a soft wrap past the edge of its lit side, a little bluer.)
    float nl = dot(face, sun);
    float wrap = clamp((nl + 0.4) / 1.4, 0.0, 1.0) - clamp(nl, 0.0, 1.0) * 0.6;
    color += SunColor * lit * s.albedo * vec3(0.6, 0.78, 1.0) * max(wrap, 0.0) * 0.18;
    // (Its crystals' glints, in the sun.)
    float pixel = max(length(dx), length(dy));
    vec3 crystals = vec3(pc.sun.w, pc.camera.y, pc.camera.w) + vRelative;
    color += SunColor * lit * snowGlint(crystals, face, -view, sun, pixel) * 6.0 * (1.0 - packed * 0.7);

    color = applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative);
    outColor = vec4(color, 1.0);
}
