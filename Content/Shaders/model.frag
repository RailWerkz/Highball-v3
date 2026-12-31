#version 450
#extension GL_EXT_nonuniform_qualifier : require
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// Textured models (SignalMeshes: the Trainz signals and gantries, drawn with track.vert): each part's own texture (set 0), its holes
// (alpha under a half) left out, lit as the world is (the sun, shadowed, the sky and the lamps), both sides of a face alike, in the
// haze. A lamp's glass (vMaterial.x 3: a signal house's light) glows warm at night, as the lamps come on; a light pole's glass
// (vMaterial.x 4: ObjectMeshes' painted lights) glows as track.frag's lenses do then, in the lamps' colour whatever its glass's. A lit lens (vMaterial.x 1)
// glows in its own colour, day and night; so does a flasher's lens (vMaterial.y its lamp: 1 or 2)
// while its lamp's lit (texOrigin.w: a mask of the lamps lit, pushed for a crossing's lenses as its flashers flash: CrossingMeshes).
// A part whose material gives its own roughness (vMaterial.y below zero: the roughness, negated; a building's) is that rough, its
// highlights fading out as it goes from 0.6 to fully rough (tar shingles, brick: no sheen at all); any other is 0.6 rough.
// A part whose material's in the material library (vMaterial.x below zero: -1 - its look; a building's siding, brick, shingles) has its
// relief, occlusion and roughness from there (set 4, as track.frag has it) under its own colour, once that's loaded.
// A painted part (its texture has a normal map and an AO/roughness/metal map beside it: ModelMaps; set 0's binding 2's alpha 1) has its
// relief, occlusion, roughness and metal from them.
// A painted part that weathers (the drawbridges and turntables: vMaterial.y -2 or less, PlacedModels.Weathered) has rust, drips and grime
// grown over it (worn.glsl), as much as its normal is longer than 1.
// A yard's worked ground (vMaterial.x a hundred and its look; y how many metres its map's width covers) is laid by its map (yard_ground.glsl);
// so's a yard's worn pavement (ten thousand and its look).

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D normalMap;
layout(set = 0, binding = 2) uniform sampler2D aoRoughMetalMap;

layout(set = 4, binding = 0) uniform sampler2D maps[];
layout(set = 4, binding = 1, std430) readonly buffer Looks { uvec2 looks[]; };
layout(set = 4, binding = 2, std430) readonly buffer Lists { uint lists[]; };
struct MaterialInfo
{
    vec4 tintLoaded;
    vec4 metresMetal;
};
layout(set = 4, binding = 3, std430) readonly buffer Infos { MaterialInfo infos[]; };

// What the picture measured last frame (Post/Measure.comp): its alpha the exposure it gave (none yet, nought).
layout(set = 5, binding = 0) uniform sampler2D measured;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

#include "yard_ground.glsl"
#include "worn.glsl"

// How bright a lit lens glows, over its texture's colour.
const float LensBright = 2.5;
// How much of the exposure's opening up past 1 (in the dark) a lit lens's glow is spared: its glow over the opening to this power, so at
// night it's about as bright on the screen as by day (a little brighter, as the dark round it makes a lamp look), not run flat past white
// over its whole face.
const float LensSpared = 0.85;

// How bright a lit sign's face glows, over its picture's colour.
const float SignFaceGlow = 0.9;
// How bright its lit figures (prices) glow.
const float FiguresGlow = 3.0;

// A lit lens's colour, rich: a coloured one's (red, yellow, green: well away from grey) with the white in it taken out, its hue and
// brightness kept, so it glows its own colour rather than going pale; a lunar or white one's as it is.
vec3 richLens(vec3 c)
{
    float most = max(c.r, max(c.g, c.b));
    float least = min(c.r, min(c.g, c.b));
    if (most < 1e-4)
        return c;
    float saturation = 1.0 - least / most;
    vec3 pure = (c - least) * (most / max(most - least, 1e-4));
    return mix(c, pure, smoothstep(0.35, 0.6, saturation));
}

// How brightly a tower's red light is lit, so far through its blink (FarLights.cs: TowerBlink.Lit).
float beaconLit(float t)
{
    return smoothstep(0.0, 0.08, t) * (1.0 - smoothstep(0.54, 0.66, t));
}

void main()
{
    vec4 texel = texture(albedoMap, vUv);
    // (A painted part's maps, read before anything's discarded, so their mips are taken in uniform control flow.)
    vec2 tilt = texture(normalMap, vUv).xy * 2.0 - 1.0;
    vec4 arm = texture(aoRoughMetalMap, vUv);
    bool painted = arm.a > 0.5;
    if (texel.a < 0.5)
        discard;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (Lit on the side seen: the normal turned toward the eye, whichever way the face's corners wind.)
    // (Not a yard's ground, seen from its top alone: its skyline's normals lean a little past the eye.)
    vec3 n = normalize(vNormal);
    bool yard = vMaterial.x > 99.5;
    if (dot(n, view) > 0.0 && !yard)
        n = -n;

    // The surface's frame from how its place and texture change across the pixel (no tangents stored), as track.frag works it out,
    // before any branch.
    vec3 dp1 = dFdx(vRelative);
    vec3 dp2 = dFdy(vRelative);
    vec2 duv1 = dFdx(vUv);
    vec2 duv2 = dFdy(vUv);
    // (A yard's map may be wider than it's high: its frame's in its widths.)
    vec2 wide = vec2(1.0);
    if (yard)
    {
        vec2 size = vec2(textureSize(albedoMap, 0));
        wide.y = size.y / size.x;
        duv1 *= wide;
        duv2 *= wide;
    }

    vec3 dp2perp = cross(dp2, n);
    vec3 dp1perp = cross(n, dp1);
    vec3 t = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 b = dp2perp * duv1.y + dp1perp * duv2.y;
    // (Its sign: the frame points the way u and v grow whichever way the screen's rows run.)
    float scale = inversesqrt(max(max(dot(t, t), dot(b, b)), 1e-12)) * (dot(cross(dp1, dp2), n) < 0.0 ? -1.0 : 1.0);
    t *= scale;
    b *= scale;
    // (The face's own normal, before any map tilts it: what the sun's shadow is looked up by, as vehicle.frag does.)
    vec3 mesh = n;

    // (A library material's: its normal map turned into that frame, green up its image against the way v runs; its occlusion and
    // roughness.)
    bool library = false;
    vec2 surface = vec2(1.0);
    YardGround ground;
    if (yard)
    {
        bool paved = vMaterial.x > 9999.5;
        int first = int(looks[int(vMaterial.x + 0.5) - (paved ? 10000 : 100)].x);
        vec2 place = vUv * wide * vMaterial.y, dx = duv1 * vMaterial.y, dy = duv2 * vMaterial.y;
        ground = paved ? pavedGround(place, dx, dy, first, texel.rgb, tilt, arm.rgb) : yardGround(place, dx, dy, first, texel.rgb, tilt, arm.rgb);
        if (ground.there < 0.5)
            discard;
        tilt = ground.tilt;
        n = normalize(mat3(t, b, n) * vec3(tilt.x, -tilt.y, sqrt(max(1.0 - min(dot(tilt, tilt), 0.9), 0.0))));
    }
    // (A painted part's: Painter's OpenGL normal map, in the same frame.)
    else if (painted)
    {
        n = normalize(mat3(t, b, n) * vec3(tilt.x, -tilt.y, sqrt(max(1.0 - dot(tilt, tilt), 0.0))));
    }
    else if (vMaterial.x < -0.5)
    {
        uvec2 l = looks[int(-vMaterial.x + 0.5) - 1];
        int material = int(lists[l.x]);
        if (infos[material].tintLoaded.w > 0.5)
        {
            library = true;
            vec2 xy = textureGrad(maps[nonuniformEXT(material * 3 + 1)], vUv, duv1, duv2).rg * 2.0 - 1.0;
            surface = textureGrad(maps[nonuniformEXT(material * 3 + 2)], vUv, duv1, duv2).rg;
            n = normalize(mat3(t, b, n) * vec3(xy.x, -xy.y, sqrt(max(1.0 - dot(xy, xy), 0.0))));
        }
    }

    Surface s;
    s.albedo = texel.rgb;
    float figures = vMaterial.x > 5.5 && !yard && painted ? arm.b : 0.0;
    s.metallic = painted && figures <= 0.0 ? arm.b : 0.0;
    bool own = vMaterial.y < 0.0;
    s.roughness = painted ? clamp(arm.g, 0.01, 1.0) : library ? clamp(surface.y, 0.01, 1.0) : own ? -vMaterial.y : 0.6;
    s.normal = n;
    s.view = -view;
    s.occlusion = (painted ? arm.r : surface.x) * screenOcclusion(vRelative);
    s.specular = painted ? 1.0 : own ? 0.6 * clamp((1.0 - s.roughness) / 0.4, 0.0, 1.0) : 0.6;

    if (yard)
    {
        s.albedo = ground.albedo;
        s.metallic = 0.0;
        s.roughness = clamp(ground.roughness, 0.03, 1.0);
        s.occlusion = ground.occlusion * screenOcclusion(vRelative);
        s.specular = mix(1.0, 0.5, smoothstep(0.2, 0.6, ground.roughness));
    }

    if (painted && vMaterial.y < -1.5)
        wear(s, vUv, duv1, duv2, length(vNormal) - 1.0, -vMaterial.y - 2.0);

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, yard ? GroundKind : ModelKind, s.normal);

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun)) + shadeAmbient(s, sun, vRelative) + shadeLocalLights(s, vRelative);
    int lamp = int(vMaterial.y + 0.5);
    if (vMaterial.x > 5.5 && !yard)
    {
        // (6: a lit sign's face: its own picture lit from behind as the lamps come on, about as bright on the screen as it is by day.)
        float on = 1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y);
        // (Its lit figures, where its map's metal says (none's on a sign), day and night, as a lit lens is.)
        float exposure = max(texelFetch(measured, ivec2(0), 0).a, 1.0);
        color += texel.rgb * SignFaceGlow * on * (1.0 - figures) / exposure + richLens(texel.rgb) * figures * FiguresGlow / pow(exposure, LensSpared);
    }
    else if (vMaterial.x > 3.5 && !yard)
    {
        // (A light pole's glass: lit as the lamps come on, as a flat-painted light's lens is (track.frag).)
        // (5: a building's lamp left on day and night.)
        float on = vMaterial.x > 4.5 ? 1.0 : 1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y);
        color += vec3(1.0, 0.92, 0.80) * LensGlow * on;
    }
    else if (vMaterial.x > 2.5 && !yard)
    {
        // (A lamp's glass (a signal house's light): glowing warm once the lamps come on as the sun goes down, as track.frag's lenses.)
        float on = 1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y);
        // (3.1: a tower's red light, blinking, at its own time: vMaterial.y.)
        if (vMaterial.x > 3.05)
            on *= beaconLit(fract(pc.texOrigin.w / 0.49 + vMaterial.y));
        float exposure = texelFetch(measured, ivec2(0), 0).a;
        color += texel.rgb * vec3(1.0, 0.82, 0.6) * LensGlow * on / pow(max(exposure, 1.0), LensSpared);
    }
    else if (!yard && (vMaterial.x > 0.5 || (lamp > 0 && (lamp & int(pc.texOrigin.w + 0.5)) != 0)))
    {
        float exposure = texelFetch(measured, ivec2(0), 0).a;
        color += richLens(texel.rgb) * SignalGlow * LensBright / pow(max(exposure, 1.0), LensSpared);
    }
    outColor = vec4(applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative), 1.0);
}
