// The loose stones on the ballast near the camera (stone.vert, shadow_stone.vert; TrackMeshes.DrawStones): each tie near the camera drawn
// with a handful round it, each placed, sized and turned by the tie's number and its own, so no two ties' are alike and they're always
// where they were. Banked along the tie's sides, some up on its edge or its top; loose between it and the next; and down the shoulders.

// How far from the camera the last of them are (metres; TrackMeshes.StoneReach): each shrinks away a little before it, some sooner.
const float StoneReach = 12.0;

// The track's section (TrackMesh, metres): its tie's top and the ballast's between them over the formation, the shoulder's edge, half a
// tie's length, half its width; the rails' middles (TrackCant.RailCentres) and half of that.
const float BedTieTop = 0.483;
const float BedCrib = 0.458;
const float BedShoulder = 1.6005;
const float BedTieHalf = 1.2955;
const float BedTieSide = 0.115;
const float BedRail = 0.755;
const float BedCant = 0.7493;

// Under concrete ties (TrackMesh.CastShape), half as wide as this where they come out of the bed, and this far from one's middle to midway to
// the next: the bed dips between the rails (TrackMesh.Dip), and their tops a little less (concrete_ties.py).
const float CastShape = 9.0;
const float CastSide = 0.121;
const float CastGap = 0.305;
float bedDip(float x)
{
    x = abs(x);
    return x > 0.54 ? mix(0.008, 0.0, clamp((x - 0.54) / 0.08, 0.0, 1.0)) : x > 0.34 ? mix(0.032, 0.008, (x - 0.34) / 0.20) : mix(0.036, 0.032, clamp((x - 0.26) / 0.08, 0.0, 1.0));
}
float castTop(float x)
{
    return mix(-0.035, 0.011, smoothstep(0.28, 0.56, abs(x)));
}

// How many stones each tie has (TrackMeshes.StonesEach), and the first of them that are on its top, between it and the next, and past
// its ends.
const int TopStones = 44;
const int CribStones = 56;
const int EndStones = 76;

uint stoneState;
float stoneRandom()
{
    stoneState = stoneState * 747796405u + 2891336453u;
    uint w = ((stoneState >> ((stoneState >> 28u) + 4u)) ^ stoneState) * 277803737u;
    return float((w >> 22u) ^ w) * (1.0 / 4294967296.0);
}

struct Stone
{
    vec3 centre;  // relative to the camera
    mat3 turn;
    float size;   // half how big it is (metres): 0 for one not there
    float across; // how far across the track it is
    float number; // its own, 0 to 1
};

// One of a tie's stones: offset the tile's corner relative to the camera; the rest the tie's (TieInstance).
Stone stoneOf(int index, vec3 offset, vec4 topSeed, vec2 direction, vec2 stretch, float shape, float anchored, vec2 shoulders)
{
    stoneState = floatBitsToUint(topSeed.w + 1.0) * 1664525u + uint(index) * 1013904223u;
    stoneRandom();
    float a = stoneRandom(), b = stoneRandom(), c = stoneRandom(), d = stoneRandom(), e = stoneRandom();
    vec3 along = vec3(direction.x, 0.0, direction.y);
    vec3 flatAcross = vec3(direction.y, 0.0, -direction.x);
    float rollSin = stretch.y, rollCos = sqrt(max(1.0 - rollSin * rollSin, 0.0));
    vec3 across = flatAcross * rollCos - vec3(0.0, rollSin, 0.0);
    vec3 up = vec3(0.0, rollCos, 0.0) + flatAcross * rollSin;
    bool plain = abs(stretch.x - 1.0) < 1e-4; // (a tie, not a turnout's timber)
    float half_ = BedTieHalf * stretch.x;
    float side = b < 0.5 ? -1.0 : 1.0;
    bool concrete = shape > CastShape - 0.5;
    float beside = concrete ? CastSide : BedTieSide, midway = concrete ? CastGap : 0.2475;

    Stone s;
    s.number = e;
    s.size = mix(0.011, 0.027, d * d);
    float x, z, lift = 0.0;
    vec3 place;
    bool there = true;
    if (index >= TopStones && index < CribStones)
    {
        // (On its top: a few ties have many, most none or one; none by the plates.)
        float strewn = fract(topSeed.w * 71.37);
        x = (a * 2.0 - 1.0) * half_ * 0.97;
        z = (c * 2.0 - 1.0) * BedTieSide * 0.9;
        there = plain && b < strewn * strewn * strewn && abs(abs(x) - BedRail) > 0.21;
        place = topSeed.xyz + across * x + along * z + up * (s.size * 0.4 + (concrete ? castTop(x) : 0.0));
    }
    else
    {
        if (index < TopStones)
        {
            x = (a * 2.0 - 1.0) * half_;
            z = side * (beside + 0.004 + c * c * 0.05);
            lift = (1.0 - c) * 0.014;
        }
        else if (index < EndStones)
        {
            x = (a * 2.0 - 1.0) * half_;
            z = side * mix(beside + 0.03, midway, c);
        }
        else
        {
            x = side * (half_ + 0.01 + (plain ? a * a * 1.25 : a * 0.26));
            z = (c * 2.0 - 1.0) * midway;
        }
        // (The bed's height there: level across, falling away past its shoulder to the formation, its high side raised with canted track:
        // TrackMesh.Regrade. A turnout's timber's isn't middled under it: its shoulders are given, x its left's (TieInstance.Shoulders).)
        bool given = shoulders.x != 0.0 || shoulders.y != 0.0;
        float past = given ? max(x - shoulders.x, -x - shoulders.y) : plain ? abs(x) - BedShoulder : 0.0;
        float high = BedCrib - max(past, 0.0) * 0.5;
        if (given)
            high = max(high, 0.0);
        if (concrete)
            high -= bedDip(x);
        float raised = abs(rollSin) * BedCant;
        float bed = high + max(0.0, raised - x * rollSin / rollCos) * clamp(high / BedCrib, 0.0, 1.0) - raised;
        place = topSeed.xyz - up * BedTieTop + flatAcross * x + along * z + vec3(0.0, bed + lift + s.size * 0.25, 0.0);
    }

    // (None up through an oil mat (TieInstance.Anchored): a few kicked on to it, lying where it sags.)
    float out_ = abs(x);
    if (out_ < BedRail ? anchored > 1.5 : anchored > 3.5 && out_ < 1.26)
    {
        there = fract(e * 37.7) < 0.035 && abs(out_ - BedRail) > 0.24;
        place = topSeed.xyz + across * x + along * z + up * ((concrete ? mix(max(castTop(x), -0.024) + 0.004, 0.0095, clamp((abs(z) - 0.125) / 0.10, 0.0, 1.0))
            : mix(0.0095, -0.009, clamp((abs(z) - BedTieSide) / 0.13, 0.0, 1.0))) + s.size * 0.4);
    }

    s.across = x;
    s.centre = offset + place;
    float goes = StoneReach * (0.55 + 0.45 * e);
    s.size *= there ? 1.0 - smoothstep(goes * 0.8, goes, length(s.centre)) : 0.0;
    // (Turned any way: a unit quaternion's.)
    float u = stoneRandom(), v = stoneRandom() * 6.2831853, w = stoneRandom() * 6.2831853;
    vec4 q = vec4(sqrt(1.0 - u) * sin(v), sqrt(1.0 - u) * cos(v), sqrt(u) * sin(w), sqrt(u) * cos(w));
    s.turn = mat3(1.0 - 2.0 * (q.y * q.y + q.z * q.z), 2.0 * (q.x * q.y + q.z * q.w), 2.0 * (q.x * q.z - q.y * q.w),
        2.0 * (q.x * q.y - q.z * q.w), 1.0 - 2.0 * (q.x * q.x + q.z * q.z), 2.0 * (q.y * q.z + q.x * q.w),
        2.0 * (q.x * q.z + q.y * q.w), 2.0 * (q.y * q.z - q.x * q.w), 1.0 - 2.0 * (q.x * q.x + q.y * q.y));
    return s;
}
