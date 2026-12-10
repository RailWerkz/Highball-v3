#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;       // along the track, and across it (metres)
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

// TrackTextures, a category at a time (Ballast, Sleepers, BasePlate, RailBase, RailHead, Road, Crossing, Bridges, Lines), three arrays each:
// albedo, normals, and ambient occlusion and roughness (the road paint's: its grime, normals and opacity); a layer for each of its variants.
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
layout(set = 0, binding = 15) uniform sampler2DArray roadAlbedo;
layout(set = 0, binding = 16) uniform sampler2DArray roadNormal;
layout(set = 0, binding = 17) uniform sampler2DArray roadSurface;
layout(set = 0, binding = 18) uniform sampler2DArray crossingAlbedo;
layout(set = 0, binding = 19) uniform sampler2DArray crossingNormal;
layout(set = 0, binding = 20) uniform sampler2DArray crossingSurface;
layout(set = 0, binding = 21) uniform sampler2DArray bridgeAlbedo;
layout(set = 0, binding = 22) uniform sampler2DArray bridgeNormal;
layout(set = 0, binding = 23) uniform sampler2DArray bridgeSurface;
layout(set = 0, binding = 24) uniform sampler2DArray linesAlbedo;
layout(set = 0, binding = 25) uniform sampler2DArray linesNormal;
layout(set = 0, binding = 26) uniform sampler2DArray linesSurface;
layout(set = 0, binding = 27) uniform sampler2DArray utilityAlbedo;
layout(set = 0, binding = 28) uniform sampler2DArray utilityNormal;
layout(set = 0, binding = 29) uniform sampler2DArray utilitySurface;
layout(set = 0, binding = 30) uniform sampler2DArray utilityMetalAlbedo;
layout(set = 0, binding = 31) uniform sampler2DArray utilityMetalNormal;
layout(set = 0, binding = 32) uniform sampler2DArray utilityMetalSurface;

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
const int Painted = 5;
// A grade crossing's road and its panels (CrossingMeshes), after the paints so a painted part keeps its number.
const int Road = 6;
const int Crossing = 7;
// A bridge's concrete and steel (BridgeMeshes).
const int Bridge = 8;
// A road's lines (RoadSection.LineMaterial): its number a sixteenth for each of the paint texture's eight stripes, white then yellow;
// its texture along it in metres and across it from 0 to 1. A stripe's worn paint kept where its opacity is over half, the road seen
// through the rest; its colour the texture's grime on white or yellow.
const int Line = 9;
const float LineRepeat = 2.4;
const float LineBand = 0.46;
const float LineRough = 0.55;
// A utility line's cable (ObjectMeshes.HangWires, through cable.vert): its number its radius; its place along it in metres and across
// it from -1 to 1. Black insulated cable: black, only faintly glossy, its strands wound round it every CableLay showing as faint
// grooves close by, gone once they're nearer than a pixel or so apart.
const int Cable = 10;
const float CableLay = 0.12;
// The lights' and poles' textured parts (ObjectMeshes): their wood and concrete, and their metals (lit as metal); their textures (the
// box projection's) turned a quarter round, so a pole's grain runs up it. A part's number past 2: painted safety yellow over its texture
// (a yard mast's bollards, its plate), the texture's light and dark kept, and lit as paint (not metal).
const int Utility = 11;
const int UtilityMetal = 12;

#include "paints.glsl"

// A lit lens's colour (how bright: atmosphere.glsl's LensGlow).
const vec3 LensColour = vec3(1.0, 0.92, 0.80);

// How many metres one repeat of each category's textures covers. The ballast's is a trackbed's, one repeat across it: its rusted
// bands, under the rails, lie a quarter of its width apart (25.4%), and the rails' middles 1.51 m.
const float BallastWidth = 1.51 / 0.254;
const float Tile[13] = float[](BallastWidth, 1.0, 0.4, 0.5, 0.3, 1.0, 3.5, 2.4, 3.0, LineRepeat, 1.0, 1.5, 1.0);

// Past TieReach (TrackMeshes.TieReach: kept the same) the ties are painted on the ballast instead of drawn: one by one where they're
// still far enough apart on screen to tell (every TieSpacing along each segment from its start, where TrackMesh lays them), as their
// average where they aren't; across its middle as far as their ends. Faded in over the last 20 m before it.
const float TieReach = 300.0;

// The ties' wood and the rail's rusted base shaded a little darker and browner than their textures.
const vec3 TieShade = vec3(0.70, 0.62, 0.55);
const vec3 RailBaseShade = vec3(0.60, 0.50, 0.41);
const float TieSpacing = 0.495;
const float TieHalfWidth = 0.1145;
const float TieHalfLength = 1.2955;

// How metallic each is: the rail's running surface bright steel, its sides and the plates rusted, the rest not at all. And how much of
// its highlights show: the ballast and ties as the terrain's ground (terrain.frag's GroundSpecular: loose stone and weathered wood
// are far bumpier than their maps), the steel all of them.
const float Metallic[13] = float[](0.0, 0.0, 0.3, 0.3, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0);
const float GroundSpecular = 0.25;
const float Specular[13] = float[](GroundSpecular, GroundSpecular, 1.0, 1.0, 1.0, 1.0, 0.5, 0.5, 0.5, 0.5, 0.35, 0.5, 1.0);

// A variant (a layer of an array of n) from the piece's number.
float layerOf(float seed, int n)
{
    return float(min(int(seed * float(n)), n - 1));
}

int layers(int category)
{
    return category == Ballast ? textureSize(ballastAlbedo, 0).z : category == Sleepers ? textureSize(sleeperAlbedo, 0).z
        : category == BasePlate ? textureSize(plateAlbedo, 0).z : category == RailBase ? textureSize(railBaseAlbedo, 0).z
        : category == RailHead ? textureSize(railHeadAlbedo, 0).z : category == Road ? textureSize(roadAlbedo, 0).z
        : category == Crossing ? textureSize(crossingAlbedo, 0).z : category == Bridge ? textureSize(bridgeAlbedo, 0).z
        : category == Line ? textureSize(linesAlbedo, 0).z : category == Utility ? textureSize(utilityAlbedo, 0).z
        : category == UtilityMetal ? textureSize(utilityMetalAlbedo, 0).z : 1;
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
    else if (category == RailHead)
    {
        albedo = textureGrad(railHeadAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(railHeadNormal, uv, dx, dy).rg;
        surface = textureGrad(railHeadSurface, uv, dx, dy).rg;
    }
    else if (category == Road)
    {
        albedo = textureGrad(roadAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(roadNormal, uv, dx, dy).rg;
        surface = textureGrad(roadSurface, uv, dx, dy).rg;
    }
    else if (category == Crossing)
    {
        albedo = textureGrad(crossingAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(crossingNormal, uv, dx, dy).rg;
        surface = textureGrad(crossingSurface, uv, dx, dy).rg;
    }
    else if (category == Bridge)
    {
        albedo = textureGrad(bridgeAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(bridgeNormal, uv, dx, dy).rg;
        surface = textureGrad(bridgeSurface, uv, dx, dy).rg;
    }
    else if (category == Line)
    {
        // (Across, never blurred past an eighth of its stripe, so a line a pixel or two wide far off keeps its paint rather than
        // fading into the dark rows either side and being dropped.)
        vec2 lineDx = vec2(dx.x, clamp(dx.y, -LineBand / 64.0, LineBand / 64.0));
        vec2 lineDy = vec2(dy.x, clamp(dy.y, -LineBand / 64.0, LineBand / 64.0));
        albedo = textureGrad(linesAlbedo, uv, lineDx, lineDy).rgb;
        normal = textureGrad(linesNormal, uv, lineDx, lineDy).rg;
        surface = textureGrad(linesSurface, uv, lineDx, lineDy).rg;
    }
    else if (category == Utility)
    {
        albedo = textureGrad(utilityAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(utilityNormal, uv, dx, dy).rg;
        surface = textureGrad(utilitySurface, uv, dx, dy).rg;
    }
    else if (category == UtilityMetal)
    {
        albedo = textureGrad(utilityMetalAlbedo, uv, dx, dy).rgb;
        normal = textureGrad(utilityMetalNormal, uv, dx, dy).rg;
        surface = textureGrad(utilityMetalSurface, uv, dx, dy).rg;
    }
    else
    {
        // (A paint: flat, its colour and roughness its own.)
        int paint = paintOf(uv.z);
        albedo = PaintColour[paint];
        normal = vec2(0.5);
        surface = vec2(1.0, PaintRough[paint]);
    }
}

void main()
{
    int category = int(vMaterial.x + 0.5);
    float seed = vMaterial.y;
    bool yellow = (category == Utility || category == UtilityMetal) && seed >= 2.0;
    if (yellow)
        seed -= 2.0;
    // The ballast's texture across the track (centred on it) and along it; the rest's along and round, each piece's shifted by its
    // number too, so ties of the same wood don't all show the same grain.
    // A line's along it, and across its stripe (that row of the texture's eight, a little either side of its ragged edges).
    int line = int(seed * 16.0);
    vec2 uv = category == Ballast ? vec2(0.5 + vUv.y / BallastWidth, vUv.x / BallastWidth)
        : category == Line ? vec2(vUv.x / LineRepeat, (float(line % 8) + 0.5 + (vUv.y - 0.5) * LineBand) / 8.0)
        : category == Utility || category == UtilityMetal ? vUv.yx / Tile[category] + seed * 17.0
        : vUv / Tile[category] + seed * 17.0;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (A face seen from behind (a placed model's, drawn both sides) lit on the side seen.)
    vec3 n = normalize(gl_FrontFacing ? vNormal : -vNormal);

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

    float alongPixel = max(fwidth(vUv.x), 1e-4);
    float acrossPixel = max(fwidth(vUv.y), 1e-4);
    vec3 at = vec3(uv, category == Painted ? seed : layerOf(seed, layers(category)));
    vec3 albedo;
    vec2 normal;
    vec2 surface;
    if (category == Cable)
    {
        // (Its strands' grooves, each wound round it, the lay running along it and round it; faded out with distance.)
        float lay = fract(vUv.x / CableLay + vUv.y * 0.25);
        float groove = 1.0 - smoothstep(0.0, 0.2, lay) * smoothstep(1.0, 0.8, lay);
        float near = 1.0 - smoothstep(0.25, 1.0, alongPixel / CableLay * 4.0);
        albedo = vec3(0.004) * (1.0 - 0.5 * groove * near);
        normal = vec2(0.5);
        surface = vec2(1.0, mix(0.6, 0.75, groove * near));
    }
    else
        readMaps(category, at, duv1, duv2, albedo, normal, surface);
    if (category == Sleepers)
        albedo *= TieShade;
    else if (category == RailBase)
        albedo *= RailBaseShade;
    if (yellow)
        albedo = PaintColour[1] * clamp(dot(albedo, vec3(0.2126, 0.7152, 0.0722)) / 0.3, 0.55, 1.25);
    if (category == Line)
    {
        if (surface.x < 0.5)
            discard;
        // (The texture's yellow, darker where its paint's grimy: brightened to fresh paint's, or its brightness on white.)
        albedo = line >= 8 ? albedo * 1.8 : vec3(dot(albedo, vec3(0.2126, 0.7152, 0.0722)) * 3.4);
        surface = vec2(1.0, LineRough);
    }
    float painted = category == Ballast ? smoothstep(TieReach - 20.0, TieReach, dist) : 0.0;
    if (painted > 0.0)
    {
        float apart = abs(fract(vUv.x / TieSpacing) - 0.5) * TieSpacing;
        float oneByOne = clamp((TieHalfWidth - apart) / alongPixel + 0.5, 0.0, 1.0);
        float ties = mix(oneByOne, TieHalfWidth * 2.0 / TieSpacing, smoothstep(0.25, 0.5, alongPixel / TieSpacing));
        float band = clamp((TieHalfLength - abs(vUv.y)) / acrossPixel + 0.5, 0.0, 1.0);
        float k = ties * band * painted;
        albedo = mix(albedo, textureLod(sleeperAlbedo, vec3(0.5, 0.5, 0.0), 16.0).rgb * TieShade, k);
        normal = mix(normal, vec2(0.5), k);
    }
    // (The normal maps' green points up their images, against the way v runs here.)
    vec2 xy = normal * 2.0 - 1.0;
    vec3 tangentNormal = vec3(xy.x, -xy.y, sqrt(max(1.0 - dot(xy, xy), 0.0)));
    vec3 surfaceNormal = normalize(mat3(t, b, n) * tangentNormal);

    Surface s;
    s.albedo = albedo;
    s.metallic = category == Painted ? PaintMetal[paintOf(seed)] : yellow ? 0.0 : Metallic[category];
    s.roughness = surface.y;
    s.normal = surfaceNormal;
    s.view = -view;
    s.occlusion = surface.x * screenOcclusion(vRelative);
    s.specular = Specular[category];

    // (A road's surface, its paint and a crossing's planks: kept plowed.)
    bool road = category == Road || category == Line || category == Crossing;
    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, category == Ballast ? BallastKind : road ? RoadKind : TrackKind, n);

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    // (A lamp's lens lit as the lamps come on, by the sun itself: LocalLights.LampsOn.)
    if (category == Painted && paintOf(seed) == Lens)
        color += LensColour * LensGlow * (1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y));
    color = applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative);
    // (A cable thinner than its pixel, over what's behind as much as it covers: its pipeline blends, what's behind kept by alpha.)
    float cover = category == Cable ? vMaterial.y : 1.0;
    outColor = vec4(color * cover, category == Cable ? 1.0 - cover : 1.0);
}
