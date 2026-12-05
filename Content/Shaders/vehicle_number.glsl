// A locomotive's road number on its number faces (VehicleMeshes: a material named Number...): each face's texture runs across it (u)
// and down it (v), room for NumberCells digits side by side; its texture set a strip of the ten digits, 0 to 9, each AtlasCells'th of
// it across. The part's push gives how many digits its number has (none: not a number face) and the digits as a whole number; they're
// centred on the face, each read from its cell of the strip, and the rest of the face left out.
// A cab gauge's digit (VehicleMeshes' Gauges: a quad on a glyph strip, its texture nought to one across it) has its glyph pushed in w
// (plus one; none, nought): the strip GlyphCells cells across (0 to 9, blank, minus, point), its quad reading its glyph's cell.

const float NumberCells = 5.0;
const float AtlasCells = 10.0;
const float GlyphCells = 13.0;

// Where on a number face's strip to read (number: x its digits' count, y its digits; a face that isn't one, x nought: where it was),
// with how that changes across the screen (its digits' edges don't jump the strip's mips); left out, where no digit is.
bool numberUv(vec2 uv, vec4 number, out vec2 strip, out vec2 dx, out vec2 dy)
{
    strip = uv;
    dx = dFdx(uv);
    dy = dFdy(uv);
    if (number.w > 0.5)
    {
        // (Kept off its cell's edges by half a texel at the top mip, so its neighbours don't bleed in.)
        strip = vec2((number.w - 1.0 + clamp(uv.x, 0.002, 0.998)) / GlyphCells, uv.y);
        dx.x /= GlyphCells;
        dy.x /= GlyphCells;
        return true;
    }
    if (number.x < 0.5)
        return true;
    float cell = (uv.x - (0.5 - number.x / (2.0 * NumberCells))) * NumberCells;
    float k = floor(cell);
    float digit = mod(floor((number.y + 0.5) / pow(10.0, number.x - 1.0 - k)), 10.0);
    strip = vec2((digit + fract(cell)) / AtlasCells, uv.y);
    vec2 scale = vec2(NumberCells / AtlasCells, 1.0);
    dx *= scale;
    dy *= scale;
    return cell >= 0.0 && cell < number.x;
}

// A gauge's glyph's alpha to cut at half (number.w: a glyph; anything else, as it was): smaller mips average its thin strokes below
// half, so the further away (its mip level, from the strip's size and how it changes across the screen) the more it's raised; then
// its edge made crisp over about a pixel, so the cut doesn't leave it ragged.
float glyphAlpha(float a, vec4 number, vec2 size, vec2 dx, vec2 dy)
{
    if (number.w < 0.5)
        return a;
    float lod = log2(max(max(length(dx * size), length(dy * size)), 1e-6));
    a *= 1.0 + max(lod, 0.0) * 0.25;
    return (a - 0.5) / max(fwidth(a), 1e-4) + 0.5;
}
