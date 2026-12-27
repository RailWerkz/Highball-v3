#version 450
#extension GL_EXT_nonuniform_qualifier : require
#include "atmosphere.glsl"
#include "noise.glsl"
#include "hex.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;       // along the track, and across it (metres)
layout(location = 3) flat in vec2 vMaterial;
layout(location = 4) in float vToe;     // a ground bed's: where across from its nearer toe (track.vert)
layout(location = 0) out vec4 outColor;

// The material library (MaterialTextures): every loaded material's maps, three each (albedo, normals, and ambient occlusion and
// roughness: a road line's grime, normals and opacity), at 3 x its id; each look's materials (where in the list, how many: the parts' own
// looks first, at their numbers); the list; and each material's tint, whether it's loaded, how far a repeat covers and whether it's metal.
layout(set = 0, binding = 0) uniform sampler2D maps[];
layout(set = 0, binding = 1, std430) readonly buffer Looks { uvec2 looks[]; };
layout(set = 0, binding = 2, std430) readonly buffer Lists { uint lists[]; };
struct MaterialInfo
{
    vec4 tintLoaded;
    vec4 metresMetal; // z: how it's scattered on a road (readRoad): 0 not at all, 1 turned any way, 2 its grain kept running one way
};
layout(set = 0, binding = 3, std430) readonly buffer Infos { MaterialInfo infos[]; };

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
// The oil and grime dropped between the rails (the Track.Oil use: no mesh of its own, drawn over the ballast where a track's Oil is set:
// TrackLook): its number in the ballast's whole numbers, 1 light, 2 heavy. Down the middle and over the ties' ends inside the rails,
// in blotches (the oil's own colour, read very large), heaviest in the middle.
const int Oil = 13;
const float OilBand = 0.80;
// How much darker than its texture the oil's drawn.
const float OilDarken = 0.6;

#include "paints.glsl"

// A lit lens's colour (how bright: atmosphere.glsl's LensGlow).
const vec3 LensColour = vec3(1.0, 0.92, 0.80);

// A bed on the ground (TrackMesh.GroundBed: its number past its oil's) runs into the ground's own dirt at its toes, the way height-blended
// terrain splats do (Mishkinis 2013): no fade, but each of its stones kept while it stands taller than the dirt's coming up round it, so
// low down the dirt fills between them and only their tops show, and past its toe, over its spill (TrackMesh.Spill: kept the same), a
// thinning scatter of loose stones over the formation. Where it's dropped, the ground drawn under it shows: its dirt, its light, its
// snow, exactly. ToeReach (TrackMesh's, kept the same) is how far up its side vToe runs; ToeBand how far up the dirt reaches between its
// stones; the edge made ragged by the world's own noise (0.9 m and 0.27 m across), so it never runs straight. The lowest stones dusty.
const float GroundBed = 4.0;
const float Spill = 0.75;
const float ToeReach = 0.95;
const float ToeBand = 0.3;
const vec3 FoulTint = vec3(0.74, 0.66, 0.56);
const vec3 StoneLuma = vec3(0.2126, 0.7152, 0.0722);

float hash12(vec2 p)
{
    vec3 q = fract(vec3(p.xyx) * 0.1031);
    q += dot(q, q.yzx + 33.33);
    return fract((q.x + q.y) * q.z);
}

float valueNoise(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash12(i), hash12(i + vec2(1.0, 0.0)), f.x), mix(hash12(i + vec2(0.0, 1.0)), hash12(i + vec2(1.0, 1.0)), f.x), f.y);
}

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

// A material code's part and look (MaterialLibrary.Code): look 0 the part's own.
const int Parts = 32;

// The material of a look a piece picks by its number (from 0 to 1) among the look's.
int materialOf(int part, int look, float seed)
{
    uvec2 l = looks[look == 0 ? part : look];
    int pick = min(int(seed * float(l.y)), int(l.y) - 1);
    return int(lists[l.x + uint(max(pick, 0))]);
}

void readMaps(int part, int material, vec2 uv, vec2 dx, vec2 dy, out vec3 albedo, out vec2 normal, out vec2 surface)
{
    if (part == Painted)
    {
        // (A paint: flat, its colour and roughness its own.)
        int paint = paintOf(uv.x);
        albedo = PaintColour[paint];
        normal = vec2(0.5);
        surface = vec2(1.0, PaintRough[paint]);
        return;
    }
    MaterialInfo info = infos[material];
    if (info.tintLoaded.w < 0.5)
    {
        // (Not loaded yet.)
        albedo = vec3(0.25);
        normal = vec2(0.5);
        surface = vec2(1.0, 0.8);
        return;
    }
    if (part == Line)
    {
        // (Across, never blurred past an eighth of its stripe, so a line a pixel or two wide far off keeps its paint rather than
        // fading into the dark rows either side and being dropped.)
        dx = vec2(dx.x, clamp(dx.y, -LineBand / 64.0, LineBand / 64.0));
        dy = vec2(dy.x, clamp(dy.y, -LineBand / 64.0, LineBand / 64.0));
    }
    int at = material * 3;
    albedo = textureGrad(maps[nonuniformEXT(at)], uv, dx, dy).rgb * info.tintLoaded.rgb;
    normal = textureGrad(maps[nonuniformEXT(at + 1)], uv, dx, dy).rg;
    surface = textureGrad(maps[nonuniformEXT(at + 2)], uv, dx, dy).rg;
}

// --- A road's surface (roads, junctions, lots, crossings, paved track). ---
// A material laid plain shows its repeat across a lot, so one marked for it (Material.xml's Scatter) is hex-tiled as the ground is
// (hex.glsl), and lightened and darkened a little in areas tens of metres across. A look of three materials (Road.Asphalt's) is a mix:
// the first and second in large soft areas, both laid on the same lattice, and the third's repairs set in here and there, whole.

// Past this much of a repeat to a pixel its maps are all but their average: laid plain.
const float ScatterReach = 0.25;

// The repairs: one to some of the squares of a grid along the road (RepairCell metres, RepairChance of them), each one of the third
// material's own patches (where it is on the map, its clean margin and all: left, top, right, bottom), faded in over that margin so it's
// never cut through; a repeat of it covering RepairMetres, a quarter turned at random.
const float RepairCell = 8.0;
const float RepairChance = 0.3;
const float RepairMetres = 7.0;
const float RepairMargin = 0.02;
const vec4 Repairs[3] = vec4[](vec4(0.493, 0.087, 0.663, 0.280), vec4(0.672, 0.052, 0.847, 0.523), vec4(0.227, 0.080, 0.423, 0.465));

// A normal map's xy as read, turned back from a read that was turned (its green up the image, against v).
vec2 unturned(vec2 cs, vec2 n)
{
    n.y = -n.y;
    vec2 v = vec2(cs.x * n.x + cs.y * n.y, -cs.y * n.x + cs.x * n.y);
    return vec2(v.x, -v.y);
}

void readScattered(int material, Hex h, out vec3 albedo, out vec2 normal, out vec2 surface)
{
    albedo = vec3(0.0);
    normal = vec2(0.0);
    surface = vec2(0.0);
    float total = 0.0;
    int at = material * 3;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            vec2 dx = turned(h.turn[i], h.dx), dy = turned(h.turn[i], h.dy);
            albedo += textureGrad(maps[nonuniformEXT(at)], h.uv[i], dx, dy).rgb * h.w[i];
            normal += unturned(h.turn[i], textureGrad(maps[nonuniformEXT(at + 1)], h.uv[i], dx, dy).rg * 2.0 - 1.0) * h.w[i];
            surface += textureGrad(maps[nonuniformEXT(at + 2)], h.uv[i], dx, dy).rg * h.w[i];
            total += h.w[i];
        }
    albedo *= infos[material].tintLoaded.rgb / total;
    normal = normal / total * 0.5 + 0.5;
    surface /= total;
}

void readRoad(int look, float seed, vec2 uv, vec2 dx, vec2 dy, out vec3 albedo, out vec2 normal, out vec2 surface)
{
    uvec2 l = looks[look == 0 ? Road : look];
    int first = int(lists[l.x]);
    float scatter = infos[first].metresMetal.z;
    if (scatter < 0.5 || infos[first].tintLoaded.w < 0.5)
    {
        readMaps(Road, first, uv, dx, dy, albedo, normal, surface);
        return;
    }
    float pixel = sqrt(length(dx) * length(dy));
    Hex h = hexPlain(uv, dx, dy);
    if (pixel < ScatterReach)
        h = hexAt(uv, vec2(0.0), dx, dy, scatter > 1.5);
    vec2 world = vRelative.xz + pc.camera.xz;

    float other = 0.0;
    int second = first;
    if (l.y >= 2u)
    {
        second = int(lists[l.x + 1u]);
        if (infos[second].tintLoaded.w > 0.5)
            other = smoothstep(0.42, 0.58, noise(world / 24.0) * 0.75 + noise(world / 5.5 + 31.0) * 0.25);
    }
    if (other < 1.0)
        readScattered(first, h, albedo, normal, surface);
    if (other > 0.0)
    {
        vec3 a;
        vec2 n, s;
        readScattered(second, h, a, n, s);
        albedo = other < 1.0 ? mix(albedo, a, other) : a;
        normal = other < 1.0 ? mix(normal, n, other) : n;
        surface = other < 1.0 ? mix(surface, s, other) : s;
    }

    // (Tens of metres across, the smaller scale's lattice turned against the larger's.)
    vec2 across = vec2(0.8 * world.x - 0.6 * world.y, 0.6 * world.x + 0.8 * world.y);
    albedo *= 1.0 + 0.22 * (noise(world / 37.0 + 7.0) - 0.5) + 0.12 * (noise(across / 11.0) - 0.5);

    if (l.y < 3u || pixel >= ScatterReach)
        return;
    int third = int(lists[l.x + 2u]);
    if (infos[third].tintLoaded.w < 0.5)
        return;
    vec2 metres = uv * Tile[Road];
    vec2 cell = floor(metres / RepairCell);
    ivec2 id = ivec2(cell) + int(seed * 4096.0) * ivec2(7, 13);
    if (hash(id) >= RepairChance)
        return;
    vec4 box = Repairs[min(int(hash(id + ivec2(53, 5)) * 3.0), 2)];
    vec2 middle = (cell + 0.25 + 0.5 * vec2(hash(id + ivec2(11, 91)), hash(id + ivec2(-37, 23)))) * RepairCell;
    vec2 turn = hash(id + ivec2(3, -61)) < 0.5 ? vec2(1.0, 0.0) : vec2(0.0, 1.0);
    vec2 at = (box.xy + box.zw) * 0.5 + turned(turn, metres - middle) / RepairMetres;
    vec2 inside = min(at - box.xy, box.zw - at);
    float k = smoothstep(0.0, RepairMargin, min(inside.x, inside.y));
    if (k <= 0.0)
        return;
    float scale = Tile[Road] / RepairMetres;
    vec3 a;
    vec2 n, s;
    readMaps(Road, third, at, turned(turn, dx) * scale, turned(turn, dy) * scale, a, n, s);
    albedo = mix(albedo, a, k);
    normal = mix(normal, unturned(turn, n * 2.0 - 1.0) * 0.5 + 0.5, k);
    surface = mix(surface, s, k);
}

void main()
{
    int code = int(vMaterial.x + 0.5);
    int category = code % Parts;
    int look = code / Parts;
    float seed = vMaterial.y;
    bool yellow = (category == Utility || category == UtilityMetal) && seed >= 2.0;
    if (yellow)
        seed -= 2.0;
    // The ballast's texture across the track (centred on it) and along it; the rest's along and round, each piece's shifted by its
    // number too, so ties of the same wood don't all show the same grain.
    // A line's along it, and across its stripe (that row of the texture's eight, a little either side of its ragged edges).
    int line = int(seed * 16.0);
    float oil = 0.0;
    bool ground = false;
    if (category == Ballast)
    {
        oil = floor(seed);
        seed = fract(seed);
        ground = oil >= GroundBed - 0.5;
        if (ground)
            oil -= GroundBed;
    }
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
    int material = category == Painted || category == Cable ? 0 : materialOf(category, look, seed);
    vec2 at = category == Painted ? vec2(seed, 0.0) : uv;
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
    else if (category == Road)
        readRoad(look, seed, uv, duv1, duv2, albedo, normal, surface);
    else
        readMaps(category, material, at, duv1, duv2, albedo, normal, surface);
    // (Each tie a little lighter or darker and warmer or greyer than the next, by its number, so no two neighbours match.)
    if (category == Sleepers)
        albedo *= TieShade * mix(vec3(0.86, 0.88, 0.92), vec3(1.10, 1.06, 1.0), fract(seed * 53.17));
    else if (category == RailBase)
        albedo *= RailBaseShade;
    if (oil > 0.0)
    {
        int stain = materialOf(Oil, 0, 0.0);
        if (infos[stain].tintLoaded.w > 0.5)
        {
            float metres = infos[stain].metresMetal.x;
            vec2 oilUv = vUv / metres;
            vec2 odx = dFdx(oilUv), ody = dFdy(oilUv);
            vec3 oilAlbedo = textureGrad(maps[nonuniformEXT(stain * 3)], oilUv, odx, ody).rgb * infos[stain].tintLoaded.rgb * OilDarken;
            vec2 oilNormal = textureGrad(maps[nonuniformEXT(stain * 3 + 1)], oilUv, odx, ody).rg;
            vec2 oilSurface = textureGrad(maps[nonuniformEXT(stain * 3 + 2)], oilUv, odx, ody).rg;
            // (Blotches: the oil's colour read eight times as large, its mid tones spread to all or none.)
            float blotch = dot(textureGrad(maps[nonuniformEXT(stain * 3)], oilUv * 0.125 + 0.37, odx * 0.125, ody * 0.125).rgb, vec3(0.333));
            float across = abs(vUv.y);
            float band = 1.0 - smoothstep(OilBand * 0.55, OilBand, across);
            float amount = oil >= 2.0 ? 1.0 : 0.75;
            float k = band * amount * smoothstep(0.08, 0.2, blotch + 0.18 * (1.0 - across / OilBand));
            albedo = mix(albedo, oilAlbedo, k);
            normal = mix(normal, oilNormal, k * 0.6);
            surface = mix(surface, oilSurface, k);
        }
    }
    // (A ground bed's toe: its stones kept as tall as the dirt rising round them, the rest left to the ground under it; Mishkinis above.)
    float toeIn = mix(-Spill, ToeReach, vToe);
    if (ground && toeIn < ToeBand + 0.3)
    {
        vec2 world = vRelative.xz + pc.camera.xz;
        float ragged = (valueNoise(world / 0.9) - 0.5) * 0.35 + (valueNoise(world / 0.27 + 17.0) - 0.5) * 0.15;
        float kept = smoothstep(-Spill * 0.95, ToeBand, toeIn + ragged);
        // (Each stone's height from its texture: its tops open and light, its gaps occluded and dark. Far off, read from small mips, every
        // place near the average, so the edge settles to a ragged line.)
        float average = infos[material].tintLoaded.w > 0.5
            ? dot(textureLod(maps[nonuniformEXT(material * 3)], vec2(0.5), 16.0).rgb * infos[material].tintLoaded.rgb, StoneLuma) : 0.25;
        float stone = clamp((0.5 * surface.x + 0.5 * dot(albedo, StoneLuma) / max(average, 1e-3) - 0.45) / 0.85, 0.0, 1.0);
        if (stone + kept < 1.0)
            discard;
        float dusty = (1.0 - smoothstep(-0.3, ToeBand + 0.15, toeIn)) * (1.0 - 0.6 * stone);
        albedo = mix(albedo, albedo * FoulTint, dusty);
    }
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
        int tie = materialOf(Sleepers, 0, 0.0);
        vec3 tieColour = infos[tie].tintLoaded.w > 0.5 ? textureLod(maps[nonuniformEXT(tie * 3)], vec2(0.5), 16.0).rgb * infos[tie].tintLoaded.rgb : vec3(0.25);
        albedo = mix(albedo, tieColour * TieShade, k);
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
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeAmbient(s, sun, vRelative) + shadeLocalLights(s, vRelative);
    // (A lamp's lens lit as the lamps come on, by the sun itself: LocalLights.LampsOn.)
    if (category == Painted && paintOf(seed) == Lens)
        color += LensColour * LensGlow * (1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y));
    color = applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative);
    // (A cable thinner than its pixel, over what's behind as much as it covers: its pipeline blends, what's behind kept by alpha.)
    float cover = category == Cable ? vMaterial.y : 1.0;
    outColor = vec4(color * cover, category == Cable ? 1.0 - cover : 1.0);
}
