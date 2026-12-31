// The land cover and what's painted over it, as the ground (terrain.frag) reads it: the
// TerrainCover buffers at set 3.

// The land cover's splats (TerrainCover): the tile the window's centred on, whether the vegetation's heatmap is shown, then which layer each tile of the window is (its low 16
// bits, its splat's; its high 16, its paint's; 0: none), and every layer's cells,
// SplatCells a side, rows north to south, three words each: the ground's colour (square-rooted, in RGB; tree canopy in A); how much of it
// each of its four materials is, a byte each; then which they are, four bits each, how much of it's water, a byte, and how dry the land is
// (0 humid to 1 arid), a byte whose last two bits are how much of it's lawns.
layout(std430, set = 3, binding = 0) readonly buffer CoverTiles { uint coverTile[]; };
layout(std430, set = 3, binding = 1) readonly buffer CoverCells { uint coverCell[]; };
// The edits of tiles edited in the editor (TileEdits.Pack), in slots (PaintSquares): a tile's table, which slot each PaintSquare-cell square of
// it is in (counting from 1; 0: nothing there), rows north to south; and the squares, rows north to south, three words a cell: how much of it
// each of its four materials is, a byte each; which they are, four bits each; then what vegetation's painted (0: the cover's own,
// untouched), how thick it is, how much its heights are shaped, and how much of it's painted by hand.
layout(std430, set = 3, binding = 2) readonly buffer PaintCellsBuffer { uint paintCell[]; };
const int CoverWindow = 256;
const int SplatCells = 128;
const float SplatCell = 16.0; // metres
const int PaintCells = 1024;
const float PaintCell = 2.0; // metres
const int PaintSquare = 64;
const uint PaintSlotWords = 12288u; // a square's cells, three words each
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

// Where a cell of a tile with edits (its table's slot, counting from 1; cells east and south in the tile) is in the buffer; false where its
// square has none.
bool paintPlace(uint layer, ivec2 l, out uint at)
{
    ivec2 square = l / PaintSquare;
    uint slot = paintCell[(layer - 1u) * PaintSlotWords + uint(square.y * (PaintCells / PaintSquare) + square.x)];
    ivec2 c = l - square * PaintSquare;
    at = slot == 0u ? 0u : (slot - 1u) * PaintSlotWords + uint(c.y * PaintSquare + c.x) * 3u;
    return slot != 0u;
}

// Where an edits cell (cells east, and south, from the origin) is in the buffer; false where there are none.
bool paintCellIn(ivec2 c, out uint at)
{
    ivec2 l;
    uint layer = windowWord(c, PaintCells, l) >> 16;
    at = 0u;
    return layer != 0u && paintPlace(layer, l, at);
}

// What's painted at a place: how much of it each of the ground's materials is (GroundTextures.Materials' order), 0 to 1.
const int MaterialsMost = 16;
float paintOf[MaterialsMost];

void clearPaint()
{
    for (int m = 0; m < MaterialsMost; m++)
        paintOf[m] = 0.0;
}

// An edits cell's vegetation: whether any's painted (1 or 0) and how thick; how much its heights are shaped; and how much of its ground is
// painted by hand (the rest of it what lies beside track and roads).
vec4 paintMore(uint at)
{
    uint more = paintCell[at + 2u];
    return vec4((more & 0xFFu) != 0u ? vec2(1.0, float((more >> 8) & 0xFFu) / 255.0) : vec2(0.0), vec2(uvec2(more >> 16, more >> 24) & 0xFFu) / 255.0);
}

// The edits at a place (world metres), blended between the four cells round it: its materials (paintOf), its vegetation and shaping
// (more: paintMore's); how much of it is painted, all told.
float paintAt(vec2 p, out vec4 more)
{
    vec2 q = p / PaintCell - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    clearPaint();
    more = vec4(0.0);
    float painted = 0.0;
    // (Where the four are in one square, all but a cell's width along its edges, its slot's looked up once, as groundAt does.)
    ivec2 l;
    uint layer = windowWord(c, PaintCells, l) >> 16;
    bool together = l.x % PaintSquare < PaintSquare - 1 && l.y % PaintSquare < PaintSquare - 1;
    uint base = 0u;
    if (together && (layer == 0u || !paintPlace(layer, l, base)))
        return 0.0;
    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        uint at = base + uint(o.y * PaintSquare + o.x) * 3u;
        if (!together && !paintCellIn(c + o, at))
            continue;
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        more += paintMore(at) * w;
        uint amounts = paintCell[at];
        if (amounts == 0u)
            continue;
        vec4 share = unpackUnorm4x8(amounts) * w;
        uint which = paintCell[at + 1u];
        for (int s = 0; s < 4; s++)
            paintOf[(which >> (4 * s)) & 0xFu] += share[s];
        painted += dot(share, vec4(1.0));
    }
    return painted;
}

// The land's own mix of the ground's materials at a place (groundAt), as paintOf; its last (LandsOwn) the bare part of land with no mix of
// its own, in the land cover's colour (GroundMix).
float landOf[MaterialsMost];
const int LandsOwn = 15;
// How much of the grass there is lawns (0 to 1).
float lawnsOf;

// A cell's words added in, weighing w: its colour, and its materials (landOf; water and how dry it is in materials' z and w).
void takeCell(uint at, float w, inout vec4 cover, inout vec4 materials)
{
    vec4 colour = unpackUnorm4x8(coverCell[at]);
    colour.rgb *= colour.rgb;
    cover += colour * w;
    vec4 share = unpackUnorm4x8(coverCell[at + 1u]) * w;
    uint more = coverCell[at + 2u];
    for (int s = 0; s < 4; s++)
        landOf[(more >> (4 * s)) & 0xFu] += share[s];
    materials.zw += unpackUnorm4x8(more).zw * w;
    lawnsOf += float((more >> 24) & 3u) / 3.0 * w;
}

// A cell of the splats (cells east, and south, from the origin), if its tile has one.
bool splatAt(ivec2 c, out uint at)
{
    ivec2 l;
    uint layer = windowWord(c, SplatCells, l) & 0xFFFFu;
    at = layer == 0u ? 0u : ((layer - 1u) * uint(SplatCells * SplatCells) + uint(l.y * SplatCells + l.x)) * 3u;
    return layer != 0u;
}

// The ground's colour and materials (landOf; materials: x its grass, y LandsOwn, z water, w how dry the land is) at a place (world
// metres: x east, z south), blended between the four cells round it. Where the
// four are in one tile (all but a cell's width along its edges) its slot's looked up once and the four read from it straight.
void groundAt(vec2 p, out vec4 cover, out vec4 materials)
{
    vec2 q = p / SplatCell - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    cover = vec4(0.0);
    materials = vec4(0.0);
    for (int k = 0; k < MaterialsMost; k++)
        landOf[k] = 0.0;
    lawnsOf = 0.0;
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
                uint at = (base + uint((l.y + o.y) * SplatCells + l.x + o.x)) * 3u;
                takeCell(at, (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y), cover, materials);
            }
            materials.xy = vec2(landOf[0], landOf[LandsOwn]);
            return;
        }
    }

    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        uint at;
        if (!splatAt(c + o, at))
            continue;
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        takeCell(at, w, cover, materials);
        total += w;
    }
    if (total > 1e-4)
    {
        cover /= total;
        materials.zw /= total;
        lawnsOf /= total;
        for (int k = 0; k < MaterialsMost; k++)
            landOf[k] /= total;
    }
    else
    {
        cover = vec4(0.078, 0.100, 0.044, 0.0); // grassland
        landOf[0] = 1.0;
    }
    materials.xy = vec2(landOf[0], landOf[LandsOwn]);
}

