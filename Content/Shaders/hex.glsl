// Shared by the ground (terrain_ground.glsl) and the roads (track.frag); needs noise.glsl's hash.

// --- Hex tiling (after Mikkelsen 2022, "Practical Real-Time Hex-Tiling", as SmartImposter lays its ground; MIT). ---
// The near scale of grass, earth and desert is read three times, from the corners of the triangle of a lattice it stands in,
// each corner its own random turn and offset of the map, blended by how near it is (sharpened, so the blend doesn't wash the
// grain out). No two neighbouring patches show the same part of the map the same way round, so no repeat ever lines up.
//
// The lattice is a triangle one squashed a little (HexSkew 8/7, not 2/sqrt 3) so it fits WorldRenderer.TexturePeriod a whole
// number of times for every tile here (3, 4, 6 and 12 m at HexRate 2): where the texture coordinates wrap, its corners land on
// corners again, and their randoms are taken from where they are in the world (worked out exactly, in whole corners), so
// nothing jumps when the camera crosses a wrap.
const float HexRate = 2.0;
const float HexSkew = 8.0 / 7.0;
const float HexSharp = 5.0;

struct Hex
{
    vec2 uv[3];
    vec2 turn[3]; // each corner's cos and sin
    vec2 from[3]; // from each corner to the place, unturned (repeats), and each's random offset
    vec2 shift[3];
    vec3 w;
    vec2 dx, dy;  // the unturned coordinate's footprint, for each read's blur
};

// Where a pixel of a map with this repeat stands in the lattice. p: the place in repeats (tex / tile); wrap: how many repeats
// the world is ahead of tex (the camera's place less its wrapped one, over the tile); dx, dy: p's footprint.
// halfTurns: each corner turned half round or not at all, for a map whose grain runs one way.
Hex hexAt(vec2 p, vec2 wrap, vec2 dx, vec2 dy, bool halfTurns)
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
        float angle = halfTurns ? floor(hash(id) * 2.0) * 3.14159265 : hash(id) * 6.2831853;
        vec2 offset = vec2(hash(id + ivec2(131, 17)), hash(id + ivec2(-71, 293)));
        vec2 cs = vec2(cos(angle), sin(angle));
        vec2 d = p - at;
        h.turn[i] = cs;
        h.from[i] = d;
        h.shift[i] = offset;
        h.uv[i] = vec2(cs.x * d.x - cs.y * d.y, cs.y * d.x + cs.x * d.y) + offset;
    }
    return h;
}

Hex hexAt(vec2 p, vec2 wrap, vec2 dx, vec2 dy)
{
    return hexAt(p, wrap, dx, dy, false);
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
        h.from[i] = h.shift[i] = vec2(0.0);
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
