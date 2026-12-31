// A plant's maps (set 0) and what a pixel of it is, for plant.frag and shadow_plant.frag. Include after plant_common.glsl.
//
//   0 its colour; 1 its cut-out; 2 its normal map; 3 its occlusion, roughness and how much light comes through.
//
// A PNG's (pc.sun.w 0: the grass and flowers): the colour map's colour, times the instance's tint, cut out by its alpha; the others
// unused (flat).
//
// Our trees' (pc.sun.w 1: Tools/Vegetation/Highball/export.py's): the colour map's colour times the instance's tint; a cut-out of its
// own (red); a normal map (red and green, green up, laid on the mesh's normal by a frame worked out from the screen's derivatives);
// occlusion, roughness and how much light comes through in the third map's red, green and blue. Bark takes all its maps, leaves their
// mesh's normal (plant.frag).

#include "normal_maps.glsl"

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D cutoutMap;
layout(set = 0, binding = 2) uniform sampler2D normalMap;
layout(set = 0, binding = 3) uniform sampler2D pbrMap;

// Below this (its coverage held up with distance) a texel's a hole.
const float PlantCutoff = 0.4;

struct PlantSample
{
    vec3 albedo;
    float alpha;
    vec3 normal;
    float occlusion;
    float roughness;
    float through;
    bool ours;
};

// A cut-out's alpha raised with its mip level: averaging thin blades and leaves into a smaller mip thins their alpha out, so with a
// fixed cut-off far grass and canopies would wear away. A quarter more for every level down keeps them about as full as close to
// (Golus 2017). Hardly a detailed tree's (pc.sun.w 2): its open twigs' smaller mips cover about what they should as they are, and raised as much, each
// twig would fill in far off to one solid plate.
float holdCoverage(float alpha, vec2 uv)
{
    return alpha * (1.0 + max(textureQueryLod(albedoMap, uv).x, 0.0) * (pc.sun.w > 1.5 ? 0.06 : 0.25));
}

PlantSample samplePlant(vec2 uv, vec3 tint, vec3 relative, vec3 meshNormal)
{
    vec4 colour = texture(albedoMap, uv);
    float cutout = texture(cutoutMap, uv).r;
    vec2 bumps = texture(normalMap, uv).rg * 2.0 - 1.0;
    vec3 pbr = texture(pbrMap, uv).rgb;
    mat3 frame = cotangentFrame(meshNormal, relative, uv);

    PlantSample m;
    m.ours = pc.sun.w > 0.5;
    m.albedo = colour.rgb * tint;
    if (!m.ours)
    {
        m.alpha = holdCoverage(colour.a, uv);
        m.normal = meshNormal;
        m.occlusion = 1.0;
        m.roughness = 0.85;
        m.through = 1.0;
        return m;
    }

    m.alpha = holdCoverage(cutout, uv);
    vec3 bump = vec3(bumps.x, -bumps.y, sqrt(1.0 - clamp(dot(bumps, bumps), 0.0, 1.0)));
    m.normal = normalize(frame * bump);
    m.occlusion = pbr.r;
    m.roughness = max(pbr.g, 0.05);
    m.through = pbr.b;
    return m;
}
