#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;       // along the track, and across it (metres)
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

// TrackTextures, a category at a time (Ballast, Sleepers, BasePlate, RailBase, RailHead), three arrays each: albedo, normals, and
// ambient occlusion and roughness; a layer for each of its variants.
layout(set = 0, binding = 0) uniform sampler2DArray ballastAlbedo;
layout(set = 0, binding = 1) uniform sampler2DArray ballastNormal;
layout(set = 0, binding = 2) uniform sampler2DArray ballastSurface;
layout(set = 0, binding = 3) uniform sampler2DArray sleeperAlbedo;
layout(set = 0, binding = 4) uniform sampler2DArray sleeperNormal;
layout(set = 0, binding = 5) uniform sampler2DArray sleeperSurface;
layout(set = 0, binding = 6) uniform sampler2DArray plateAlbedo;
layout(set = 0, binding = 7) uniform sampler2DArray plateNormal;
layout(set = 0, binding = 8) uniform sampler2DArray plateSurface;
layout(set = 0, binding = 9) uniform sampler2DArray railBaseAlbedo;
layout(set = 0, binding = 10) uniform sampler2DArray railBaseNormal;
layout(set = 0, binding = 11) uniform sampler2DArray railBaseSurface;
layout(set = 0, binding = 12) uniform sampler2DArray railHeadAlbedo;
layout(set = 0, binding = 13) uniform sampler2DArray railHeadNormal;
layout(set = 0, binding = 14) uniform sampler2DArray railHeadSurface;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

const int Ballast = 0;
const int Sleepers = 1;
const int BasePlate = 2;
const int RailBase = 3;
const int RailHead = 4;

// How many metres one repeat of each category's textures covers. The ballast's is a trackbed's, one repeat across it: its rusted
// bands, under the rails, lie a quarter of its width apart (25.4%), and the rails' middles 1.51 m.
const float BallastWidth = 1.51 / 0.254;
const float Tile[5] = float[](BallastWidth, 1.0, 0.4, 0.5, 0.3);

// How metallic each is: the rail's running surface bright steel, its sides and the plates rusted, the rest not at all.
const float Metallic[5] = float[](0.0, 0.0, 0.3, 0.3, 1.0);

// A variant (a layer of an array of n) from the piece's number.
float layerOf(float seed, int n)
{
    return float(min(int(seed * float(n)), n - 1));
}

int layers(int category)
{
    return category == Ballast ? textureSize(ballastAlbedo, 0).z : category == Sleepers ? textureSize(sleeperAlbedo, 0).z
        : category == BasePlate ? textureSize(plateAlbedo, 0).z : category == RailBase ? textureSize(railBaseAlbedo, 0).z : textureSize(railHeadAlbedo, 0).z;
}

void readMaps(int category, vec3 uv, vec2 dx, vec2 dy, out vec3 albedo, out vec2 normal, out vec2 surface)
{
    if (category == Ballast)
    {
        albedo = textureGrad(ballastAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(ballastNormal, uv, dx, dy).rg;
        surface = textureGrad(ballastSurface, uv, dx, dy).rg;
    }
    else if (category == Sleepers)
    {
        albedo = textureGrad(sleeperAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(sleeperNormal, uv, dx, dy).rg;
        surface = textureGrad(sleeperSurface, uv, dx, dy).rg;
    }
    else if (category == BasePlate)
    {
        albedo = textureGrad(plateAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(plateNormal, uv, dx, dy).rg;
        surface = textureGrad(plateSurface, uv, dx, dy).rg;
    }
    else if (category == RailBase)
    {
        albedo = textureGrad(railBaseAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(railBaseNormal, uv, dx, dy).rg;
        surface = textureGrad(railBaseSurface, uv, dx, dy).rg;
    }
    else
    {
        albedo = textureGrad(railHeadAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(railHeadNormal, uv, dx, dy).rg;
        surface = textureGrad(railHeadSurface, uv, dx, dy).rg;
    }
}

void main()
{
    int category = int(vMaterial.x + 0.5);
    float seed = vMaterial.y;
    // The ballast's texture across the track (centred on it) and along it; the rest's along and round, each piece's shifted by its
    // number too, so ties of the same wood don't all show the same grain.
    vec2 uv = category == Ballast ? vec2(0.5 + vUv.y / BallastWidth, vUv.x / BallastWidth) : vUv / Tile[category] + seed * 17.0;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 n = normalize(vNormal);

    // The surface's frame from how its place and texture change across the pixel (no tangents stored), and the texture's rate of
    // change for every read: all worked out where every pixel runs, before any branch.
    vec3 dp1 = dFdx(vRelative);
    vec3 dp2 = dFdy(vRelative);
    vec2 duv1 = dFdx(uv);
    vec2 duv2 = dFdy(uv);
    vec3 dp2perp = cross(dp2, n);
    vec3 dp1perp = cross(n, dp1);
    vec3 t = dp2perp * duv1.x + dp1perp * duv2.x;
    vec3 b = dp2perp * duv1.y + dp1perp * duv2.y;
    // (Its scale aside, the frame's divided by how the screen's axes turn against the surface's: only that sign's kept. Vulkan's
    // screen runs down where OpenGL's runs up, so it's mostly negative here; left out, every bump would read as a dent.)
    float scale = inversesqrt(max(max(dot(t, t), dot(b, b)), 1e-12)) * (dot(cross(dp1, dp2), n) < 0.0 ? -1.0 : 1.0);
    t *= scale;
    b *= scale;

    vec3 at = vec3(uv, layerOf(seed, layers(category)));
    vec3 albedo;
    vec2 normal;
    vec2 surface;
    readMaps(category, at, duv1, duv2, albedo, normal, surface);
    // (The normal maps' green points up their images, against the way v runs here.)
    vec2 xy = normal * 2.0 - 1.0;
    vec3 tangentNormal = vec3(xy.x, -xy.y, sqrt(max(1.0 - dot(xy, xy), 0.0)));
    vec3 surfaceNormal = normalize(mat3(t, b, n) * tangentNormal);

    Surface s;
    s.albedo = albedo;
    s.metallic = Metallic[category];
    s.roughness = surface.y;
    s.normal = surfaceNormal;
    s.view = -view;
    s.occlusion = surface.x;
    s.specular = 1.0;

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeSky(s, sun);
    outColor = vec4(applyFog(color, view, dist, pc.camera.y, sun), 1.0);
}
