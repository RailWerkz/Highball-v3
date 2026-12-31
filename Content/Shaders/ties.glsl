// How each wood tie lies a little differently from the next (tie.vert, and its shadow, shadow_tie.vert): turned a degree or less, and
// slid along itself a few centimetres at its ends only, so it still has its plates where they are. shape: TieInstance.Shape.
// (A cast concrete one, TrackMesh.CastShape: laid true.)
const float CastShape = 9.0;

vec3 tieLies(vec3 p, float shape, float seed)
{
    if (shape < 0.5 || shape > CastShape - 0.5)
        return p;
    float turn = (fract(seed * 41.3) - 0.5) * 0.030;
    float slide = (fract(seed * 97.7) - 0.5) * 0.09;
    p.x += slide * smoothstep(0.98, 1.24, abs(p.x));
    p.z += turn * p.x;
    return p;
}

// What holds the rail down (fastenings.glb, TrackMesh.Fastenings): each piece's number is in its material's code, past the part's own:
// 1 the plate, 2 to 9 its spikes (the line spikes, field side then gauge, then the hold-downs), 10 and 11 the anchors, 12 a rail joint's
// gap; on a concrete tie 13 the shoulders, 14 the clips, 15 the insulators, 16 the pads (TrackMesh.Clips); 17 a frog's plates' spikes, 18 an oil mat's bolts (TrackMesh.Fittings); the same past SimplePieces for further off, those hidden within reach of the camera and the others past it.
const int SimplePieces = 20;

int pieceOf(float code)
{
    return int((code - floor(code + 0.5)) * 100.0 + 0.5);
}

float pieceRandom(float seed, int piece, float side, uint what)
{
    uint state = floatBitsToUint(seed + 1.0) * 1664525u + uint(piece) * 1013904223u + (side > 0.0 ? 77003u : 0u) + what * 715225739u;
    state = state * 747796405u + 2891336453u;
    uint w = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return float((w >> 22u) ^ w) * (1.0 / 4294967296.0);
}

// A piece's corner where this tie has it: two of its line spikes always, one either side of the rail and cornerwise, the others and the
// hold-downs only here and there, their holes left empty; some worked up out of the wood; anchors only where it's given them. One it
// hasn't is drawn in to a point, inside the tie. away: how far the tie is from the camera; reach: how far the full ones are drawn.
vec3 pieceLies(vec3 p, int piece, float shape, float seed, float anchored, float away, float reach)
{
    const vec3 Gone = vec3(0.0, -0.09, 0.0);
    bool simple = piece > SimplePieces;
    if (piece == 0 || piece == 12)
        return p;
    if (simple == (away < reach))
        return Gone;
    if (simple)
        piece -= SimplePieces;
    if (piece == 1 || piece > 12)
        return p;
    float side = p.x > 0.4 ? 1.0 : p.x < -0.4 ? -1.0 : 0.0; // (which rail's; 0 for a plate by itself)
    if (piece >= 10)
    {
        if (mod(anchored, 2.0) < 0.5)
            return Gone;
        // (Against the tie, as it's turned.)
        p.z += tieLies(p, shape, seed).z - p.z;
        return p;
    }
    int hole = piece - 2;
    float chance = pieceRandom(seed, piece, side, 1u);
    if (hole < 4)
    {
        bool first = pieceRandom(seed, 0, side, 2u) < 0.5;
        bool pair = first ? hole == 0 || hole == 3 : hole == 1 || hole == 2;
        if (chance > (pair ? 0.985 : 0.30))
            return Gone;
    }
    else if (chance > 0.22)
        return Gone;
    float up = pieceRandom(seed, piece, side, 3u);
    // (None worked up under an oil mat: TieInstance.Anchored.)
    p.y += up > 0.86 && anchored < 1.5 ? mix(0.005, 0.020, (up - 0.86) / 0.14) : up * 0.0035;
    vec2 lean = vec2(pieceRandom(seed, piece, side, 4u), pieceRandom(seed, piece, side, 5u)) - 0.5;
    p.xz += lean * 0.16 * p.y;
    return p;
}
