// The land cover and what's painted over it, as the ground (terrain.frag) reads it: the
// TerrainCover buffers at set 3.

// The land cover's splats (TerrainCover): the tile the window's centred on, whether the vegetation's heatmap is shown, then which layer each tile of the window is (its low 16
// bits, its splat's; its high 16, its paint's; 0: none), and every layer's cells,
// SplatCells a side, rows north to south, two words each: the ground's colour (square-rooted, in RGB; tree canopy in A) and how much of
// each texture (grass, bare earth, water; how dry the land is, 0 humid to 1 arid, in the fourth).
layout(std430, set = 3, binding = 0) readonly buffer CoverTiles { uint coverTile[]; };
layout(std430, set = 3, binding = 1) readonly buffer CoverCells { uint coverCell[]; };
// The edits of tiles edited in the editor (TileEdits.Pack): PaintCells a side, rows north to south, three words each: how much of it
// is grass, dirt, cliff and bare; then sand, what vegetation's painted (0: the cover's own, untouched), how thick it is, and how much
// its heights are shaped; then gravel and ballast.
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

// An edits cell (cells east, and south, from the origin): its seven materials (grass, dirt, cliff, bare in a; sand in b.x; gravel and
// ballast in g), how much of it has vegetation painted (1 or 0) and how thick (in b.y, b.z), and how much its heights are shaped (b.w);
// zeros where nothing's edited.
void paintCellAt(ivec2 c, out vec4 a, out vec4 b, out vec2 g)
{
    ivec2 l;
    uint layer = windowWord(c, PaintCells, l) >> 16;
    a = vec4(0.0);
    b = vec4(0.0);
    g = vec2(0.0);
    if (layer == 0u)
        return;
    uint at = ((layer - 1u) * uint(PaintCells * PaintCells) + uint(l.y * PaintCells + l.x)) * 3u;
    a = unpackUnorm4x8(paintCell[at]);
    uint second = paintCell[at + 1u];
    uint kind = (second >> 8) & 0xFFu;
    float density = float((second >> 16) & 0xFFu) / 255.0;
    b = vec4(float(second & 0xFFu) / 255.0, kind != 0u ? 1.0 : 0.0, kind != 0u ? density : 0.0, float(second >> 24) / 255.0);
    uint third = paintCell[at + 2u];
    g = vec2(float(third & 0xFFu), float((third >> 8) & 0xFFu)) / 255.0;
}

// The edits at a place (world metres), blended between the four cells round it: as paintCellAt's; how much of it is painted, all told.
float paintAt(vec2 p, out vec4 a, out vec4 b, out vec2 g)
{
    vec2 q = p / PaintCell - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    a = vec4(0.0);
    b = vec4(0.0);
    g = vec2(0.0);
    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        vec4 ca, cb;
        vec2 cg;
        paintCellAt(c + o, ca, cb, cg);
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        a += ca * w;
        b += cb * w;
        g += cg * w;
    }
    return dot(a, vec4(1.0)) + b.x + g.x + g.y;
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

// How much of a place the editor's painted woods cover (an 8 m cell of them, given in PaintCell cells), and whether anything's painted
// there at all: painted Deciduous or Conifers, or the land cover's own thickened or thinned (Vegetation's TileEdits.LandCover), as
// thick as painted; anything else painted (grass, bushes, cleared) none.
float paintedCanopy(ivec2 c, out float painted)
{
    ivec2 l;
    uint layer = windowWord(c, PaintCells, l) >> 16;
    painted = 0.0;
    if (layer == 0u)
        return 0.0;
    uint second = paintCell[((layer - 1u) * uint(PaintCells * PaintCells) + uint(l.y * PaintCells + l.x)) * 2u + 1u];
    uint kind = (second >> 8) & 0xFFu;
    if (kind == 0u)
        return 0.0;
    painted = 1.0;
    return kind == 3u || kind == 4u || kind == 255u ? float((second >> 16) & 0xFFu) / 255.0 : 0.0;
}

// How much of a place (world metres) is woods, 0 to 1: its land cover's canopy (own: groundAt's a there), or what's painted over it,
// blended over the 8 m cells the vegetation grows from, as Vegetation's trees stand.
float canopyAt(vec2 p, float own)
{
    vec2 q = p / 8.0 - 0.5;
    ivec2 c = ivec2(floor(q));
    vec2 f = q - vec2(c);
    float woods = 0.0, painted = 0.0;
    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y);
        float here;
        woods += paintedCanopy((c + o) * 4, here) * w;
        painted += here * w;
    }
    return woods + (1.0 - painted) * own;
}
