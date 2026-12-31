// The ground, as terrain.frag draws it and, a bridge's deck as ground, terrain_deck.frag (DECK).
#include "atmosphere.glsl"
#include "noise.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 4
#include "lights.glsl"

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
#ifdef DECK
// (A bridge's deck: painted its own way, not as the ground beneath it is.)
layout(location = 2) in vec4 vPaint[4];
#endif
layout(location = 0) out vec4 outColor;

// GroundTextures, in its order: each map an array with a layer for each material (its Materials' order).
layout(set = 0, binding = 0) uniform sampler2DArray albedoMaps;
layout(set = 0, binding = 1) uniform sampler2DArray normalMaps;
layout(set = 0, binding = 2) uniform sampler2DArray surfaceMaps; // ambient occlusion in red, roughness in green
layout(set = 0, binding = 3) uniform sampler2DArray heightMaps;
// fbm (noise.glsl's) that repeats every NoisePeriod cells, two unlike ones in red and green (GroundTextures.BroadNoise).
layout(set = 0, binding = 4) uniform sampler2D broadNoise;
#include "cover.glsl"

// The tiles' aerial photos (TerrainImagery, set 5), the editor's reference: an array of them (BC1, rows north to south, a tile's
// square each), and a window of PhotoWindow tiles a side round the camera's: the tile it's centred on and whether they're shown, then
// each tile's layer (counting from 1; 0: none).
layout(set = 5, binding = 0) uniform sampler2DArray photos;
layout(std430, set = 5, binding = 1) readonly buffer PhotoTiles { int photoTile[]; };
const int PhotoWindow = 16;

// The photo's colour at a place (world metres: x east, z south), if it's shown and its tile has one. dx, dy: the place's footprint
// (read as its own, so a tile's edge, where its square starts again, doesn't blur).
bool photoAt(vec2 p, vec2 dx, vec2 dy, out vec3 colour)
{
    colour = vec3(0.0);
    if (photoTile[2] == 0)
        return false;
    ivec2 t = ivec2(floor(p / TileSize));
    ivec2 w = ivec2(t.x - photoTile[0] + PhotoWindow / 2, -t.y - 1 - photoTile[1] + PhotoWindow / 2);
    if (w.x < 0 || w.y < 0 || w.x >= PhotoWindow || w.y >= PhotoWindow)
        return false;
    int layer = photoTile[3 + w.y * PhotoWindow + w.x];
    if (layer == 0)
        return false;
    vec2 uv = (p - vec2(t) * TileSize) / TileSize;
    colour = textureGrad(photos, vec3(uv, float(layer - 1)), dx / TileSize, dy / TileSize).rgb;
    return true;
}

const int Grass = 0;
const int Earth = 1;
const int Cliff = 2;
const int Desert = 3;
const int Beach = 4;
const int Gravel = 5;
const int Ballast = 6;
// (Those after: forest floor, dry grass, weedy grass, tilled soil and mud.)
const int PaintedFrom = 7;
const int Materials = 12;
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
    vec4 texOrigin; // the camera's x, z wrapped to the texture period, exact (see WorldRenderer.TexturePeriod); y: how far the grass's blades reach; w: how far grass is drawn on the ground past them
} pc;

// How many metres one repeat of each texture covers. Each is sampled again much larger too, so the repeats don't
// line up into a grid.
const float GrassTile = 4.0;
const float EarthTile = 6.0;
const float CliffTile = 9.0;
const float DesertTile = 12.0;
const float BeachTile = 7.0;
const float GravelTile = 3.0;
const float BallastTile = 5.94; // as the track's ballast repeats (GravelStones)
// (And of the materials from PaintedFrom on. Each here has to fit the texture period: see hex tiling, below.)
const float PaintedTile[Materials - PaintedFrom] = float[](4.0, 3.0, 3.0, 3.0, 3.0);
// What their own colours are multiplied by, to sit with the rest in the game's light: as they come the soil and the weedy grass are
// orange, and the dry grass pink.
const vec3 PaintedTint[Materials - PaintedFrom] = vec3[](vec3(0.85), vec3(0.74, 0.79, 0.55), vec3(1.0, 1.75, 2.6), vec3(0.72, 0.95, 1.6), vec3(0.5, 0.47, 0.43));
// Of the land's own colour, how much each material is where the land wears it of itself, so it sits with the grass round it.
// (More under trees: a wood's floor is dark, not sunlit soil.)
const float LandTint = 0.35;
const float WoodsTint = 0.72;
// (And where the land's arid, whose bare ground and grass are the region's own sand and gold.)
const float AridTint = 0.9;
// (And dry grass, straw but not bright among green.)
const float DryGrassTint = 0.62;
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

#include "hex.glsl"
#include "grass_far.glsl"
#include "grass_colour.glsl"
#include "grass_patches.glsl"
#include "foliage.glsl"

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

// A material of a slope, projected from all three sides so it doesn't smear down it (wx: where in the texture period; n: the ground's
// normal; tile: how far a repeat of it covers): its grain, the normal its relief gives, its finish, and how far it stands over its own
// average height.
void slopeAt(int layer, float tile, vec3 n, vec3 wx, float pixel, out vec3 grainy, out vec3 normal, out vec2 finish, out float height)
{
    vec3 blend = pow(abs(n), vec3(4.0));
    blend /= blend.x + blend.y + blend.z;
    // (A side it's seen from by less than this isn't read: the fourth power puts nearly all of a slope on one side or two.)
    blend *= step(vec3(0.03), blend);
    blend /= blend.x + blend.y + blend.z;
    grainy = vec3(0.0);
    normal = vec3(0.0);
    finish = vec2(0.0);
    height = 0.0;
    float near = worth(tile, pixel);
    // Gentler than the ground's: on a slope the relief tilts faces right away from the sun.
    if (blend.x > 0.0)
    {
        vec2 r = relief2(layer, wx.zy, tile, pixel) * 0.6;
        grainy += detail2(layer, wx.zy, tile, pixel) * blend.x;
        normal += vec3(n.x, r.y + n.y, r.x + n.z) * blend.x;
        finish += texture(surfaceMaps, vec3(wx.zy / tile, layer)).rg * blend.x;
        height += texture(heightMaps, vec3(wx.zy / tile, layer)).r * blend.x;
    }
    if (blend.y > 0.0)
    {
        vec2 r = relief2(layer, wx.xz, tile, pixel) * 0.6;
        grainy += detail2(layer, wx.xz, tile, pixel) * blend.y;
        normal += vec3(r.x + n.x, n.y, r.y + n.z) * blend.y;
        finish += texture(surfaceMaps, vec3(wx.xz / tile, layer)).rg * blend.y;
        height += texture(heightMaps, vec3(wx.xz / tile, layer)).r * blend.y;
    }
    if (blend.z > 0.0)
    {
        vec2 r = relief2(layer, wx.xy, tile, pixel) * 0.6;
        grainy += detail2(layer, wx.xy, tile, pixel) * blend.z;
        normal += vec3(r.x + n.x, r.y + n.y, n.z) * blend.z;
        finish += texture(surfaceMaps, vec3(wx.xy / tile, layer)).rg * blend.z;
        height += texture(heightMaps, vec3(wx.xy / tile, layer)).r * blend.z;
    }
    normal = normalize(normal);
    height = (height - textureLod(heightMaps, vec3(0.5, 0.5, layer), 16.0).r) * near;
}

// The land's own mix of materials (landOf, its water left out) as it lies at a pixel: where they meet, the one that's most there wins, the
// edge between wandering (noise) and following whichever stands taller, not a smooth fade, so a pixel's only ever one of them or two or
// three along an edge. land: how much they are in all. dx, dy: the place's footprint (given, as pixels beside may skip these reads).
void settle(vec2 place, vec2 tex, vec2 dx, vec2 dy, float pixel, float land)
{
    // (All one material, as most of the ground is: nothing to settle, and none of it read.)
    int there = 0, only = 0;
    for (int k = 0; k < MaterialsMost; k++)
        if (landOf[k] / land >= 0.03)
        {
            there++;
            only = k;
        }
    if (there == 1)
    {
        for (int k = 0; k < MaterialsMost; k++)
            landOf[k] = k == only ? land : 0.0;
        return;
    }

    vec2 wander = textureGrad(broadNoise, place * 0.22 / NoisePeriod, dx * 0.22 / NoisePeriod, dy * 0.22 / NoisePeriod).rg - 0.5;
    float score[MaterialsMost];
    float best = -10.0;
    for (int k = 0; k < MaterialsMost; k++)
    {
        score[k] = -10.0;
        float share = landOf[k] / land;
        if (share < 0.03)
            continue;
        float moved = k == Earth || k == PaintedFrom + 4 ? wander.x : k == Gravel || k == Desert ? wander.y : k == PaintedFrom ? -wander.x : k == PaintedFrom + 1 ? -wander.y : k == PaintedFrom + 2 ? 0.5 * (wander.x - wander.y) : 0.0;
        score[k] = share + 0.8 * moved;
        float tile = k == Earth || k == LandsOwn ? EarthTile : k == Gravel ? GravelTile : k == Desert ? DesertTile : k == Beach ? BeachTile : k >= PaintedFrom ? PaintedTile[k - PaintedFrom] : GrassTile;
        float near = worth(tile, pixel);
        if (near > 0.0)
        {
            int layer = k == LandsOwn ? Earth : k;
            score[k] += (textureGrad(heightMaps, vec3(tex / tile, layer), dx / tile, dy / tile).r - textureLod(heightMaps, vec3(0.5, 0.5, layer), 16.0).r) * 0.8 * near;
        }
        best = max(best, score[k]);
    }
    const float Edge = 0.16;
    float total = 0.0;
    for (int k = 0; k < MaterialsMost; k++)
    {
        landOf[k] = max(score[k] - best + Edge, 0.0);
        total += landOf[k];
    }
    for (int k = 0; k < MaterialsMost; k++)
        landOf[k] *= land / total;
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
    // world: where this is (wrapped: Camera.Wrapped), for broad patterns only: the camera's position is a float good to about a
    // centimetre, which a pattern tens of metres across doesn't show. local: the same place within the texture period,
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

    // What's edited here (paintOf: how much of each material's painted; edits: the vegetation painted and how thick, the heights shaped),
    // and how much of it is painted, all told. Read only where any can be: where this tile has edits, or near its edge (where a
    // neighbour's can reach); most of the ground has none.
    clearPaint();
    vec4 edits = vec4(0.0);
    float painted = 0.0;
    vec2 inTile = fract(world.xz / TileSize) * TileSize;
    ivec2 cellInTile;
    bool anyEdits = (windowWord(ivec2(floor(world.xz / PaintCell)), PaintCells, cellInTile) >> 16) != 0u
        || min(min(inTile.x, inTile.y), min(TileSize - inTile.x, TileSize - inTile.y)) < 8.0;
#ifdef DECK
    anyEdits = false;
    for (int k = 0; k < MaterialsMost; k++)
    {
        paintOf[k] = vPaint[k / 4][k % 4];
        painted += paintOf[k];
    }
    painted = min(painted, 1.0);
#endif
    if (anyEdits)
        painted = min(paintAt(world.xz, edits), 1.0);
    float pGrass = paintOf[Grass], pEarth = paintOf[Earth], pCliff = paintOf[Cliff], pDesert = paintOf[Desert];
    float pBeach = paintOf[Beach], pGravel = paintOf[Gravel], pBallast = paintOf[Ballast];

    // The vegetation blended over its own 8 m cells, not the 2 m ones it's packed in, so its edges are soft: only for the heatmaps
    // that show it (nothing else draws it yet).
    uint overlay = coverTile[2];
    if (anyEdits && (overlay == OverlayVegetation || overlay == OverlayPaintedVegetation))
    {
        vec2 q = world.xz / 8.0 - 0.5;
        ivec2 c = ivec2(floor(q));
        vec2 f = q - vec2(c);
        edits.xy = vec2(0.0);
        for (int k = 0; k < 4; k++)
        {
            ivec2 o = ivec2(k & 1, k >> 1);
            uint at;
            if (paintCellIn((c + o) * 4, at))
                edits.xy += paintMore(at).xy * ((o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y));
        }
    }

    // (The footprint taken here, where every pixel runs: derivatives inside the branches below would be undefined.)
    vec2 tdx = dFdx(tex);
    vec2 tdy = dFdy(tex);
    float pixel = max(length(dFdx(vRelative.xz)), length(dFdy(vRelative.xz))) + 1e-4;

    // At the edge of a triangle MSAA can read these from beyond its corners, where they overshoot, by more the smaller it is: +30 of one and
    // -29 of another still add up to 1, but anything left out because it weighs nothing leaves the rest 30 times too bright.
    // (The splat's fourth isn't a material: it's how dry the land is.)
    vec4 m = max(vec4(vMaterials.xyz, 0.0), vec4(0.0));
    // (mixed: how much of it is materials of a mix of the land's own, past grass: GroundMix.)
    float mud = landOf[PaintedFrom + 4];
    float mixed = landOf[Earth] + landOf[Desert] + landOf[Beach] + landOf[Gravel];
    for (int k = PaintedFrom; k < Materials; k++)
        mixed += landOf[k];
    float whole = max(dot(m, vec4(1.0)) + mixed, 1e-3);
    m /= whole;
    mixed /= whole;
    // (The land's own mud, weeds or sand along the water's edge, not the water, where it's flat: what's there is the mix's.)
    float shore = smoothstep(0.02, 0.3, m.z) * (1.0 - smoothstep(0.55, 0.9, m.z)) * smoothstep(0.85, 0.95, n.y);
    float lands = m.x + m.y + mixed;
    if (lands > Unused && mixed > Unused)
    {
        float gains = m.z * shore;
        m.z -= gains;
        for (int k = 0; k < MaterialsMost; k++)
            landOf[k] *= (lands + gains) / (lands * whole);
        lands += gains;
        settle(world.xz, tex, tdx, tdy, pixel, lands);
        m.xy = vec2(landOf[Grass], landOf[LandsOwn]);
        mixed = max(lands - m.x - m.y, 0.0);
    }
    float dry = clamp(vMaterials.w, 0.0, 1.0);

    // Each material's place in its hex lattice (hexAt), worked out only where its near scale is read.
    vec2 wrap = pc.camera.xz - pc.texOrigin.xz;
    // (Hex-tiled only where a material's a real share of the pixel: one that's only a little of it shows no repeat to hide, and is
    // read plainly, once. Where two meet half and half both are.)
    const float HexShare = 0.3;
    bool grassHex = max(m.x, pGrass) > HexShare && worth(GrassTile, pixel) > 0.0;
    bool earthHex = max(m.y, pEarth) > HexShare && worth(EarthTile, pixel) > 0.0;
    bool desertHex = max(m.y, pDesert) > HexShare && worth(DesertTile, pixel) > 0.0;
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
    if (m.x > Unused && m.y > Unused && mixed <= Unused)
    {
        float taller = nearRead(heightMaps, Grass, gh, tex / GrassTile, grassHex).r - nearRead(heightMaps, Earth, eh, tex / EarthTile, earthHex).r;
        float grassShare = smoothstep(-0.12, 0.12, (m.x / land - 0.5) * 2.0 + taller * 0.8);
        m.x = land * grassShare;
        m.y = land * (1.0 - grassShare);
    }

    // Bare ground goes to weathered desert rock as it steepens, patchily.
    float desert = clamp(smoothstep(0.985, 0.9, n.y) + (broad(world.xz * 0.012) - 0.55) * 1.2, 0.0, 1.0);

    // The land cover's colour, varied broadly, times the textures' detail.
    float vary = 0.7 + 0.6 * broad(world.xz * 0.004);
    vec3 albedo = vCover.rgb * vary;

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

    // The rest of the land's mix, each in its own colour, drawn toward the land's.
    float standing = m.x;
    if (mixed > Unused)
    {
        for (int k = Earth; k < Materials; k++)
        {
            float share = landOf[k];
            if (share <= Unused)
                continue;
            float tile = k == Earth ? EarthTile : k == Gravel ? GravelTile : k == Desert ? DesertTile : k == Beach ? BeachTile : PaintedTile[max(k - PaintedFrom, 0)];
            vec3 own = averageOf(k) * (k >= PaintedFrom ? PaintedTint[max(k - PaintedFrom, 0)] : vec3(1.0));
            bool hex = k != Beach && share > HexShare && worth(tile, pixel) > 0.0;
            Hex h = hexPlain(tex / tile, tdx / tile, tdy / tile);
            if (hex)
                h = hexAt(tex / tile, wrap / tile, tdx / tile, tdy / tile);
            albedo += mix(own, vCover.rgb, k == Beach ? 0.0 : max(mix(k == PaintedFrom + 1 ? DryGrassTint : LandTint, WoodsTint, clamp(vCover.a, 0.0, 1.0)), AridTint * dry)) * vary * detailHex(k, h, tex, tile, pixel) * share;
            bump += reliefHex(k, h, tex, tile, pixel) * share;
            finish += nearRead(surfaceMaps, k, h, tex / tile, hex).rg * share;
        }
        standing += landOf[PaintedFrom + 1] + landOf[PaintedFrom + 2]; // dry grass and weedy grass
    }

    vec3 surface = normalize(vec3(n.x + bump.x, n.y, n.z + bump.y));

    // A bank as it steepens: its grass worn through to dirt, in patches that run together, then rock out of the dirt where it's steepest.
    // Where depends on the slope and on patterns of three sizes together (moved along with the height too, so none of them streaks down
    // it), and the edges follow the stones, so neither starts along a line. Country that's arid, or bare land in its own colour (wild),
    // is rock sooner, and in the land's colour.
    float soil = 0.0, rock = 0.0;
    float wild = max(smoothstep(0.35, 0.75, dry), clamp(m.y, 0.0, 1.0));
    if (n.y < 0.985)
    {
        vec2 along = world.xz + local.y * vec2(0.8, -0.9);
        float wide = (broad2(along * 0.11) - 0.5) * 0.4;
        float mid = (broad(along * 0.5) - 0.5) * 0.4;
        float fine = (broad2(along * 1.7) - 0.5) * 0.35;
        float gate = smoothstep(0.985, 0.93, n.y);
        soil = smoothstep(0.91, 0.58, n.y + wide + mid + fine) * gate * clamp(m.x + mixed, 0.0, 1.0);
        rock = smoothstep(mix(0.60, 0.80, wild), mix(0.36, 0.62, wild), n.y + (mid + fine - wide) * 0.9 * (1.0 - wild)) * gate;
    }
    if (soil > Unused)
    {
        vec3 grainy, normal;
        vec2 soilFinish;
        float height;
        slopeAt(Earth, EarthTile, n, local, pixel, grainy, normal, soilFinish, height);
        soil = smoothstep(0.1, 0.9, soil + height * 0.8) * smoothstep(0.0, 0.2, soil);
        albedo = mix(albedo, mix(averageOf(Earth), vCover.rgb, max(0.38, AridTint * dry)) * 0.85 * vary * grainy, soil);
        surface = normalize(mix(surface, normal, soil));
        finish = mix(finish, soilFinish, soil);
    }

    // Tree canopy: dark clumps with lighter crowns, greener where the land's humid, only darker where it's arid.
    float canopy = vCover.a > 0.0 ? vCover.a * smoothstep(0.35, 0.6, broad2(world.xz * 0.06)) : 0.0;
    vec3 shade = mix(vec3(0.55, 0.7, 0.5), vec3(0.6), dry);
    if (canopy > 0.0)
        albedo = mix(albedo, albedo * shade, canopy * 0.6);

    // Rock, where it's steepest.
    if (rock > Unused)
    {
        vec3 grainy, cliff;
        vec2 rockFinish;
        float height;
        slopeAt(Cliff, CliffTile, n, local, pixel, grainy, cliff, rockFinish, height);
        rock = mix(smoothstep(0.1, 0.9, rock + height * 0.8) * smoothstep(0.0, 0.2, rock) * smoothstep(0.4, 0.95, soil) * 0.9, rock, wild);
        // Its own colour, dirtied by the soil it's in; in wild country that of the ground it's cut through, its grain softened: a bank in
        // pale desert isn't a black hole.
        vec3 rockColor = mix(averageOf(Cliff), averageOf(Earth), 0.5) * 0.55 * vary * mix(vec3(1.0), grainy, 0.7);
        rockColor = mix(rockColor, mix(vec3(0.17, 0.16, 0.145), vCover.rgb * 0.72, 0.8) * mix(vec3(1.0), grainy, 0.55), wild);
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
        // (Weeds by a track or a road, not painted by hand, take an arid land's own colour: no green line through a desert.)
#ifdef DECK
        const float verge = 0.0;
#else
        float verge = AridTint * dry * clamp(1.0 - edits.w / painted, 0.0, 1.0);
#endif
        if (pGrass > Unused)
        {
            pAlbedo += averageOf(Grass) * detailHex(Grass, gh, tex, GrassTile, pixel) * pGrass;
            pBump += reliefHex(Grass, gh, tex, GrassTile, pixel) * pGrass;
            pFinish += nearRead(surfaceMaps, Grass, gh, tex / GrassTile, grassHex).rg * pGrass;
        }

        if (pEarth > Unused)
        {
            pAlbedo += averageOf(Earth) * detailHex(Earth, eh, tex, EarthTile, pixel) * pEarth;
            pBump += reliefHex(Earth, eh, tex, EarthTile, pixel) * pEarth;
            pFinish += nearRead(surfaceMaps, Earth, eh, tex / EarthTile, earthHex).rg * pEarth;
        }

        if (pDesert > Unused)
        {
            pAlbedo += averageOf(Desert) * detailHex(Desert, dh, tex, DesertTile, pixel) * pDesert;
            pBump += reliefHex(Desert, dh, tex, DesertTile, pixel) * pDesert;
            pFinish += nearRead(surfaceMaps, Desert, dh, tex / DesertTile, desertHex).rg * pDesert;
        }

        if (pBeach > Unused)
        {
            pAlbedo += texture(albedoMaps, vec3(tex / BeachTile, Beach)).rgb * pBeach;
            pBump += relief2(Beach, tex, BeachTile, pixel) * pBeach;
            pFinish += texture(surfaceMaps, vec3(tex / BeachTile, Beach)).rg * pBeach;
        }

        if (pGravel > Unused)
        {
            pAlbedo += texture(albedoMaps, vec3(tex / GravelTile, Gravel)).rgb * pGravel;
            pBump += relief2(Gravel, tex, GravelTile, pixel) * pGravel;
            pFinish += texture(surfaceMaps, vec3(tex / GravelTile, Gravel)).rg * pGravel;
        }

        if (pBallast > Unused)
        {
            pAlbedo += texture(albedoMaps, vec3(tex / BallastTile, Ballast)).rgb * pBallast;
            pBump += relief2(Ballast, tex, BallastTile, pixel) * pBallast;
            pFinish += texture(surfaceMaps, vec3(tex / BallastTile, Ballast)).rg * pBallast;
        }

        for (int k = PaintedFrom; k < Materials; k++)
        {
            float share = paintOf[k];
            if (share <= Unused)
                continue;
            float tile = PaintedTile[k - PaintedFrom];
            bool hex = share > HexShare && worth(tile, pixel) > 0.0;
            Hex h = hexPlain(tex / tile, tdx / tile, tdy / tile);
            if (hex)
                h = hexAt(tex / tile, wrap / tile, tdx / tile, tdy / tile);
            pAlbedo += mix(averageOf(k) * PaintedTint[k - PaintedFrom], vCover.rgb, k == PaintedFrom + 2 ? verge : 0.0) * detailHex(k, h, tex, tile, pixel) * share;
            pBump += reliefHex(k, h, tex, tile, pixel) * share;
            pFinish += nearRead(surfaceMaps, k, h, tex / tile, hex).rg * share;
        }

        // (The flat materials' share, then cliff's, laid over them.)
        float flats = painted - pCliff;
        vec3 pSurface = normalize(vec3(n.x + pBump.x / max(flats, 1e-3), n.y, n.z + pBump.y / max(flats, 1e-3)));
        if (pCliff > Unused)
        {
            vec3 grainy, cliff;
            vec2 rockFinish;
            float height;
            slopeAt(Cliff, CliffTile, n, local, pixel, grainy, cliff, rockFinish, height);
            pAlbedo += averageOf(Cliff) * grainy * pCliff;
            pFinish += rockFinish * pCliff;
            pSurface = normalize(mix(pSurface, cliff, pCliff / painted));
        }

        pAlbedo /= painted;
        pFinish /= painted;
        if (canopy > 0.0)
            pAlbedo = mix(pAlbedo, pAlbedo * shade, canopy * 0.6);
        albedo = mix(albedo, pAlbedo, painted);
        surface = normalize(mix(surface, pSurface, painted));
        finish = mix(finish, pFinish, painted);
        m.zw *= 1.0 - painted;
    }

    // The grass as it stands, by the same patches as its blades (grass_patches.glsl), under them and past them alike so nothing shows where they
    // end: turned with the season, lighter and darker, and catching the sun.
    float sward = 0.0, sunny = 1.0;
#ifndef DECK
    float own2 = 1.0 - painted;
    sward = clamp(m.x * own2 + pGrass + landOf[PaintedFrom + 2] * own2 + paintOf[PaintedFrom + 2], 0.0, 1.0) * (1.0 - rock) * (1.0 - soil);
    if (sward > 0.01)
    {
        float season = seasonDry(pc.camera.w);
        if (season > 0.0)
            albedo = mix(albedo, inSeason(albedo, turned(season, dryPatch(world.xz, pixel))), sward);
        float shown = pc.texOrigin.y > 0.0 ? sward * (1.0 - smoothstep(0.8, 1.0, dist / pc.texOrigin.w)) : 0.0;
        if (shown > 0.01)
        {
            float stands = standsAt(world.xz, pixel);
            albedo *= 1.0 + PatchTone * stands * shown;
            sunny = mix(1.0, reliefSun(world.xz, stands, sun, pixel), shown);
            sward = shown;
        }
        else
            sward = 0.0;
    }
#endif

    // Under the grass's blades (Vegetation.Blades.cs), the ground's own texture shaded, as the grass over it shades it, so what shows
    // between the blades is their dark foot, not sunlit soil: its colour kept, only darker; eased off as the far grass comes in,
    // nothing past it.
    if (pc.texOrigin.y > 0.0)
    {
        float under = clamp(standing * (1.0 - painted) + pGrass, 0.0, 1.0) * (1.0 - rock) * (1.0 - soil) * (1.0 - smoothstep(FarFrom.x, FarFrom.y, dist / pc.texOrigin.y));
        albedo *= 1.0 - 0.4 * under;
    }

    // (And past them, lit as standing grass: grass_far.glsl. The kind that grows on what's there, as Vegetation.GrowField picks it; as
    // much as GroundMix.Grows has it; none where the snow's over it.)
    vec2 far = vec2(1.0);
#ifndef DECK
    float showsFar = grassFarShows(dist, pc.texOrigin.y, pc.texOrigin.w) * (1.0 - rock) * (1.0 - soil);
    if (showsFar > 0.01)
    {
        float own = 1.0 - painted;
        float meadow = m.x * own + pGrass;
        float straw = 0.8 * (landOf[PaintedFrom + 1] * own + paintOf[PaintedFrom + 1]);
        float weeds = landOf[PaintedFrom + 2] * own + paintOf[PaintedFrom + 2];
        float arid = smoothstep(0.05, 0.35, dry);
        int kind = weeds > max(meadow, straw) ? (mud > 0.15 ? FarWet : FarTall) : meadow >= straw && lawnsOf > 0.5 && pGrass < 0.5 ? FarLawn : FarMeadow;
        if (arid > 0.6)
            kind = FarBunch;
        showsFar *= clamp(meadow + straw + weeds, 0.0, 1.0);
        if (showsFar > 0.01 && shadow.weather.x > 0.0)
            showsFar *= 1.0 - clamp(snowLying(world.xz) / FarTallness[kind], 0.0, 1.0);
        if (showsFar > 0.01)
            far = mix(vec2(1.0), grassFar(kind, tex, pc.texOrigin.xz, wrap, vRelative, n, tdx, tdy, sun.y), showsFar);
    }
#endif

    // (Where the editor shows its tile's aerial photo: the ground's colour the photo's, its texture's bumps and water's shine left out.)
    vec3 photo;
    if (photoAt(world.xz, dFdx(vRelative.xz), dFdy(vRelative.xz), photo))
    {
        albedo = photo;
        surface = n;
        m.zw = vec2(0.0);
        far = vec2(1.0);
    }

    Surface s;
    s.albedo = albedo;
    s.metallic = 0.0;
    s.roughness = finish.y;
    s.normal = surface;
    s.view = -view;
    s.occlusion = finish.x * screenOcclusion(vRelative) * far.y;
    // Soil and grass at this scale are far bumpier than their maps say; water isn't.
    s.specular = mix(GroundSpecular, 1.0, clamp(m.z + m.w, 0.0, 1.0));

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, GroundKind, n);

    // Shadow from the ground's own shape: the relief is too fine for the map to resolve, and would only speckle it.
    // (And a little of it through standing grass, seen against it, as through its blades: grass_blade.frag.)
    vec3 sunHere = SunColor * far.x * sunny * sunShadow(vRelative, n, sun) * trackGroundShadow(vRelative, n, sun);
    vec3 color = shadeLight(s, sun, sunHere) + s.albedo * ThroughTint * sunHere * throughLeaf(s, sun, 2.2 * sward) + shadeAmbient(s, sun, vRelative) + shadeLocalLights(s, vRelative);

    color = applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative);

    // The editor's heatmaps: how thick what grows is (painted, or where nothing's painted the land cover's own), or how much is edited.
    if (overlay != 0u)
    {
        float lum = dot(color, vec3(0.2126, 0.7152, 0.0722));
        if (overlay == OverlayVegetation)
        {
            float grows = edits.y + (1.0 - edits.x) * vCover.a;
            color = mix(color, heat(grows) * (lum * 1.5 + 0.02), 0.6 * smoothstep(0.0, 0.03, grows));
        }
        else
        {
            float amount = overlay == OverlayPaintedGround ? edits.w : overlay == OverlayPaintedVegetation ? edits.x : overlay == OverlayShapedHeights ? edits.z : 0.0;
            color = mix(color, edited(amount) * (lum * 1.5 + 0.02), 0.65 * smoothstep(0.0, 0.02, amount));
        }
    }
    
    outColor = vec4(color, 1.0);
}
