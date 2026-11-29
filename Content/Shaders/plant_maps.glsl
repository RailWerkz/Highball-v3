// A plant's maps (set 0) and what a pixel of it is, for plant.frag and shadow_plant.frag. Include after plant_common.glsl.
//
//   0 its colour; 1 its cut-out; 2 its normal map; 3 its occlusion, roughness and metalness; 4 its thickness.
//
// Ours (pc.sun.w 0): the colour map's colour, times the instance's tint, cut out by its alpha; the others unused (flat).
//
// KSA's clutter's (pc.sun.w 1), read as its shader reads them (Content/Core/Shaders/Planet/GroundClutter/Solid.frag, ported):
//   colour: where its alpha's 0, a colour as it is (sRGB); where it's 1, detail round the ground's colour (linear). Either is doubled
//     (it's stored about a half), and taken as relative to the planet's mean albedo: the exact one times Earth's (0.3), the detail
//     one times the ground's own colour there (the instance's tint, which for KSA's trees is the ground's albedo);
//   cut-out: a map of its own (red);
//   normal map: BC5 (red and green), x flipped, laid on the mesh's normal by a frame worked out from the screen's derivatives;
//   occlusion, roughness, metalness: red, green and blue;
//   thickness: how little comes through a leaf (red: 1 none).

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D cutoutMap;
layout(set = 0, binding = 2) uniform sampler2D normalMap;
layout(set = 0, binding = 3) uniform sampler2D pbrMap;
layout(set = 0, binding = 4) uniform sampler2D thicknessMap;

// Below this (its coverage held up with distance) a texel's a hole.
const float PlantCutoff = 0.4;

// Earth's mean albedo, as KSA has it: what its clutter's colours are relative to.
const float KsaMeanAlbedo = 0.3;

struct PlantSample
{
    vec3 albedo;
    float alpha;
    vec3 normal;
    float occlusion;
    float roughness;
    float metallic;
    float through;
    bool ksa;
};

// A cut-out's alpha raised with its mip level: averaging thin blades and leaves into a smaller mip thins their alpha out, so with a
// fixed cut-off far grass and canopies would wear away. A quarter more for every level down keeps them about as full as close to
// (Golus 2017).
float holdCoverage(float alpha, vec2 uv)
{
    return alpha * (1.0 + max(textureQueryLod(albedoMap, uv).x, 0.0) * 0.25);
}

// A frame from the screen's derivatives of where a pixel is and its texture's place (Schüler, "Normal Mapping Without Precomputed
// Tangents", 2013): tangent, bitangent, the normal.
mat3 cotangentFrame(vec3 n, vec3 p, vec2 uv)
{
    vec3 dp1 = dFdx(p);
    vec3 dp2 = dFdy(p);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    vec3 dp2perp = cross(dp2, n);
    vec3 dp1perp = cross(n, dp1);
    vec3 t = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 b = dp2perp * duv1.y + dp1perp * duv2.y;
    float invmax = inversesqrt(max(dot(t, t), dot(b, b)) + 1e-20);
    return mat3(t * invmax, b * invmax, n);
}

PlantSample samplePlant(vec2 uv, vec3 tint, vec3 relative, vec3 meshNormal)
{
    vec4 colour = texture(albedoMap, uv);
    float cutout = texture(cutoutMap, uv).r;
    vec2 bumps = texture(normalMap, uv).rg * 2.0 - 1.0;
    vec3 pbr = texture(pbrMap, uv).rgb;
    float thickness = texture(thicknessMap, uv).r;
    mat3 frame = cotangentFrame(meshNormal, relative, uv);

    PlantSample m;
    m.ksa = pc.sun.w > 0.5;
    if (!m.ksa)
    {
        m.albedo = colour.rgb * tint;
        m.alpha = holdCoverage(colour.a, uv);
        m.normal = meshNormal;
        m.occlusion = 1.0;
        m.roughness = 0.85;
        m.metallic = 0.0;
        m.through = 1.0;
        return m;
    }

    vec3 exact = pow(colour.rgb, vec3(2.2)) * 2.0 * KsaMeanAlbedo;
    vec3 detail = colour.rgb * 2.0 * tint;
    m.albedo = mix(exact, detail, colour.a);
    m.alpha = holdCoverage(cutout, uv);
    vec3 bump = vec3(-bumps.x, bumps.y, sqrt(1.0 - clamp(dot(bumps, bumps), 0.0, 1.0)));
    m.normal = normalize(frame * bump);
    m.occlusion = pbr.r;
    m.roughness = max(pbr.g, 0.05);
    m.metallic = pbr.b;
    m.through = 1.0 - thickness;
    return m;
}
