#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// Textured models (SignalMeshes: the Trainz signals and gantries, drawn with track.vert): each part's own texture (set 0), its holes
// (alpha under a half) left out, lit as the world is (the sun, shadowed, the sky and the lamps), both sides of a face alike, in the
// haze. A lit lens (vMaterial.x 1) glows in its own colour, day and night; so does a flasher's lens (vMaterial.y its lamp: 1 or 2)
// while its lamp's lit (texOrigin.w: a mask of the lamps lit, pushed for a crossing's lenses as its flashers flash: CrossingMeshes).
// A part whose material gives its own roughness (vMaterial.y below zero: the roughness, negated; a building's) is that rough, its
// highlights fading out as it goes from 0.6 to fully rough (tar shingles, brick: no sheen at all); any other is 0.6 rough.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

// How bright a lit lens glows, over its texture's colour.
const float LensBright = 2.5;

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

void main()
{
    vec4 texel = texture(albedoMap, vUv);
    if (texel.a < 0.5)
        discard;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (Lit on the side seen: the normal turned toward the eye, whichever way the face's corners wind.)
    vec3 n = normalize(vNormal);
    if (dot(n, view) > 0.0)
        n = -n;

    Surface s;
    s.albedo = texel.rgb;
    s.metallic = 0.0;
    bool own = vMaterial.y < 0.0;
    s.roughness = own ? -vMaterial.y : 0.6;
    s.normal = n;
    s.view = -view;
    s.occlusion = screenOcclusion(vRelative);
    s.specular = own ? 0.6 * clamp((1.0 - s.roughness) / 0.4, 0.0, 1.0) : 0.6;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, ModelKind, s.normal);

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    int lamp = int(vMaterial.y + 0.5);
    if (vMaterial.x > 0.5 || (lamp > 0 && (lamp & int(pc.texOrigin.w + 0.5)) != 0))
        color += richLens(texel.rgb) * SignalGlow * LensBright;
    outColor = vec4(applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative), 1.0);
}
