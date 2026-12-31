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
    vec4 metresMetal; // z: how it's scattered on a road (readRoad): 0 not at all, 1 turned any way, 2 its grain kept running one way;
                      // w: where its height map is in maps, and its relief (metres) the fraction past that (0: it has none)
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
// Where a pixel covers so much of a line's length (metres) its texture starts to give way to its stripes' own average colour, white and
// yellow, whole, and where it's only that: past there its texture could only be read blurred into the bare rows between its stripes.
const float LineFine = 0.07;
const float LineCoarse = 0.25;
const vec3 LineWhite = vec3(0.70);
const vec3 LineYellow = vec3(0.60, 0.33, 0.007);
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
// A loose stone on the ballast near the camera (stone.vert): of the ballast's material; its number its own; vToe how far across it is.
const int Stone = 14;
// An oil mat's felt (TrackMesh.LayMat): its number how much oil's on it (0 to 2), 4 more on concrete ties, and past that its roll's own;
// its texture along it in ties (TieSpacing each, the middle of one at every whole number; on concrete, CastSpacing, the board it's bolted to) and across from the track's middle, metres. How far out its bolts are (TrackMesh.MatBolts).
const int Mat = 16;
const float MatBolts[4] = float[](0.0, 0.52, 1.0, 1.2);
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

// How many metres one repeat of each category's textures covers. The ballast's makes its stones 2 to 6 cm, as main line ballast is; it's
// laid from the world and hex-tiled, a whole number of the lattice's repeats fitting WorldRenderer.TexturePeriod (6804 m), as 1944 m over
// any whole number does (hex.glsl).
const float BallastRepeat = 2.4;
const float Tile[18] = float[](BallastRepeat, 1.0, 0.4, 0.5, 0.3, 1.0, 3.5, 2.4, 3.0, LineRepeat, 1.0, 1.5, 1.0, 1.0, 0.9, 1.0, 1.5, 12.0);

// Past TieReach (TrackMeshes.TieReach: kept the same) the ties are painted on the ballast instead of drawn: one by one where they're
// still far enough apart on screen to tell (every TieSpacing along each segment from its start, where TrackMesh lays them), as their
// average where they aren't; across its middle as far as their ends. Faded in over the last 20 m before it.
const float TieReach = 1024.0;

// The ties' wood and the rail's rusted base shaded a little darker and browner than their textures.
const vec3 TieShade = vec3(0.70, 0.62, 0.55);
// A wood tie's own tone (its number picks it): most near-black with creosote, some weathered grey, a few newer and browner. The grey
// more at its ends than between the rails, where the oil and brake dust fall. Rust washed out of its plates along the grain, and
// ballast dust in what's low. PlateMiddle, PlateHalf: where they are on it (TrackMesh.RailCentre; fastenings.glb).
const vec3 TieDark = vec3(0.62, 0.60, 0.60);
const vec3 TieGrey = vec3(1.70, 1.76, 1.82);
const vec3 TieNew = vec3(0.98, 0.78, 0.62);
const vec3 TieRust = vec3(0.058, 0.030, 0.018);
const vec3 TieDust = vec3(0.17, 0.15, 0.125);
const float PlateMiddle = 0.7548;
const float PlateHalf = 0.187;
const vec3 RailBaseShade = vec3(0.60, 0.50, 0.41);

// Rail and plates of their own look: the texture's light and dark kept, its red mostly gone under dust and brake grime to a grey-brown,
// more in some stretches than others. (Ones set to a material keep its colour.)
const vec3 SteelDust = vec3(0.108, 0.076, 0.054);

// The rail's section round from its foot's left edge (TrackMesh.RailProfile, metres): to the middle of its top, and how far that is.
// The wheels shine a band along that middle, dull past it. Its steel's brushed grain is drawn out along the rail, read twice at lengths
// that don't divide, so nothing in it's seen to repeat.
const float RailTopMiddle = 0.4234;
const float ShineHalf = 0.024;
const float ShineEdge = 0.010;
const vec2 SteelLong = vec2(5.3, 0.45);
const vec2 SteelShort = vec2(1.9, 0.31);
// The marks on its web (rail_marks_tex.py; no part of their own, read by their use): one side what the mill rolled raised into it, the other
// what's stamped in, each length of rail (TrackIrregularity.RailLength) its own, three times along it. The web's up from WebFrom round the
// section, their middle MarksUp from there; the picture's MarksWide long, its rows MarksRow high, brands in the first half of them.
const int RailMarks = 15;
const float RailLong = 11.887;
const float WebFrom = 0.25804;
const float MarksUp = 0.022;
const float MarksWide = 1.28;
const float MarksRow = 0.04;
const float MarksRows = 32.0;
const float TieSpacing = 0.495;
const float TieHalfWidth = 0.1145;
const float TieHalfLength = 1.2955;
// Concrete ties (TrackMesh.CastShape, CastBed, CastSpacing): their own tone, dulled by the weather; the grime on them, brown between the
// rails and rust run down by them; and as they're painted far off.
const float CastShape = 9.0;
const float CastBed = 8.0;
const float CastSpacing = 0.61;
const vec3 CastShade = vec3(0.80, 0.86, 0.95);
const vec3 CastGrime = vec3(0.115, 0.088, 0.064);
const vec3 CastFar = vec3(0.21, 0.19, 0.165);

// How metallic each is: the rail's running surface bright steel, its sides and the plates rusted, the rest not at all. And how much of
// its highlights show: the ballast and ties as the terrain's ground (terrain.frag's GroundSpecular: loose stone and weathered wood
// are far bumpier than their maps), the steel all of them.
const float Metallic[17] = float[](0.0, 0.0, 0.3, 0.3, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0);
const float GroundSpecular = 0.25;
const float Specular[17] = float[](GroundSpecular, GroundSpecular, 1.0, 1.0, 1.0, 1.0, 0.5, 0.5, 0.5, 0.5, 0.35, 0.5, 1.0, 1.0, GroundSpecular, 1.0, GroundSpecular);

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

// --- The ballast's depth. ---
// Near the camera its height map's traced into along the view, so its stones stand over and hide each other, and towards the sun, so they
// shade each other. BedLow and BedHigh: the heights nearly all its map lies between (its relief is between them). BedFine and BedCoarse:
// how much ground (metres) a pixel covers where the depth starts to flatten out and where it's gone, back to its maps alone.
const float BedLow = 0.42;
const float BedHigh = 0.82;
const float BedFine = 0.010;
const float BedCoarse = 0.024;
// How high its low mounds are (metres) and how far off they still tell.
const float BedMound = 0.06;
const float BedMoundReach = 120.0;

// Smooth noise laid on the world, its cells (metres, a whole number of them in TexturePeriod) told apart by where they truly are.
float bedNoise(vec2 place, vec2 wrap, float cell)
{
    vec2 p = place / cell;
    ivec2 i = ivec2(floor(p)) + ivec2(round(wrap / cell));
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(hash(i), hash(i + ivec2(1, 0)), f.x), mix(hash(i + ivec2(0, 1)), hash(i + ivec2(1, 1)), f.x), f.y);
}

// The same, and how it slopes there (its change a metre, x and z).
vec3 bedNoiseSlope(vec2 place, vec2 wrap, float cell)
{
    vec2 p = place / cell;
    ivec2 i = ivec2(floor(p)) + ivec2(round(wrap / cell));
    vec2 f = fract(p);
    vec2 s = f * f * (3.0 - 2.0 * f), d = 6.0 * f * (1.0 - f) / cell;
    float a = hash(i), b = hash(i + ivec2(1, 0)), c = hash(i + ivec2(0, 1)), e = hash(i + ivec2(1, 1));
    return vec3(mix(mix(a, b, s.x), mix(c, e, s.x), s.y), d.x * mix(b - a, e - c, s.y), d.y * mix(c - a, e - b, s.x));
}

// How high an oil mat's cloth is drawn at a place on it (vUv's, metres) over the mesh it's laid as: pulled down round each bolt and puckered
// out from it, pushed up over the spikes' heads. TieSpacing, the bolts and the spikes as they're laid; far off, drawn level.
float matFolds(vec2 p, float spacing)
{
    float tie = floor(p.x / spacing + 0.5);
    float z = p.x - tie * spacing;
    float h = 0.0;
    // (Only the nearest bolt's: each's reach ends before the next's.)
    float out_ = abs(p.y);
    int k = out_ < 0.26 ? 0 : out_ < 0.76 ? 1 : out_ < 1.1 ? 2 : 3;
    vec2 d = vec2(z, p.y - (p.y < 0.0 ? -MatBolts[k] : MatBolts[k]));
    float away = length(d);
    float reach = k < 2 ? 0.22 : 0.10;
    if (away < reach)
    {
        float round_ = atan(d.x, d.y);
        float turn = hash(ivec2(int(tie), k * 2 + (k > 0 && p.y < 0.0 ? 1 : 0)));
        float folds = sin(round_ * (4.0 + floor(turn * 3.0)) + turn * 40.0) + 0.5 * sin(round_ * 9.0 - turn * 23.0);
        h += folds * 0.0016 * smoothstep(0.026, 0.055, away) * (1.0 - smoothstep(0.05, reach, away)) - 0.005 * exp(-away * away / 0.0011);
    }
    if (spacing > TieSpacing)
        return h;
    vec2 spike = vec2(abs(z) - 0.0445, min(abs(abs(p.y) - 0.670), abs(abs(p.y) - 0.840)));
    return h + 0.006 * exp(-dot(spike, spike) / 0.0005);
}

// How high the stones are (0 to 1 over the relief) moved so far from the pixel's own place (metres), from the map's mip lod.
float bedHeight(int map, Hex h, vec2 move, float lod)
{
    float sum = 0.0, total = 0.0;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            sum += textureLod(maps[nonuniformEXT(map)], h.uv[i] + turned(h.turn[i], move / BallastRepeat), lod).r * h.w[i];
            total += h.w[i];
        }
    return clamp((sum / total - BedLow) / (BedHigh - BedLow), 0.0, 1.0);
}

// Traces the view into the stones: moves the lattice's reads to where it meets them, and gives how high that is and how much of the sun
// gets there past the stones round it. relief: how deep they are there (metres).
void bedTrace(int map, float relief, vec3 view, vec3 n, vec3 sun, inout Hex h, out float height, out float lit)
{
    // (Going down a metre under the surface, how far over the ground the view goes.)
    float facing = max(-dot(view, n), 0.16);
    float lod = max(log2(sqrt(length(h.dx) * length(h.dy)) * float(textureSize(maps[nonuniformEXT(map)], 0).x)), 0.0);
    vec2 way = (view.xz / facing + n.xz) * relief;
    int steps = int(mix(12.0, 4.0, facing));
    float each = 1.0 / float(steps);
    float over = 0.0, under = 1.0;
    for (int k = 1; k < steps; k++)
    {
        float at = float(k) * each;
        if (1.0 - bedHeight(map, h, way * at, lod) <= at)
        {
            under = at;
            break;
        }
        over = at;
    }
    // (Then halved in on: a stone's side is steep, and stopped at a step it shows as a stack of lines.)
    for (int k = 0; k < 3; k++)
    {
        float at = (over + under) * 0.5;
        if (1.0 - bedHeight(map, h, way * at, lod) <= at)
            under = at;
        else
            over = at;
    }
    float at = (over + under) * 0.5;
    vec2 move = way * at;
    height = 1.0 - at;

    lit = 1.0;
    float facingSun = dot(sun, n);
    if (facingSun > 0.0)
    {
        vec2 out_ = (sun.xz / max(facingSun, 0.12) - n.xz) * relief;
        float taller = 0.0;
        for (int k = 1; k <= 4; k++)
        {
            float rise = float(k * k) / 16.0 * (1.0 - height);
            taller = max(taller, bedHeight(map, h, move + out_ * rise, lod) - height - rise - 0.03);
        }
        lit = 1.0 - smoothstep(0.0, 0.16, taller);
    }
    for (int i = 0; i < 3; i++)
        h.uv[i] += turned(h.turn[i], move / BallastRepeat);
}

// The ballast's dirt: brown between the rails and under them with brake dust and mud, more in some stretches; clean grey stone on the
// shoulders. ragged: soft noise 0.9 m across there.
const vec3 BedClean = vec3(1.28, 1.26, 1.22);
const vec3 BedDirty = vec3(0.98, 0.79, 0.61);
vec3 bedDirt(float across, vec2 place, vec2 wrap, float ragged)
{
    float mud = bedNoise(place, wrap, 4.2);
    float dirty = 1.0 - smoothstep(0.70, 1.35, abs(across) + (ragged - 0.5) * 0.6);
    return mix(BedClean, BedDirty, dirty * (0.45 + 0.55 * mud)) * (0.90 + 0.20 * ragged);
}

// --- A road's surface (roads, junctions, lots, crossings, paved track). ---
// A material laid plain shows its repeat across a lot, so one marked for it (Material.xml's Scatter) is hex-tiled as the ground is
// (hex.glsl), and lightened and darkened a little in areas tens of metres across. A look of two materials (Road.Asphalt's) is a mix:
// the first and second in large soft areas, both laid on the same lattice.

// Past this much of a repeat to a pixel its maps are all but their average: laid plain.
const float ScatterReach = 0.25;

// A concrete road's joints (its number's whole part how far apart they are across it, in hundredths of a metre, from where its v is 0:
// Crossings.Joints): sawn across it every SlabLong, and along it between its lanes; JointWide of dark sealant, the slab's edge a little
// dirtier for JointDirt either side; each slab a shade of its own. Gone to the slabs' average once they're a few pixels across.
const float SlabLong = 4.572;
const float JointWide = 0.012;
const float JointDirt = 0.10;

void joint(vec2 metres, vec2 pixel, float apart, float seed, inout vec3 albedo, inout vec2 surface)
{
    vec2 slab = vec2(SlabLong, apart);
    vec2 at = metres / slab;
    vec2 off = abs(fract(at + 0.5) - 0.5) * slab;
    vec2 cut = clamp((JointWide * 0.5 - off) / pixel + 0.5, 0.0, 1.0) * min(JointWide / pixel, vec2(1.0));
    vec2 dirt = (1.0 - smoothstep(vec2(JointWide * 0.5), vec2(JointDirt) + pixel, off)) * min(JointDirt / pixel, vec2(1.0));
    ivec2 id = ivec2(floor(at)) + int(seed * 4096.0) * ivec2(7, 13);
    float near = 1.0 - smoothstep(0.1, 0.35, max(pixel.x / slab.x, pixel.y / slab.y));
    albedo *= 1.0 + (hash(id) - 0.5) * 0.14 * near;
    albedo *= 1.0 - 0.10 * max(dirt.x, dirt.y);
    float k = max(cut.x, cut.y);
    albedo = mix(albedo, vec3(0.030, 0.029, 0.027), k * 0.85);
    surface.y = mix(surface.y, 0.75, k);
}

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

}

// --- An asphalt road's wear. ---
// How worn it is and how wide its lanes are come in its number's whole part (Crossings.Laid: a thousand for each step of wear, 1 new, 2 worn and
// 3 old, and its lanes' width in hundredths of a metre, 0 where it has none: a lot); how far in from its edge a place is in vToe, below
// zero (Crossings.ByEdge). What runs across country (the cracks of Road.Wear's map, where each kind of damage comes and goes) is laid
// on the world, so it carries on from piece to piece and over junctions; what the paver and the patching crew did, along the road.
const int Wear = 17;
const float EdgeReach = 12.0;
// Past this much ground to a pixel (metres) its cracks are gone; its patches told till PatchReach.
const float CrackReach = 0.10;
const float PatchReach = 0.6;
const vec3 CrackDark = vec3(0.010, 0.010, 0.010);
const vec3 TarDark = vec3(0.016, 0.016, 0.017);
const vec3 EdgeDust = vec3(0.185, 0.165, 0.135);
// Its patches: at most one in each square of a grid, so long along it and a lane across.
const float PatchCell = 7.0;
const float PatchLane = 3.6;
// The cracks across it, one to a length at most, and the joints its paver left across it.
const float AcrossCell = 5.5;
const float PaverCell = 21.0;

// How much of a pixel a line so far off, so wide, covers.
float lineCover(float off, float wide, float pixel)
{
    return clamp((wide * 0.5 - abs(off)) / pixel + 0.5, 0.0, 1.0) * min(wide / pixel, 1.0);
}

void wearRoad(float wear, float lane, float edge, vec2 metres, vec2 pixels, vec2 dx, vec2 dy, float seed, inout vec3 albedo, inout vec2 normal, inout vec2 surface)
{
    float old = clamp(wear - 2.0, 0.0, 1.0);
    vec2 world = vRelative.xz + pc.camera.xz;
    float pixel = max(pixels.x, pixels.y);
    int piece = int(seed * 4096.0);

    // (New: black still, whole and clean, only the seams between its lanes showing, tight.)
    if (wear < 1.5)
    {
        albedo = dot(albedo, StoneLuma) * vec3(0.56, 0.56, 0.58);
        if (lane > 0.0 && pixel < CrackReach)
        {
            float tight = metres.y - 0.24;
            tight -= round(tight / lane) * lane;
            albedo = mix(albedo, CrackDark, lineCover(tight, 0.006, pixels.y) * 0.5 * (1.0 - smoothstep(CrackReach * 0.4, CrackReach, pixel)));
        }
        return;
    }

    // (Bleached: greyer and paler, more of it here than there.)
    float grey = dot(albedo, StoneLuma);
    float bleached = mix(0.25, 0.75, old) * (0.6 + 0.8 * noise(world / 7.0 + 3.0));
    albedo = mix(albedo, grey * vec3(1.20, 1.18, 1.12), bleached);

    // (A square patch: newer, darker and finer, sealed round.)
    float patched = 0.0;
    if (pixel < PatchReach)
    {
        vec2 size = vec2(PatchCell, lane > 0.0 ? lane : PatchLane);
        vec2 cell = floor(metres / size);
        ivec2 id = ivec2(cell) + piece * ivec2(7, 13);
        if (hash(id) < mix(0.07, 0.16, old))
        {
            vec2 half_ = vec2(mix(0.4, 1.5, hash(id + ivec2(3, -61))), mix(0.35, 0.8, hash(id + ivec2(53, 5))));
            vec2 room = size * 0.5 - half_ - 0.15;
            vec2 off = metres - (cell + 0.5) * size - (vec2(hash(id + ivec2(11, 91)), hash(id + ivec2(-37, 23))) * 2.0 - 1.0) * room;
            vec2 in_ = half_ - abs(off);
            vec2 cover = clamp(in_ / pixels + 0.5, 0.0, 1.0);
            patched = cover.x * cover.y;
            float sealed = max(lineCover(in_.x, 0.022, pixels.x) * cover.y, lineCover(in_.y, 0.022, pixels.y) * cover.x);
            float tone = mix(0.42, 0.72, hash(id + ivec2(-9, 17)));
            albedo = mix(albedo, grey * tone * vec3(1.0, 1.0, 1.02), patched);
            albedo = mix(albedo, TarDark, sealed * 0.75);
            surface.y = mix(surface.y, surface.y * 0.94, patched);
        }
    }

    // (Dirt washed in over its edge, thinning inward in tongues; its grain still showing through.)
    if (edge < 1.6)
    {
        float reach = mix(0.45, 0.95, old) * (0.25 + 1.4 * noise(world / 1.9 + 11.0));
        float dust = (1.0 - smoothstep(-0.15, reach, edge + (noise(world / 0.35) - 0.5) * 0.35 + (noise(world / 0.07) - 0.5) * 0.12)) * mix(0.55, 0.75, old);
        albedo = mix(albedo, EdgeDust * clamp(grey / 0.075, 0.45, 1.5), dust);
        surface.y = mix(surface.y, 0.95, dust);
        patched *= 1.0 - dust;
    }

    if (pixel >= CrackReach)
        return;
    float near = 1.0 - smoothstep(CrackReach * 0.4, CrackReach, pixel);
    float open = 0.0, tar = 0.0;

    // (The world's own wander, for what bends: slow, quicker and quick, about its middle.)
    float wander = (noise(world / 1.9) - 0.5) * 1.0 + (noise(world / 0.55 + 5.0) - 0.5) * 0.28 + (noise(world / 0.13 + 9.0) - 0.5) * 0.07;

    // (Its map's: more of them the older it is and nearer its edge, in some stretches and not others.)
    int map = int(lists[looks[Wear].x]);
    if (infos[map].tintLoaded.w > 0.5)
    {
        vec3 cracks = textureGrad(maps[nonuniformEXT(map * 3)], world / 12.0, dx / 12.0, dy / 12.0).rgb;
        float byEdge = 1.0 - smoothstep(0.3, 1.5, edge);
        float much = mix(0.36, 0.62, old) + (noise(world / 11.0 + 21.0) - 0.5) * mix(0.7, 0.9, old) + byEdge * mix(0.25, 0.45, old);
        float shown = smoothstep(1.0 - much, 1.08 - much, sqrt(cracks.b));
        open = min(cracks.r * 1.5, 1.0) * shown;
        tar = min(cracks.g * 1.3, 1.0) * shown;
    }

    // (One that follows its edge, a foot or two in.)
    if (edge < 1.5)
    {
        float at = 0.52 + wander * 0.42;
        float runs = smoothstep(mix(0.46, 0.32, old), mix(0.52, 0.38, old), noise(world / 8.0 + 41.0));
        open = max(open, lineCover(edge - at, 0.013, pixel) * runs);
    }

    if (lane > 0.0)
    {
        // (Across it, from somewhere to somewhere, some of them sealed.)
        float across = floor(metres.x / AcrossCell);
        ivec2 id = ivec2(int(across), 71) + piece * ivec2(5, 3);
        if (hash(id) < mix(0.42, 0.72, old))
        {
            float off = metres.x - (across + 0.5) * AcrossCell - (hash(id + ivec2(0, 7)) - 0.5) * 1.6 - wander * 1.1;
            float reach = mix(1.2, 5.0, hash(id + ivec2(0, 11)));
            float left = reach - abs(metres.y - (hash(id + ivec2(0, 19)) - 0.5) * lane * 2.0);
            float thin = clamp(left / 0.8, 0.0, 1.0);
            if (hash(id + ivec2(0, 23)) < 0.35)
                tar = max(tar, lineCover(off, 0.034 * thin, pixels.x) * step(0.001, thin));
            else
                open = max(open, lineCover(off, 0.012 * thin, pixels.x) * step(0.001, thin));
        }

        // (Its paver's seams: between lanes, a little to one side of the paint, opened here and there; and straight across, sealed.)
        float seam = metres.y - 0.24;
        seam -= round(seam / lane) * lane;
        float opened = smoothstep(0.35, 0.55, noise(vec2(metres.x / 3.0, seed * 91.0 + floor((metres.y - 0.24) / lane + 0.5))));
        open = max(open, lineCover(seam + wander * 0.02, mix(0.006, 0.010, old), pixels.y) * mix(0.35, 1.0, opened));
        float joint_ = floor(metres.x / PaverCell);
        ivec2 its = ivec2(int(joint_), -29) + piece * ivec2(3, 11);
        if (hash(its) < mix(0.35, 0.8, old))
            tar = max(tar, lineCover(metres.x - (joint_ + 0.2 + 0.6 * hash(its + ivec2(0, 3))) * PaverCell + wander * 0.03, 0.020, pixels.x) * 0.85);
    }

    // (A patch laid over what was there before.)
    open *= near * (1.0 - patched);
    tar *= near * (1.0 - patched * 0.9);
    albedo = mix(albedo, CrackDark, open * 0.9);
    surface.x *= 1.0 - open * 0.6;
    albedo = mix(albedo, TarDark, tar * 0.9);
    surface.y = mix(surface.y, 0.55, tar);
    normal = mix(normal, vec2(0.5), tar * 0.8);
}

// --- A crossing's panels (CrossingMeshes.Panels). ---
// Timber (its number's whole part a thousand and its boards' width in millimetres): boards along the track, each its own piece of
// wood and its own shade, their butts staggered, bolted down with lag screws. Concrete (its whole part its panel's length in hundredths): each
// panel cast in a steel frame, its corners' lifting holes, dirty round its edges. Its texture's 0 at a panel's first corner.
const float BoardLong = 4.88;
const float BoardGap = 0.009;

void crossingPanel(vec2 metres, vec2 pixels, vec2 dx, vec2 dy, float laid, float seed, int material, bool top, out vec3 albedo, out vec2 normal, out vec2 surface)
{
    vec2 world = vRelative.xz + pc.camera.xz;
    int piece = int(seed * 4096.0);
    bool timber = laid >= 1000.0;
    float repeat = max(infos[material].metresMetal.x, 0.1);
    if (!timber)
    {
        vec2 lift = vec2(hash(ivec2(piece, 3)), hash(ivec2(piece, 5)));
        readMaps(Crossing, material, metres / repeat + lift, dx / repeat, dy / repeat, albedo, normal, surface);
        albedo *= vec3(0.74, 0.76, 0.74) * (0.84 + 0.28 * hash(ivec2(piece, 9)));
        if (!top)
            return;
        float end = min(metres.x, laid * 0.01 - metres.x);
        float framed = lineCover(end, 0.016, pixels.x);
        float dirt = 1.0 - smoothstep(0.0, 0.22 + 0.18 * noise(world / 0.4), end + (noise(world / 0.11) - 0.5) * 0.1);
        float stain = smoothstep(0.45, 0.8, noise(world / 0.8 + 3.0) * 0.7 + noise(world / 0.21) * 0.3);
        albedo *= 1.0 - 0.32 * dirt - 0.16 * stain;
        albedo = mix(albedo, vec3(0.085, 0.052, 0.034) * (0.7 + 0.6 * noise(world / 0.05)), framed * 0.9);
        return;
    }

    float board = max((laid - 1000.0) * 0.001, 0.05);
    float row = floor(metres.y / board);
    int id = piece + int(row) * 37;
    float along = metres.x + hash(ivec2(id, 2)) * BoardLong + 100.0 * BoardLong;
    float butt = floor(along / BoardLong);
    ivec2 which = ivec2(id, int(butt));
    vec2 in_ = vec2(along - butt * BoardLong, metres.y - row * board);
    // (Each cut from its own place in the wood, one in two the other way round.)
    float way = hash(which + ivec2(5, 1)) < 0.5 ? 1.0 : -1.0;
    vec2 at = vec2(in_.x * way, top ? in_.y : metres.y) / repeat + vec2(hash(which), hash(which + ivec2(9, 4)));
    readMaps(Crossing, material, at, vec2(dx.x * way, dx.y) / repeat, vec2(dy.x * way, dy.y) / repeat, albedo, normal, surface);
    normal.x = way > 0.0 ? normal.x : 1.0 - normal.x;
    float grey = dot(albedo, StoneLuma);
    albedo = mix(albedo, grey * vec3(1.10, 1.0, 0.88), 0.35) * mix(0.42, 0.80, hash(which + ivec2(-3, 8)));
    if (!top)
        return;
    vec2 off = min(in_, vec2(BoardLong, board) - in_);
    // (Road dirt trodden into it, most along its gaps.)
    float dusty = 0.18 + 0.35 * noise(world / 0.7 + 13.0) + 0.3 * (1.0 - smoothstep(0.0, 0.05, off.y));
    albedo = mix(albedo, EdgeDust * 0.45 * clamp(grey / 0.12, 0.4, 1.5), dusty * 0.6);
    surface.y = mix(surface.y, 0.95, dusty * 0.5);
    float gap = max(lineCover(off.x, BoardGap, pixels.x), lineCover(off.y, BoardGap, pixels.y));
    albedo = mix(albedo, vec3(0.010), gap * 0.92);
    surface.x *= 1.0 - 0.7 * gap;
    // (The lag screws: two across a board every so often and by its ends, countersunk, their heads rusty.)
    if (pixels.x < 0.02)
    {
        float every = (BoardLong - 0.36) / 4.0;
        float k = clamp(round((in_.x - 0.18) / every), 0.0, 4.0);
        vec2 to = vec2(in_.x - 0.18 - k * every, off.y - min(0.055, board * 0.25));
        float far = length(to), soft = max(pixels.x, pixels.y) * 0.7;
        albedo = mix(albedo, vec3(0.012), (1.0 - smoothstep(0.021 - soft, 0.021 + soft, far)) * 0.85);
        albedo = mix(albedo, vec3(0.034, 0.024, 0.019), 1.0 - smoothstep(0.014 - soft, 0.014 + soft, far));
    }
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
    float joints = category == Road ? floor(seed) : 0.0;
    seed -= joints;
    // The ballast's texture is laid from the world; the rest's along and round, each piece's shifted by its
    // number too, so ties of the same wood don't all show the same grain.
    // A line's along it, and across its stripe (that row of the texture's eight, a little either side of its ragged edges).
    // (A line's wear: its whole part; asphalt's, a thousand for each step: Crossings.Wear.)
    float worn = category == Line ? floor(seed) : 0.0;
    seed -= worn;
    float lane = 0.0;
    if (joints >= 1000.0)
    {
        worn = floor(joints / 1000.0);
        lane = (joints - worn * 1000.0) * 0.01;
        joints = 0.0;
    }
    int line = int(seed * 16.0);
    float oil = 0.0;
    bool ground = false;
    bool concrete = category == Sleepers && vToe > CastShape - 0.5; // (concrete ties, or the bed under them)
    if (category == Ballast)
    {
        oil = floor(seed);
        seed = fract(seed);
        concrete = oil >= CastBed - 0.5;
        if (concrete)
            oil -= CastBed;
        ground = oil >= GroundBed - 0.5;
        if (ground)
            oil -= GroundBed;
    }
    vec2 place = pc.texOrigin.xz + vRelative.xz;
    vec2 wrap = pc.camera.xz - pc.texOrigin.xz;
    vec2 uv = category == Ballast ? place / BallastRepeat
        : category == Line ? vec2(vUv.x / LineRepeat, (float(line % 8) + 0.5 + (vUv.y - 0.5) * LineBand) / 8.0)
        : category == Utility || category == UtilityMetal ? vUv.yx / Tile[category] + seed * 17.0
        : vUv / Tile[category == RailHead ? RailBase : category] + seed * 17.0;
    // (A wood tie's texture as large as it really is; its number moves it along and round, so none shows another's grain.)
    if (category == Sleepers && vToe != 0.0)
        uv = vUv / max(infos[materialOf(Sleepers, look, seed)].metresMetal.x, 0.1) + vec2(seed * 17.0, seed * 131.0);
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (A face seen from behind (a placed model's, drawn both sides) lit on the side seen.)
    vec3 n = normalize(gl_FrontFacing ? vNormal : -vNormal);

    // The surface's frame from how its place and texture change across the pixel (no tangents stored), and the texture's rate of
    // change for every read: all worked out where every pixel runs, before any branch.
    vec3 dp1 = dFdx(vRelative);
    vec3 dp2 = dFdy(vRelative);
    // (The ballast's from the point's own change: its place in the world is wrapped.)
    vec2 duv1 = category == Ballast ? dp1.xz / BallastRepeat : dFdx(uv);
    vec2 duv2 = category == Ballast ? dp2.xz / BallastRepeat : dFdy(uv);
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
    vec2 metresDx = dFdx(vUv), metresDy = dFdy(vUv);
    int material = category == Painted || category == Cable ? 0 : materialOf(category == RailHead ? RailBase : category == Stone ? Ballast : category, look, category == Stone ? 0.5 : seed);
    vec2 at = category == Painted ? vec2(seed, 0.0) : uv;
    vec3 albedo;
    vec2 normal;
    vec2 surface;
    float bedLit = 1.0;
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
    else if (category == Crossing && infos[material].tintLoaded.w > 0.5)
        crossingPanel(vUv, vec2(alongPixel, acrossPixel), metresDx, metresDy, floor(vMaterial.y), fract(vMaterial.y), material, n.y > 0.7, albedo, normal, surface);
    else if (category == Line && alongPixel >= LineCoarse)
    {
        // (Its own colour, below: no texture read.)
        albedo = vec3(0.0);
        normal = vec2(0.5);
        surface = vec2(1.0);
    }
    else if (category == Ballast && infos[material].tintLoaded.w > 0.5)
    {
        Hex h = hexAt(uv, wrap / BallastRepeat, duv1, duv2);
        // (Its patches met more sharply than the ground's: two layers of stones seen through each other look like neither, and most
        // pixels then read one patch alone.)
        h.w = h.w * h.w * h.w;
        h.w /= h.w.x + h.w.y + h.w.z;
        float relief = fract(infos[material].metresMetal.w) * (1.0 - smoothstep(BedFine, BedCoarse, sqrt(length(dp1) * length(dp2))));
        float height = 1.0;
        if (relief > 0.0005)
            bedTrace(int(infos[material].metresMetal.w), relief, view, n, pc.sun.xyz, h, height, bedLit);
        readScattered(material, h, albedo, normal, surface);
        // (Down between the stones, less of the sky.)
        surface.x *= mix(1.0, smoothstep(0.0, 0.75, height), 0.6 * clamp(relief / 0.03, 0.0, 1.0));
    }
    else if (category == Road)
    {
        readRoad(look, seed, uv, duv1, duv2, albedo, normal, surface);
        if (joints > 0.0)
            joint(vUv, vec2(alongPixel, acrossPixel), joints * 0.01, seed, albedo, surface);
        if (worn > 0.5 && vToe <= 0.0)
            wearRoad(worn, lane, vToe < 0.0 ? EdgeReach * (1.0 + vToe) : EdgeReach, vUv, vec2(alongPixel, acrossPixel), dp1.xz, dp2.xz, seed, albedo, normal, surface);
        // (Asphalt's broken face (RoadLips.Broken): the dark of its binder, its stones showing in it.)
        if (vToe > 0.9)
        {
            float stones = smoothstep(0.62, 0.8, noise(vUv * 75.0)) * (1.0 - smoothstep(0.004, 0.02, max(alongPixel, acrossPixel)));
            albedo *= 0.45 + 0.7 * stones;
            surface = vec2(surface.x * 0.75, 0.92);
        }
        // (Gravel against asphalt's edge (RoadLips.GravelIn, GravelOut): greyed by it, thinning to loose stones at its foot.)
        else if (vToe > 0.0)
        {
            float loose = noise(vUv * 11.0) * 0.45 + noise(vUv * 34.0 + 5.3) * 0.55;
            if (smoothstep(0.30, 0.82, vToe) > loose * 1.15 + 0.08)
                discard;
            albedo = mix(albedo, dot(albedo, StoneLuma) * vec3(1.05, 1.0, 0.93), 0.6) * 0.62;
        }
    }
    else
        readMaps(category, material, at, duv1, duv2, albedo, normal, surface);
    float shine = 0.0;
    if (category == RailHead || category == RailBase || category == BasePlate)
    {
        // (A head's own maps are its polished steel; past the shine it's as its sides are.)
        vec3 steel = vec3(0.0);
        float steelRough = 0.0;
        if (category == RailHead)
        {
            vec2 a = vUv / SteelLong, c = vUv / SteelShort;
            vec3 a0, c0;
            vec2 n0, s0, s1;
            int polished = materialOf(RailHead, 0, 0.0);
            readMaps(RailHead, polished, a, metresDx / SteelLong, metresDy / SteelLong, a0, n0, s0);
            readMaps(RailHead, polished, c, metresDx / SteelShort, metresDy / SteelShort, c0, n0, s1);
            // (How worn, by how far along the track it is, so nothing changes where one segment meets the next: the band wanders a little and dulls and brightens over some metres.)
            float worn = noise(vec2(vUv.x / 7.0, 0.5));
            float across = abs(vUv.y - RailTopMiddle + (noise(vec2(vUv.x / 2.3, 5.5)) - 0.5) * 0.006);
            shine = 1.0 - smoothstep(ShineHalf - ShineEdge * 0.5, ShineHalf + ShineEdge * 0.5, across);
            steel = (a0 + c0) * 0.5 * vec3(1.76, 1.68, 1.58) * mix(0.82, 1.0, worn);
            steelRough = clamp((s0.y + s1.y) * 0.5, 0.0, 1.0) * 0.25 + mix(0.30, 0.22, worn);
        }
        if (look == 0)
        {
            float average = infos[material].tintLoaded.w > 0.5
                ? dot(textureLod(maps[nonuniformEXT(material * 3)], vec2(0.5), 16.0).rgb * infos[material].tintLoaded.rgb, StoneLuma) : 0.25;
            float dusty = 0.72 + 0.23 * noise(vec2(vUv.x / 4.0, 3.7));
            albedo = mix(albedo * RailBaseShade, SteelDust * mix(1.0, dot(albedo, StoneLuma) / max(average, 1e-3), 0.7), dusty);
            surface.y = max(surface.y, 0.78);
        }
        else if (category != BasePlate)
            albedo *= RailBaseShade;
        // (The fastenings: each tie's a little lighter or darker than the next's, pitted in patches; the spikes and anchors darker, less
        // dusted than the plates they stand on; a joint's gap black.)
        if (category == BasePlate)
        {
            float pits = noise(vUv * 60.0 + seed * 91.0);
            albedo *= (0.62 + 0.38 * fract(seed * 77.7)) * (0.72 + 0.4 * pits) * (vToe > 1.5 ? 0.72 : 1.0);
            albedo = mix(albedo, dot(albedo, StoneLuma) * vec3(1.14, 0.99, 0.84), 0.55);
            surface.y = clamp(surface.y + 0.12 * (pits - 0.5), 0.6, 1.0);
            int piece = int(vToe + 0.5);
            if (piece == 12)
                albedo = vec3(0.003);
            // (A frog's casting (TurnoutMesh.CastSteel): grey steel, rust and grime over it in patches.)
            else if (vToe > 0.2 && vToe < 0.8)
            {
                float rust = smoothstep(0.35, 0.75, noise(vUv * 9.0 + 3.1) * 0.7 + pits * 0.3);
                albedo = mix(vec3(0.115, 0.108, 0.098), vec3(0.085, 0.060, 0.043), rust * 0.75) * (0.72 + 0.4 * pits);
                surface.y = 0.55 + 0.2 * rust;
                // (A switch point's slide plate's riser (TurnoutMesh.Greased): slid smooth, black with old grease, bare here and there.)
                if (vToe > 0.6)
                {
                    float bare = smoothstep(0.55, 0.8, noise(vUv * vec2(14.0, 60.0) + 7.7));
                    albedo = mix(vec3(0.022, 0.019, 0.016), vec3(0.085, 0.080, 0.073), bare * 0.7) * (0.8 + 0.3 * pits);
                    surface.y = mix(0.36, 0.45, bare);
                }
            }
            // (A concrete tie's: its insulators nylon gone tan, its pads rubber.)
            else if (piece == 15)
                albedo = vec3(0.30, 0.25, 0.18) * (0.55 + 0.45 * pits);
            else if (piece == 16)
                albedo = vec3(0.018);
            // (An oil mat's bolt and washer: zinc, dulled, rusting through in patches.)
            else if (piece == 18)
            {
                float rust = smoothstep(0.45, 0.75, noise(vUv * 70.0 + seed * 53.0) * 0.6 + 0.4 * noise(vUv * 23.0 + seed * 11.0) + 0.25 * (fract(seed * 19.3) - 0.5));
                albedo = mix(vec3(0.115, 0.112, 0.106), vec3(0.060, 0.033, 0.021), rust) * (0.75 + 0.35 * pits);
                surface.y = mix(0.52, 0.85, rust);
            }
        }
        // (Darkest down on its foot, where the grime lies.)
        if (category != BasePlate)
            albedo *= mix(0.68, 1.0, smoothstep(0.05, 0.12, min(vUv.y - 0.1524, 2.0 * RailTopMiddle - 0.1524 - vUv.y)));
        float up = min(vUv.y, 2.0 * RailTopMiddle - vUv.y) - WebFrom - MarksUp;
        if (category == RailBase && abs(up) < MarksRow * 0.5 && alongPixel < 0.02 && looks[RailMarks].y > 0u)
        {
            int marks = materialOf(RailMarks, 0, 0.0);
            // (Seen from its own side, each reads left to right. The right rail's lengths start half a one on from the left's.)
            float side = vUv.y < RailTopMiddle ? 1.0 : -1.0;
            float other = vToe > 0.2 ? 1.0 : 0.0;
            float lengths = vUv.x / RailLong - 0.5 * other;
            float rail = floor(lengths) * 2.0 + other;
            float pick = min(hash(ivec2(int(rail), 71)), 0.999);
            bool brand = (hash(ivec2(int(rail), 72)) < 0.5) == (side > 0.0);
            float x = side * (fract(lengths * 3.0) - (brand ? 0.5 : 0.36)) * RailLong / 3.0;
            if (abs(x) < MarksWide * 0.5 && infos[marks].tintLoaded.w > 0.5)
            {
                float row = floor(pick * MarksRows * 0.5) + (brand ? 0.0 : MarksRows * 0.5);
                vec2 markUv = vec2(x / MarksWide + 0.5, (row + 0.5 - up / MarksRow) / MarksRows);
                vec2 mdx = metresDx * vec2(side, -side) / MarksWide, mdy = metresDy * vec2(side, -side) / MarksWide;
                albedo *= textureGrad(maps[nonuniformEXT(marks * 3)], markUv, mdx, mdy).r * 2.0;
                normal += (textureGrad(maps[nonuniformEXT(marks * 3 + 1)], markUv, mdx, mdy).rg - 0.5) * vec2(side, -side);
                surface.x *= textureGrad(maps[nonuniformEXT(marks * 3 + 2)], markUv, mdx, mdy).r;
            }
        }
        albedo = mix(albedo, steel, shine);
        surface = mix(surface, vec2(1.0, steelRough), shine);
        normal = mix(normal, vec2(0.5), shine * 0.9);
    }
    // (Each tie a little lighter or darker and warmer or greyer than the next, by its number, so no two neighbours match.)
    if (category == Sleepers && concrete)
    {
        // (Cast all alike, then each weathered its own way: grime worked into it between the rails and by them, thinned out in streaks where
        // the rain's run it off, its low middle holding more of it.)
        float tone = fract(seed * 53.17), other = fract(seed * 211.3);
        float across = abs(vUv.x);
        albedo *= CastShade * mix(vec3(0.80, 0.81, 0.84), vec3(1.08, 1.05, 1.0), tone);
        float patchy = noise(vec2(vUv.x * 4.0 + seed * 91.0, vUv.y * 7.0));
        float streak = noise(vec2(vUv.x * 34.0 + seed * 37.0, vUv.y * 5.0));
        float between = 1.0 - smoothstep(0.50, 1.05, across);
        float low = 1.0 - smoothstep(0.20, 0.50, across);
        float grime = (0.20 + 0.40 * between + 0.14 * low) * (0.35 + 1.1 * patchy) * (0.6 + 0.8 * other) + 0.16 * streak;
        float away = max(abs(across - PlateMiddle) - 0.11, 0.0);
        grime += (1.0 - smoothstep(0.0, 0.16 + 0.10 * streak, away)) * (0.34 + 0.36 * patchy);
        // (And where it goes down into the stones, their dust.)
        grime += 0.35 * smoothstep(0.085, 0.125, abs(vUv.y)) * (0.5 + 0.5 * patchy);
        albedo = mix(albedo, CastGrime * (0.8 + 0.5 * streak), clamp(grime, 0.0, 0.85));
        surface.y = max(surface.y, 0.8);
    }
    else if (category == Sleepers && vToe != 0.0)
    {
        float tone = fract(seed * 53.17), other = fract(seed * 211.3);
        float across = abs(vUv.x);
        bool timber = vToe < 0.0;
        float patchy = noise(vec2(vUv.x * 2.7 + seed * 91.0, vUv.y * 14.0));
        float grey = smoothstep(0.55, 1.0, tone) * (timber ? 0.7 : mix(0.55, 1.0, smoothstep(0.45, 1.15, across))) * (0.7 + 0.6 * patchy);
        vec3 shade = mix(TieDark * (0.8 + 0.45 * other), TieGrey, clamp(grey, 0.0, 1.0));
        if (abs(vToe) > 7.5)
            shade = TieNew * (0.85 + 0.3 * other);
        albedo *= TieShade * shade;
        float low = 1.0 - surface.x;
        float dust = clamp(low * 0.9 + 0.55 * smoothstep(0.62, 0.95, noise(vec2(vUv.x * 5.0 - seed * 57.0, vUv.y * 9.0))), 0.0, 0.6) * fract(seed * 17.9);
        albedo = mix(albedo, TieDust, dust * (1.0 - 0.75 * smoothstep(0.75, 1.0, low)));
        if (!timber)
        {
            // (In streaks, as the grain takes it: read long along the tie and fine across it.)
            float streak = noise(vec2(vUv.x * 6.0 + seed * 37.0, vUv.y * 85.0));
            float away = max(abs(across - PlateMiddle) - PlateHalf, 0.0);
            float rust = smoothstep(0.05 + 0.22 * streak * (0.4 + other), 0.0, away) * (0.30 + 0.45 * streak);
            albedo = mix(albedo, TieRust * (0.6 + 0.8 * streak), rust);
        }
    }
    else if (category == Sleepers)
        albedo *= TieShade * mix(vec3(0.86, 0.88, 0.92), vec3(1.10, 1.06, 1.0), fract(seed * 53.17));
    // (An oil mat: the felt; its puckers and the long loose folds in it; dust where it sags and rust run from its bolts; and the oil it's
    // soaked up, spread out from the middle in patches, matted dark and wet, standing on it in the worst.)
    vec3 folds = vec3(0.0);
    float soaked = 0.0;
    if (category == Mat)
    {
        float grease = floor(vMaterial.y);
        float spacing = grease > 3.5 ? CastSpacing : TieSpacing;
        grease -= grease > 3.5 ? 4.0 : 0.0;
        float across = abs(vUv.y);
        float pixel = max(alongPixel, acrossPixel);
        float near = 1.0 - smoothstep(0.006, 0.03, pixel);
        float low = 0.0;
        vec3 broad = bedNoiseSlope(place, wrap, 0.28), small = bedNoiseSlope(place, wrap, 0.07);
        if (near > 0.0)
        {
            const float Step = 0.004;
            float here = matFolds(vUv, spacing);
            low = clamp(-here / 0.005, 0.0, 1.0) * near;
            folds = (t * (matFolds(vUv + vec2(Step, 0.0), spacing) - here) + b * (matFolds(vUv + vec2(0.0, Step), spacing) - here)) / Step;
            vec2 loose = (broad.yz + 0.35 * small.yz) * 0.010;
            folds = (folds + vec3(loose.x, 0.0, loose.y)) * near;
        }

        float z = (fract(vUv.x / spacing + 0.5) - 0.5) * spacing;
        float patches = 0.55 * bedNoise(place, wrap, 0.9) + 0.30 * broad.x + 0.15 * mix(0.5, small.x, 1.0 - smoothstep(0.03, 0.08, pixel));
        albedo *= (0.85 + 0.35 * patches) * (0.82 + 0.36 * fract(vMaterial.y));
        // (Dust: most in the sags and out past the rails, off where it's walked and wet.)
        float dusty = clamp((0.16 + 0.26 * smoothstep(0.08, 0.22, abs(z)) + 0.10 * smoothstep(0.7, 1.1, across)) * (0.35 + 0.65 * smoothstep(0.25, 0.80, 1.0 - patches)), 0.0, 0.42);
        albedo = mix(albedo, TieDust * (0.42 + 0.4 * surface.x), dusty);
        float bolt = 1.0;
        for (int k = 0; k < 4; k++)
            bolt = min(bolt, length(vec2(z, across - MatBolts[k])));
        float run = 1.0 - smoothstep(0.028, 0.055 + 0.06 * small.x, bolt);
        albedo = mix(albedo, TieRust * 1.3, 0.55 * run * near);
        surface.x *= 1.0 - 0.5 * low;
        if (grease > 0.5)
        {
            float middle = exp(-across * across / 0.16);
            float much = patches + (grease > 1.5 ? 0.04 + 0.26 * middle : -0.12 + 0.24 * middle);
            // (Drips by themselves too, past the patches.)
            float drips = smoothstep(0.80, 0.90, bedNoise(place + 3.1 + small.yz * 0.0011 + broad.yz * 0.006, wrap, 0.07)) * smoothstep(0.25, 0.5, much) * (1.0 - smoothstep(0.02, 0.05, pixel));
            float damp = max(smoothstep(0.42, 0.62, much), drips * 0.8);
            soaked = max(smoothstep(0.52, 0.60, much), drips);
            float pool = smoothstep(0.76, 0.86, much);
            albedo = mix(albedo, albedo * vec3(0.55, 0.50, 0.45), damp);
            albedo = mix(albedo, vec3(0.0075, 0.0062, 0.0050) + albedo * 0.12, soaked * 0.9);
            normal = mix(normal, vec2(0.5), soaked * mix(0.35, 0.9, pool));
            surface.y = mix(surface.y, mix(0.48, 0.16, pool), soaked);
        }
    }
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
    float mound = category == Ballast || category == Stone ? bedNoise(place, wrap, 0.9) : 0.0;
    vec3 dirt = category == Ballast || category == Stone ? bedDirt(category == Stone ? vToe : vUv.y, place, wrap, mound) : vec3(1.0);
    albedo *= dirt;
    if (category == Stone)
    {
        // (One stone, not the picture of many: mostly the ballast's own average, each its own shade of it, a few much paler.)
        vec3 average = infos[material].tintLoaded.w > 0.5 ? textureLod(maps[nonuniformEXT(material * 3)], vec2(0.5), 16.0).rgb * infos[material].tintLoaded.rgb : vec3(0.25);
        float shade = 1.0 + 0.75 * seed + 1.1 * smoothstep(0.93, 1.0, seed);
        albedo = mix(albedo, average * dirt, 0.5) * shade * mix(vec3(1.06, 1.0, 0.92), vec3(0.99, 1.0, 1.0), fract(seed * 31.7));
        normal = mix(normal, vec2(0.5), 0.5);
        surface = vec2(1.0, max(surface.y, 0.75));
    }
    if (yellow)
        albedo = PaintColour[1] * clamp(dot(albedo, vec3(0.2126, 0.7152, 0.0722)) / 0.3, 0.55, 1.25);
    if (category == Line)
    {
        float far = smoothstep(LineFine, LineCoarse, alongPixel);
        // (Worn: chipped off in flakes, more of it the older the road.)
        float chips = noise(vRelative.xz * 9.0 + pc.camera.xz * 9.0) * 0.45 + noise((vRelative.xz + pc.camera.xz) * 34.0) * 0.55;
        float gone = worn < 1.5 ? 0.0 : smoothstep(worn > 2.5 ? 0.60 : 0.72, worn > 2.5 ? 0.66 : 0.78, chips);
        // (New: whole, its stripe's chips painted in.)
        bool whole = worn > 0.5 && worn < 1.5;
        if (whole)
            far = max(far, 0.8);
        if (surface.x - gone + far * 1.5 < 0.5)
            discard;
        // (The texture's yellow, darker where its paint's grimy: brightened to fresh paint's, or its brightness on white.)
        albedo = line >= 8 ? albedo * 1.8 : vec3(dot(albedo, vec3(0.2126, 0.7152, 0.0722)) * 3.4);
        albedo = mix(albedo, line >= 8 ? LineYellow : LineWhite, far);
        // (And faded: greyer, dirt in it.)
        if (worn > 1.5)
            albedo = mix(albedo, vec3(dot(albedo, StoneLuma)) * vec3(1.0, 0.95, 0.85), worn > 2.5 ? 0.35 : 0.18) * (worn > 2.5 ? 0.55 : 0.70);
        normal = mix(normal, vec2(0.5), far);
        surface = vec2(1.0, LineRough);
    }
    float painted = category == Ballast ? smoothstep(TieReach - 20.0, TieReach, dist) : 0.0;
    if (painted > 0.0)
    {
        float spacing = concrete ? CastSpacing : TieSpacing;
        float apart = abs(fract(vUv.x / spacing) - 0.5) * spacing;
        float oneByOne = clamp((TieHalfWidth - apart) / alongPixel + 0.5, 0.0, 1.0);
        float ties = mix(oneByOne, TieHalfWidth * 2.0 / spacing, smoothstep(0.25, 0.5, alongPixel / spacing));
        float band = clamp((TieHalfLength - abs(vUv.y)) / acrossPixel + 0.5, 0.0, 1.0);
        float k = ties * band * painted;
        int tie = materialOf(Sleepers, 0, 0.0);
        vec3 tieColour = infos[tie].tintLoaded.w > 0.5 ? textureLod(maps[nonuniformEXT(tie * 3)], vec2(0.5), 16.0).rgb * infos[tie].tintLoaded.rgb : vec3(0.25);
        albedo = mix(albedo, concrete ? CastFar : tieColour * TieShade, k);
        normal = mix(normal, vec2(0.5), k);
    }
    // (The normal maps' green points up their images, against the way v runs here.)
    vec2 xy = normal * 2.0 - 1.0;
    vec3 tangentNormal = vec3(xy.x, -xy.y, sqrt(max(1.0 - dot(xy, xy), 0.0)));
    vec3 surfaceNormal = normalize(mat3(t, b, n) * tangentNormal);
    surfaceNormal = normalize(surfaceNormal - folds);
    if (category == Ballast && dist < BedMoundReach)
    {
        // (Its top never quite level: low mounds and hollows.)
        const float Apart = 0.12;
        vec2 slope = vec2(bedNoise(place + vec2(Apart, 0.0), wrap, 0.9), bedNoise(place + vec2(0.0, Apart), wrap, 0.9)) - mound;
        surfaceNormal = normalize(surfaceNormal - vec3(slope.x, 0.0, slope.y) * (BedMound / Apart) * (1.0 - dist / BedMoundReach));
    }

    Surface s;
    s.albedo = albedo;
    s.metallic = category == Painted ? PaintMetal[paintOf(seed)] : yellow ? 0.0 : category == RailHead ? mix(Metallic[RailBase], 1.0, shine) : Metallic[category];
    if (look == 0 && (category == RailHead || category == RailBase || category == BasePlate))
        s.metallic = shine;
    s.roughness = surface.y;
    s.normal = surfaceNormal;
    s.view = -view;
    s.occlusion = surface.x * screenOcclusion(vRelative);
    s.specular = mix(Specular[category], 0.8, soaked);

    // (A road's surface, its paint and a crossing's planks: kept plowed.)
    bool road = category == Road || category == Line || category == Crossing;
    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, category == Ballast || category == Stone ? BallastKind : road ? RoadKind : TrackKind, n);

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun) * trackShadow(vRelative, n, sun, category == Ballast || category == Sleepers || category == Stone || category == Mat) * bedLit) + shadeAmbient(s, sun, vRelative) + shadeLocalLights(s, vRelative);
    // (A lamp's lens lit as the lamps come on, by the sun itself: LocalLights.LampsOn.)
    if (category == Painted && paintOf(seed) == Lens)
        color += LensColour * LensGlow * (1.0 - smoothstep(LampSwitchSine - 0.009, LampSwitchSine + 0.009, sky.realSun.y));
    color = applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative);
    // (A cable thinner than its pixel, over what's behind as much as it covers: its pipeline blends, what's behind kept by alpha.)
    float cover = category == Cable ? vMaterial.y : 1.0;
    outColor = vec4(color * cover, category == Cable ? 1.0 - cover : 1.0);
}
