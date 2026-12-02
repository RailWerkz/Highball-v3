// A locomotive's road number on its number faces (VehicleMeshes: a material named Number...): each face's texture runs across it (u)
// and down it (v), room for NumberCells digits side by side; its texture set a strip of the ten digits, 0 to 9, each AtlasCells'th of
// it across. The part's push gives how many digits its number has (none: not a number face) and the digits as a whole number; they're
// centred on the face, each read from its cell of the strip, and the rest of the face left out.

const float NumberCells = 5.0;
const float AtlasCells = 10.0;

// Where on a number face's strip to read (number: x its digits' count, y its digits; a face that isn't one, x nought: where it was),
// with how that changes across the screen (its digits' edges don't jump the strip's mips); left out, where no digit is.
bool numberUv(vec2 uv, vec2 number, out vec2 strip, out vec2 dx, out vec2 dy)
{
    strip = uv;
    dx = dFdx(uv);
    dy = dFdy(uv);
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
