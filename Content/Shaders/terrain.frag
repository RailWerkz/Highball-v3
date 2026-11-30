#version 450
#include "atmosphere.glsl"
#include "noise.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#define LIGHT_SET 4
#include "lights.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 0) out vec4 outColor;

// GroundTextures, in its order: each map an array with a layer for each material (its Materials' order).
layout(set = 0, binding = 0) uniform sampler2DArray albedoMaps;
layout(set = 0, binding = 1) uniform sampler2DArray normalMaps;
layout(set = 0, binding = 2) uniform sampler2DArray surfaceMaps; // ambient occlusion in red, roughness in green
layout(set = 0, binding = 3) uniform sampler2DArray heightMaps;
// fbm (noise.glsl's) that repeats every NoisePeriod cells, two unlike ones in red and green (GroundTextures.BroadNoise).
layout(set = 0, binding = 4) uniform sampler2D broadNoise;
// The land cover's splats (TerrainCover): the tile the window's centred on, whether the vegetation's heatmap is shown, then which layer each tile of the window is (its low 16
// bits, its splat's; its high 16, its paint's; 0: none), and every layer's cells,
// SplatCells a side, rows north to south, two words each: the ground's colour (square-rooted, in RGB; tree canopy in A) and how much of
// each texture (grass, bare earth, water).
layout(std430, set = 3, binding = 0) readonly buffer CoverTiles { uint coverTile[]; };
layout(std430, set = 3, binding = 1) readonly buffer CoverCells { uint coverCell[]; };
// The edits of tiles edited in the editor (TileEdits.Pack): PaintCells a side, rows north to south, two words each: how much of it is
// grass, dirt, cliff and bare, then sand, what vegetation's painted (0: the cover's own, untouched), how thick it is, and how much its
// heights are shaped.
layout(std430, set = 3, binding = 2) readonly buffer PaintCellsBuffer { uint paintCell[]; };
const int CoverWindow = 256;
const int SplatCells = 128;
const float SplatCell = 16.0; // metres
const int PaintCells = 1024;
const float PaintCell = 2.0; // metres
const float TileSize = 2048.0;

// Which layers a tile of the window has (its word: the splat's in the low 16 bits, the paint's in the high), the tile given as cells
// of a grid of a side cells a tile; 0 off the window.
uint windowWord(ivec2 c, int side, out ivec2 l)
{
    ivec2 t = ivec2(floor(vec2(c) / float(side)));
    // (The window's centred on the tile in its first two words; its tiles follow.)
    ivec2 centre = ivec2(int(coverTile[0]), int(coverTile[1]));
    ivec2 w = ivec2(t.x - centre.x + CoverWindow / 2, -t.y - 1 - centre.y + CoverWindow / 2);
    l = c - t * side;
    if (w.x < 0 || w.y < 0 || w.x >= CoverWindow || w.y >= CoverWindow)
        return 0u;
    return coverTile[3 + w.y * CoverWindow + w.x];
}

// An edits cell (cells east, and south, from the origin): its five materials (grass, dirt, cliff, bare in a; sand in b.x), how much of
// it has vegetation painted (1 or 0) and how thick (in b.y, b.z), and how much its heights are shaped (b.w); zeros where nothing's
// edited.
void paintCellAt(ivec2 c, out vec4 a, out vec4 b)
{
    ivec2 l;
    uint layer = windowWord(c, PaintCells, l) >> 16;
    a = vec4(0.0);
    b = vec4(0.0);
    if (layer == 0u)
        return;
    uint at = ((layer - 1u) * uint(PaintCells * PaintCells) + uint(l.y * PaintCells + l.x)) * 2u;
    a = unpackUnorm4x8(paintCell[at]);
    uint second = paintCell[at + 1u];
    uint kind = (second >> 8) & 0xFFu;
    float density = float((second >> 16) & 0xFFu) / 255.0;
    b = vec4(float(second & 0xFFu) / 255.0, kind != 0u ? 1.0 : 0.0, kind != 0u ? density : 0.0, float(second >> 24) / 255.0);
}

// The edits at a place (world metres), blended between the four cells round it: as paintCellAt's; how much of it is painted, all told.
float paintAt(vec2 p, out vec4 a, out vec4 b)
{
    vec2 q = p / PaintCell - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    a = vec4(0.0);
    b = vec4(0.0);
    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        vec4 ca, cb;
        paintCellAt(c + o, ca, cb);
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        a += ca * w;
        b += cb * w;
    }
    return dot(a, vec4(1.0)) + b.x;
}

// A cell of the splats (cells east, and south, from the origin), if its tile has one.
bool splatAt(ivec2 c, out vec4 cover, out vec4 materials)
{
    ivec2 l;
    uint layer = windowWord(c, SplatCells, l) & 0xFFFFu;
    cover = vec4(0.0);
    materials = vec4(0.0);
    if (layer == 0u)
        return false;
    uint at = ((layer - 1u) * uint(SplatCells * SplatCells) + uint(l.y * SplatCells + l.x)) * 2u;
    cover = unpackUnorm4x8(coverCell[at]);
    cover.rgb *= cover.rgb;
    materials = unpackUnorm4x8(coverCell[at + 1u]);
    return true;
}

// The ground's colour and textures at a place (world metres: x east, z south), blended between the four cells round it. Where the
// four are in one tile (all but a cell's width along its edges) its slot's looked up once and the four read from it straight.
void groundAt(vec2 p, out vec4 cover, out vec4 materials)
{
    vec2 q = p / SplatCell - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    cover = vec4(0.0);
    materials = vec4(0.0);
    float total = 0.0;
    ivec2 inTile = c - ivec2(floor(vec2(c) / float(SplatCells))) * SplatCells;
    if (inTile.x < SplatCells - 1 && inTile.y < SplatCells - 1)
    {
        ivec2 l;
        uint layer = windowWord(c, SplatCells, l) & 0xFFFFu;
        if (layer != 0u)
        {
            uint base = (layer - 1u) * uint(SplatCells * SplatCells);
            for (int k = 0; k < 4; k++)
            {
                ivec2 o = ivec2(k & 1, k >> 1);
                uint at = (base + uint((l.y + o.y) * SplatCells + l.x + o.x)) * 2u;
                vec4 cc = unpackUnorm4x8(coverCell[at]);
                cc.rgb *= cc.rgb;
                float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
                cover += cc * w;
                materials += unpackUnorm4x8(coverCell[at + 1u]) * w;
            }
            return;
        }
    }

    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        vec4 cc, mm;
        if (!splatAt(c + o, cc, mm))
            continue;
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        cover += cc * w;
        materials += mm * w;
        total += w;
    }
    if (total > 1e-4)
    {
        cover /= total;
        materials /= total;
    }
    else
    {
        cover = vec4(0.078, 0.100, 0.044, 0.0); // grassland
        materials = vec4(1.0, 0.0, 0.0, 0.0);
    }
}

const int Grass = 0;
const int Earth = 1;
const int Cliff = 2;
const int Desert = 3;
const int Beach = 4;
const float NoisePeriod = 32.0;

// fbm for the broad patterns, read rather than worked out: one read for twenty hashes, its mips fading the finer octaves out with
// distance as fbm does by hand.
float broad(vec2 p)
{
    return texture(broadNoise, p / NoisePeriod).r;
}

// The other one, turned, for patterns fine enough that a repeat could line up with the first's.
float broad2(vec2 p)
{
    return texture(broadNoise, mat2(0.8, 0.6, -0.6, 0.8) * p / NoisePeriod).g;
}

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 texOrigin; // the camera's x, z wrapped to the texture period, exact (see WorldRenderer.TexturePeriod)
} pc;

// How many metres one repeat of each texture covers. Each is sampled again much larger too, so the repeats don't
// line up into a grid.
const float GrassTile = 4.0;
const float EarthTile = 6.0;
const float CliffTile = 9.0;
const float DesertTile = 12.0;
const float BeachTile = 7.0;
const float Second = 5.4; // 27/5: with the 3-4-5 Turn, a whole number of repeats fits WorldRenderer.TexturePeriod, so its wrap leaves no seam

// A material weighing less than this isn't read at all: most of the ground is one or two of them, and these reads are most of its cost.
// The GPU works out each read's blur from the pixels beside it, which may have skipped it, but only where it weighs next to nothing.
// (Giving it the blur with textureGrad instead is safe, but costs all of what skipping saves.)
const float Unused = 0.001;

const mat2 Turn = mat2(0.8, 0.6, -0.6, 0.8);

// A detail map's colour over its average (its last, 1 x 1 mip): around 1, to multiply the land cover's colour by.

// A material's average colour (its albedo's last mip).
vec3 averageOf(int layer)
{
    return max(textureLod(albedoMaps, vec3(0.5, 0.5, layer), 16.0).rgb, vec3(0.01));
}
vec3 detail(int layer, vec2 uv)
{
    vec3 average = max(textureLod(albedoMaps, vec3(0.5, 0.5, layer), 16.0).rgb, vec3(0.01));
    return texture(albedoMaps, vec3(uv, layer)).rgb / average;
}

// How much a scale of a texture is worth reading, by how much of its repeat a pixel covers (pixel, in metres): once a pixel is past
// a twelfth of a repeat the GPU reads it from a 16 x 16 mip or smaller, near enough its average (1 for detail, flat for relief),
// so it fades to that and isn't read at all. Most of the ground in a wide view is that far off, and these reads are most of
// what it costs. (Where it's skipped the pixels beside one still reading it are weighted to nothing, as with Unused.)
float worth(float tile, float pixel)
{
    return 1.0 - smoothstep(tile / 32.0, tile / 12.0, pixel);
}

// --- Hex tiling (after Mikkelsen 2022, "Practical Real-Time Hex-Tiling", as SmartImposter lays its ground; MIT). ---
// The near scale of grass, earth and desert is read three times, from the corners of the triangle of a lattice it stands in,
// each corner its own random turn and offset of the map, blended by how near it is (sharpened, so the blend doesn't wash the
// grain out). No two neighbouring patches show the same part of the map the same way round, so no repeat ever lines up.
//
// The lattice is a triangle one squashed a little (HexSkew 8/7, not 2/sqrt 3) so it fits WorldRenderer.TexturePeriod a whole
// number of times for every tile here (4, 6 and 12 m at HexRate 2): where the texture coordinates wrap, its corners land on
// corners again, and their randoms are taken from where they are in the world (worked out exactly, in whole corners), so
// nothing jumps when the camera crosses a wrap.
const float HexRate = 2.0;
const float HexSkew = 8.0 / 7.0;
const float HexSharp = 5.0;

struct Hex
{
    vec2 uv[3];
    vec2 turn[3]; // each corner's cos and sin
    vec3 w;
    vec2 dx, dy;  // the unturned coordinate's footprint, for each read's blur
};

// Where a pixel of a map with this repeat stands in the lattice. p: the place in repeats (tex / tile); wrap: how many repeats
// the world is ahead of tex (the camera's place less its wrapped one, over the tile); dx, dy: p's footprint.
Hex hexAt(vec2 p, vec2 wrap, vec2 dx, vec2 dy)
{
    vec2 q = p * HexRate;
    vec2 s = vec2(q.x - 0.5 * HexSkew * q.y, HexSkew * q.y);
    vec2 baseF = floor(s);
    ivec2 base = ivec2(baseF);
    vec2 f = s - baseF;
    float z = 1.0 - f.x - f.y;
    float upper = z < 0.0 ? 1.0 : 0.0;
    float sign2 = 2.0 * upper - 1.0;
    vec3 w = vec3(-z * sign2, upper - f.y * sign2, upper - f.x * sign2);
    int u = int(upper);
    ivec2 corner[3] = ivec2[3](base + ivec2(u, u), base + ivec2(u, 1 - u), base + ivec2(1 - u, u));

    vec2 wq = wrap * HexRate;
    ivec2 ahead = ivec2(round(vec2(wq.x - 0.5 * HexSkew * wq.y, HexSkew * wq.y)));

    Hex h;
    h.dx = dx;
    h.dy = dy;
    w = pow(max(w, vec3(0.0)), vec3(HexSharp));
    h.w = w / (w.x + w.y + w.z);
    for (int i = 0; i < 3; i++)
    {
        ivec2 c = corner[i];
        // The corner in repeats, from its lattice place (the skew undone).
        vec2 at = vec2(float(c.x) + 0.5 * float(c.y), float(c.y) / HexSkew) / HexRate;
        ivec2 id = c + ahead;
        float angle = hash(id) * 6.2831853;
        vec2 offset = vec2(hash(id + ivec2(131, 17)), hash(id + ivec2(-71, 293)));
        vec2 cs = vec2(cos(angle), sin(angle));
        vec2 d = p - at;
        h.turn[i] = cs;
        h.uv[i] = vec2(cs.x * d.x - cs.y * d.y, cs.y * d.x + cs.x * d.y) + offset;
    }
    return h;
}

// A lattice place that reads the map once, unturned: what a material's Hex holds where its near scale isn't read, so it's never
// left undefined (an undefined one, even unused, gave the optimiser leave to make black specks of the ground).
Hex hexPlain(vec2 p, vec2 dx, vec2 dy)
{
    Hex h;
    for (int i = 0; i < 3; i++)
    {
        h.uv[i] = p;
        h.turn[i] = vec2(1.0, 0.0);
    }
    h.w = vec3(1.0, 0.0, 0.0);
    h.dx = dx;
    h.dy = dy;
    return h;
}

vec2 turned(vec2 cs, vec2 v)
{
    return vec2(cs.x * v.x - cs.y * v.y, cs.y * v.x + cs.x * v.y);
}

// A corner weighing less than this isn't read (the rest scaled up to make up for it): the sharpened blend puts most pixels all but
// wholly on one corner, and a plain lattice place is one corner alone.
const float HexSkip = 0.02;

vec4 hexRead(sampler2DArray map, int layer, Hex h)
{
    vec4 sum = vec4(0.0);
    float total = 0.0;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            sum += textureGrad(map, vec3(h.uv[i], layer), turned(h.turn[i], h.dx), turned(h.turn[i], h.dy)) * h.w[i];
            total += h.w[i];
        }
    return sum / total;
}

// A normal map's xy, each read turned back into the ground's own frame.
vec2 hexRelief(int layer, Hex h)
{
    vec2 sum = vec2(0.0);
    float total = 0.0;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            vec2 n = textureGrad(normalMaps, vec3(h.uv[i], layer), turned(h.turn[i], h.dx), turned(h.turn[i], h.dy)).rg * 2.0 - 1.0;
            vec2 cs = h.turn[i];
            sum += vec2(cs.x * n.x + cs.y * n.y, -cs.y * n.x + cs.x * n.y) * h.w[i];
            total += h.w[i];
        }
    return sum / total;
}

// A map's near read: hex-tiled while that scale is worth reading at all, plain past it (where a pixel spans so much of a repeat
// that its small mips are all but its average either way).
vec4 nearRead(sampler2DArray map, int layer, Hex h, vec2 p, bool hex)
{
    if (hex)
        return hexRead(map, layer, h);
    return texture(map, vec3(p, layer));
}

// The hex-tiled near scale and a turned far one of a detail map.
vec3 detailHex(int layer, Hex h, vec2 p, float tile, float pixel)
{
    vec3 d = vec3(1.0);
    float near = worth(tile, pixel);
    if (near > 0.0)
    {
        vec3 average = max(textureLod(albedoMaps, vec3(0.5, 0.5, layer), 16.0).rgb, vec3(0.01));
        d = mix(vec3(1.0), hexRead(albedoMaps, layer, h).rgb / average, near);
    }
    float far = worth(tile * Second, pixel);
    if (far > 0.0)
        d *= mix(vec3(1.0), detail(layer, Turn * p / (tile * Second)), 0.5 * far);
    return d;
}

vec2 reliefHex(int layer, Hex h, vec2 p, float tile, float pixel)
{
    vec2 sum = vec2(0.0);
    float near = worth(tile, pixel);
    if (near > 0.0)
        sum = hexRelief(layer, h) * near;
    float far = worth(tile * Second, pixel);
    if (far > 0.0)
    {
        vec2 large = texture(normalMaps, vec3(Turn * p / (tile * Second), layer)).rg * 2.0 - 1.0;
        sum += mat2(0.8, -0.6, 0.6, 0.8) * large * (0.35 * far);
    }
    return sum * 0.75;
}

// Two scales of a detail map, the larger one turned so its repeats run a different way.
vec3 detail2(int layer, vec2 p, float tile, float pixel)
{
    vec3 d = vec3(1.0);
    float near = worth(tile, pixel);
    if (near > 0.0)
        d = mix(vec3(1.0), detail(layer, p / tile), near);
    float far = worth(tile * Second, pixel);
    if (far > 0.0)
        d *= mix(vec3(1.0), detail(layer, Turn * p / (tile * Second)), 0.5 * far);
    return d;
}

// A tangent-space normal map's xy (BC5: the blue is rebuilt from them).
vec2 relief(int layer, vec2 uv)
{
    return texture(normalMaps, vec3(uv, layer)).rg * 2.0 - 1.0;
}

vec2 relief2(int layer, vec2 p, float tile, float pixel)
{
    vec2 sum = vec2(0.0);
    float near = worth(tile, pixel);
    if (near > 0.0)
        sum = relief(layer, p / tile) * near;
    float far = worth(tile * Second, pixel);
    if (far > 0.0)
    {
        vec2 large = relief(layer, Turn * p / (tile * Second));
        sum += mat2(0.8, -0.6, 0.6, 0.8) * large * (0.35 * far); // back into the unturned frame
    }
    return sum * 0.75;
}

// Cliff, projected from all three sides so it doesn't smear down a slope (world: where in the texture period; n: the ground's normal):
// its grain, the normal its relief gives, and its finish.
void cliffAt(vec3 n, vec3 wx, float pixel, out vec3 grainy, out vec3 normal, out vec2 finish)
{
    vec3 blend = pow(abs(n), vec3(4.0));
    blend /= blend.x + blend.y + blend.z;
    // (A side it's seen from by less than this isn't read: the fourth power puts nearly all of a slope on one side or two.)
    blend *= step(vec3(0.03), blend);
    blend /= blend.x + blend.y + blend.z;
    grainy = vec3(0.0);
    normal = vec3(0.0);
    finish = vec2(0.0);
    // Gentler than the ground's: on a slope the relief tilts faces right away from the sun.
    if (blend.x > 0.0)
    {
        vec2 r = relief2(Cliff, wx.zy, CliffTile, pixel) * 0.6;
        grainy += detail2(Cliff, wx.zy, CliffTile, pixel) * blend.x;
        normal += vec3(n.x, r.y + n.y, r.x + n.z) * blend.x;
        finish += texture(surfaceMaps, vec3(wx.zy / CliffTile, Cliff)).rg * blend.x;
    }
    if (blend.y > 0.0)
    {
        vec2 r = relief2(Cliff, wx.xz, CliffTile, pixel) * 0.6;
        grainy += detail2(Cliff, wx.xz, CliffTile, pixel) * blend.y;
        normal += vec3(r.x + n.x, n.y, r.y + n.z) * blend.y;
        finish += texture(surfaceMaps, vec3(wx.xz / CliffTile, Cliff)).rg * blend.y;
    }
    if (blend.z > 0.0)
    {
        vec2 r = relief2(Cliff, wx.xy, CliffTile, pixel) * 0.6;
        grainy += detail2(Cliff, wx.xy, CliffTile, pixel) * blend.z;
        normal += vec3(r.x + n.x, r.y + n.y, n.z) * blend.z;
        finish += texture(surfaceMaps, vec3(wx.xy / CliffTile, Cliff)).rg * blend.z;
    }
    normal = normalize(normal);
}

// The editor's heatmaps (TerrainCover's GroundOverlay): how thick vegetation is, or where it's been edited.
const uint OverlayVegetation = 1u;
const uint OverlayPaintedGround = 2u;
const uint OverlayPaintedVegetation = 3u;
const uint OverlayShapedHeights = 4u;

// The edits heatmap's colour for how much (0 to 1): a deep violet to a bright magenta.
vec3 edited(float t)
{
    return mix(vec3(0.35, 0.08, 0.9), vec3(1.0, 0.35, 0.85), smoothstep(0.0, 1.0, t));
}

// The vegetation heatmap's colour for how thick it is (0 to 1): blue, through green and yellow, to red.
vec3 heat(float t)
{
    vec3 cold = mix(vec3(0.05, 0.25, 1.0), vec3(0.1, 0.85, 0.2), smoothstep(0.0, 0.4, t));
    return mix(cold, mix(vec3(1.0, 0.85, 0.1), vec3(1.0, 0.15, 0.05), smoothstep(0.7, 1.0, t)), smoothstep(0.35, 0.7, t));
}

// Open water, which has no maps: smooth, and with nothing to hide the sky.
const vec2 WaterSurface = vec2(1.0, 0.12);
const float GroundSpecular = 0.25;

void main()
{
    // world: where this is, for broad patterns only. Far out the camera's position is coarse as a float (centimetres, 100 km
    // from the origin), which a pattern tens of metres across doesn't show. local: the same place within the texture period,
    // exact to under a millimetre anywhere, for everything finer; the period is a whole number of every texture's repeat, so
    // the wrap leaves no seam in them.
    vec3 world = pc.camera.xyz + vRelative;
    vec3 local = vec3(pc.texOrigin.x, pc.camera.y, pc.texOrigin.z) + vRelative;
    vec2 tex = local.xz;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 n = normalize(vNormal);
    vec3 sun = pc.sun.xyz;
    vec4 vCover, vMaterials;
    groundAt(world.xz, vCover, vMaterials);

    // What's edited here (grass, dirt, cliff and bare in pa; sand, the vegetation painted and how thick, the heights shaped in pe),
    // and how much of it is painted, all told. Read only where any can be: where this tile has edits, or near its edge (where a
    // neighbour's can reach); most of the ground has none.
    vec4 pa = vec4(0.0), pe = vec4(0.0);
    float painted = 0.0;
    vec2 inTile = fract(world.xz / TileSize) * TileSize;
    ivec2 cellInTile;
    bool anyEdits = (windowWord(ivec2(floor(world.xz / PaintCell)), PaintCells, cellInTile) >> 16) != 0u
        || min(min(inTile.x, inTile.y), min(TileSize - inTile.x, TileSize - inTile.y)) < 8.0;
    if (anyEdits)
        painted = min(paintAt(world.xz, pa, pe), 1.0);
    float pb = pe.x;

    // The vegetation blended over its own 8 m cells, not the 2 m ones it's packed in, so its edges are soft: only for the heatmaps
    // that show it (nothing else draws it yet).
    uint overlay = coverTile[2];
    if (anyEdits && (overlay == OverlayVegetation || overlay == OverlayPaintedVegetation))
    {
        vec2 q = world.xz / 8.0 - 0.5;
        ivec2 c = ivec2(floor(q));
        vec2 f = q - vec2(c);
        pe.yz = vec2(0.0);
        for (int k = 0; k < 4; k++)
        {
            ivec2 o = ivec2(k & 1, k >> 1);
            vec4 ca, cb;
            paintCellAt((c + o) * 4, ca, cb);
            pe.yz += cb.yz * ((o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y));
        }
    }

    float pixel = max(length(dFdx(vRelative.xz)), length(dFdy(vRelative.xz))) + 1e-4;

    // At the edge of a triangle MSAA can read these from beyond its corners, where they overshoot, by more the smaller it is: +30 of one and
    // -29 of another still add up to 1, but anything left out because it weighs nothing leaves the rest 30 times too bright.
    vec4 m = max(vMaterials, vec4(0.0));
    m /= max(dot(m, vec4(1.0)), 1e-3);

    // Each material's place in its hex lattice (hexAt), worked out only where its near scale is read.
    // (The footprint taken here, where every pixel runs: derivatives inside the branches below would be undefined.)
    vec2 wrap = pc.camera.xz - pc.texOrigin.xz;
    vec2 tdx = dFdx(tex);
    vec2 tdy = dFdy(tex);
    // (Hex-tiled only where a material's a real share of the pixel: one that's only a little of it shows no repeat to hide, and is
    // read plainly, once. Where two meet half and half both are.)
    const float HexShare = 0.3;
    bool grassHex = max(m.x, pa.x) > HexShare && worth(GrassTile, pixel) > 0.0;
    bool earthHex = max(m.y, pa.y) > HexShare && worth(EarthTile, pixel) > 0.0;
    bool desertHex = max(m.y, pa.w) > HexShare && worth(DesertTile, pixel) > 0.0;
    Hex gh = hexPlain(tex / GrassTile, tdx / GrassTile, tdy / GrassTile);
    Hex eh = hexPlain(tex / EarthTile, tdx / EarthTile, tdy / EarthTile);
    Hex dh = hexPlain(tex / DesertTile, tdx / DesertTile, tdy / DesertTile);
    if (grassHex)
        gh = hexAt(tex / GrassTile, wrap / GrassTile, tdx / GrassTile, tdy / GrassTile);
    if (earthHex)
        eh = hexAt(tex / EarthTile, wrap / EarthTile, tdx / EarthTile, tdy / EarthTile);
    if (desertHex)
        dh = hexAt(tex / DesertTile, wrap / DesertTile, tdx / DesertTile, tdy / DesertTile);

    // Where grass meets earth, whichever stands taller at this spot wins, so the edge follows clumps and stones, not a smooth fade.
    float land = m.x + m.y;
    if (m.x > Unused && m.y > Unused)
    {
        float taller = nearRead(heightMaps, Grass, gh, tex / GrassTile, grassHex).r - nearRead(heightMaps, Earth, eh, tex / EarthTile, earthHex).r;
        float grassShare = smoothstep(-0.12, 0.12, (m.x / land - 0.5) * 2.0 + taller * 0.8);
        m.x = land * grassShare;
        m.y = land * (1.0 - grassShare);
    }

    // Bare ground goes to weathered desert rock as it steepens, patchily.
    float desert = clamp(smoothstep(0.985, 0.9, n.y) + (broad(world.xz * 0.012) - 0.55) * 1.2, 0.0, 1.0);

    // Sand along the water's edge, in its own colour.
    float shore = smoothstep(0.02, 0.3, m.z) * (1.0 - smoothstep(0.55, 0.9, m.z)) * step(n.y, 2.0) * smoothstep(0.85, 0.95, n.y);

    // The land cover's colour, varied broadly, times the textures' detail.
    vec3 albedo = vCover.rgb * (0.7 + 0.6 * broad(world.xz * 0.004));

    // grain: their detail. bump: their relief, laid onto the ground's own normal (projected straight down; flat ground mostly faces up).
    // finish: how much sky reaches it, and how rough it is. All in the same proportions, adding up only the materials that are here.
    vec3 grain = vec3(m.z + m.w);
    vec2 bump = vec2(0.0);
    vec2 finish = WaterSurface * (m.z + m.w);
    if (m.x > Unused)
    {
        grain += detailHex(Grass, gh, tex, GrassTile, pixel) * m.x;
        bump += reliefHex(Grass, gh, tex, GrassTile, pixel) * m.x;
        finish += nearRead(surfaceMaps, Grass, gh, tex / GrassTile, grassHex).rg * m.x;
    }

    float earth = m.y * (1.0 - desert);
    if (earth > Unused)
    {
        grain += detailHex(Earth, eh, tex, EarthTile, pixel) * earth;
        bump += reliefHex(Earth, eh, tex, EarthTile, pixel) * earth;
        finish += nearRead(surfaceMaps, Earth, eh, tex / EarthTile, earthHex).rg * earth;
    }

    float rocky = m.y * desert;
    if (rocky > Unused)
    {
        grain += detailHex(Desert, dh, tex, DesertTile, pixel) * rocky;
        bump += reliefHex(Desert, dh, tex, DesertTile, pixel) * rocky;
        finish += nearRead(surfaceMaps, Desert, dh, tex / DesertTile, desertHex).rg * rocky;
    }

    albedo *= grain;

    if (shore > 0.0)
    {
        albedo = mix(albedo, texture(albedoMaps, vec3(tex / BeachTile, Beach)).rgb, shore);
        bump = mix(bump, relief2(Beach, tex, BeachTile, pixel), shore);
        finish = mix(finish, texture(surfaceMaps, vec3(tex / BeachTile, Beach)).rg, shore);
        m.z *= 1.0 - shore;
    }

    vec3 surface = normalize(vec3(n.x + bump.x, n.y, n.z + bump.y));

    // Tree canopy: dark clumps with lighter crowns.
    float canopy = vCover.a > 0.0 ? vCover.a * smoothstep(0.35, 0.6, broad2(world.xz * 0.06)) : 0.0;
    if (canopy > 0.0)
        albedo = mix(albedo, albedo * vec3(0.55, 0.7, 0.5), canopy * 0.6);

    // Steep ground is cliff.
    float rock = smoothstep(0.80, 0.62, n.y);
    if (rock > 0.0)
    {
        vec3 grainy, cliff;
        vec2 rockFinish;
        cliffAt(n, local, pixel, grainy, cliff, rockFinish);
        // Rock in the colour of the ground it's cut through, its grain softened: a bank in pale desert isn't a black hole.
        vec3 rockColor = mix(vec3(0.17, 0.16, 0.145), vCover.rgb * 0.72, 0.8) * mix(vec3(1.0), grainy, 0.55);
        albedo = mix(albedo, rockColor, rock);
        surface = normalize(mix(surface, cliff, rock));
        finish = mix(finish, rockFinish, rock);
    }

    // Paint over it all, in the materials' own colours: as much of it as is painted here.
    if (painted > Unused)
    {
        vec3 pAlbedo = vec3(0.0);
        vec2 pBump = vec2(0.0);
        vec2 pFinish = vec2(0.0);
        if (pa.x > Unused)
        {
            pAlbedo += averageOf(Grass) * detailHex(Grass, gh, tex, GrassTile, pixel) * pa.x;
            pBump += reliefHex(Grass, gh, tex, GrassTile, pixel) * pa.x;
            pFinish += nearRead(surfaceMaps, Grass, gh, tex / GrassTile, grassHex).rg * pa.x;
        }

        if (pa.y > Unused)
        {
            pAlbedo += averageOf(Earth) * detailHex(Earth, eh, tex, EarthTile, pixel) * pa.y;
            pBump += reliefHex(Earth, eh, tex, EarthTile, pixel) * pa.y;
            pFinish += nearRead(surfaceMaps, Earth, eh, tex / EarthTile, earthHex).rg * pa.y;
        }

        if (pa.w > Unused)
        {
            pAlbedo += averageOf(Desert) * detailHex(Desert, dh, tex, DesertTile, pixel) * pa.w;
            pBump += reliefHex(Desert, dh, tex, DesertTile, pixel) * pa.w;
            pFinish += nearRead(surfaceMaps, Desert, dh, tex / DesertTile, desertHex).rg * pa.w;
        }

        if (pb > Unused)
        {
            pAlbedo += texture(albedoMaps, vec3(tex / BeachTile, Beach)).rgb * pb;
            pBump += relief2(Beach, tex, BeachTile, pixel) * pb;
            pFinish += texture(surfaceMaps, vec3(tex / BeachTile, Beach)).rg * pb;
        }

        // (The flat materials' share, then cliff's, laid over them.)
        float flats = painted - pa.z;
        vec3 pSurface = normalize(vec3(n.x + pBump.x / max(flats, 1e-3), n.y, n.z + pBump.y / max(flats, 1e-3)));
        if (pa.z > Unused)
        {
            vec3 grainy, cliff;
            vec2 rockFinish;
            cliffAt(n, local, pixel, grainy, cliff, rockFinish);
            pAlbedo += averageOf(Cliff) * grainy * pa.z;
            pFinish += rockFinish * pa.z;
            pSurface = normalize(mix(pSurface, cliff, pa.z / painted));
        }

        pAlbedo /= painted;
        pFinish /= painted;
        if (canopy > 0.0)
            pAlbedo = mix(pAlbedo, pAlbedo * vec3(0.55, 0.7, 0.5), canopy * 0.6);
        albedo = mix(albedo, pAlbedo, painted);
        surface = normalize(mix(surface, pSurface, painted));
        finish = mix(finish, pFinish, painted);
        m.zw *= 1.0 - painted;
    }

    Surface s;
    s.albedo = albedo;
    s.metallic = 0.0;
    s.roughness = finish.y;
    s.normal = surface;
    s.view = -view;
    s.occlusion = finish.x * screenOcclusion(vRelative);
    // Soil and grass at this scale are far bumpier than their maps say; water isn't.
    s.specular = mix(GroundSpecular, 1.0, clamp(m.z + m.w, 0.0, 1.0));

    // Shadow from the ground's own shape: the relief is too fine for the map to resolve, and would only speckle it.
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);

    color = applyFog(color, view, dist, pc.camera.y, sun);

    // The editor's heatmaps: how thick what grows is (painted, or where nothing's painted the land cover's own), or how much is edited.
    if (overlay != 0u)
    {
        float lum = dot(color, vec3(0.2126, 0.7152, 0.0722));
        if (overlay == OverlayVegetation)
        {
            float grows = pe.z + (1.0 - pe.y) * vCover.a;
            color = mix(color, heat(grows) * (lum * 1.5 + 0.02), 0.6 * smoothstep(0.0, 0.03, grows));
        }
        else
        {
            float amount = overlay == OverlayPaintedGround ? painted : overlay == OverlayPaintedVegetation ? pe.y : overlay == OverlayShapedHeights ? pe.w : 0.0;
            color = mix(color, edited(amount) * (lum * 1.5 + 0.02), 0.65 * smoothstep(0.0, 0.02, amount));
        }
    }
    
    outColor = vec4(color, 1.0);
}
