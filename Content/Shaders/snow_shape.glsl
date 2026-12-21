// Lying snow's shape, with nothing of the frame's own: its noise, how deep it lies on open ground (gentle dunes across the wind), and
// the shape a train's plows cut through it. Shared by what works out the snow field (snow_field.comp) and what's shaded with snow
// (snow.glsl, weather.glsl).
#ifndef SNOW_SHAPE_GLSL
#define SNOW_SHAPE_GLSL

#include "hash.glsl"

// A whole-number hash of a cell (integer arithmetic, so it's as good a thousand kilometres out as at the origin).
uint weatherHashCell(ivec2 c)
{
    return lowbias32(uint(c.x) * 0x8da6b343u ^ uint(c.y) * 0xd8163841u);
}

// The same for a cell of a grid in three dimensions.
uint weatherHashCell3(ivec3 c)
{
    return weatherHashCell(ivec2(c.x, c.y) + ivec2(int(uint(c.z) * 0xcb1ab31fu), int(uint(c.z) * 0x9e3779b9u)));
}

// Three numbers 0 to 1 from a hash.
vec3 weatherRandom3(uint h)
{
    uint a = h * 0x2c1b3c6du;
    uint b = (h ^ (h >> 13)) * 0x297a2d39u;
    uint c = (h ^ (h >> 7)) * 0x6a09e667u;
    return vec3(float(a >> 8), float(b >> 8), float(c >> 8)) / 16777216.0;
}

// 0 to 1, the same all through the cell a point's in.
float weatherHash(vec2 p)
{
    return float(weatherHashCell(ivec2(floor(p))) >> 8) / 16777216.0;
}

// Smooth noise, about 0 to 1 around a half: gradient noise (a slope picked per corner, blended with a quintic), so it has no flat spots
// or creases at the cells' edges for the shading taken from it to pick out as a grid.
float weatherNoise(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = p - i;
    ivec2 c = ivec2(i);
    vec2 u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    float g00 = float(weatherHashCell(c)) * (6.28318530718 / 4294967296.0);
    float g10 = float(weatherHashCell(c + ivec2(1, 0))) * (6.28318530718 / 4294967296.0);
    float g01 = float(weatherHashCell(c + ivec2(0, 1))) * (6.28318530718 / 4294967296.0);
    float g11 = float(weatherHashCell(c + ivec2(1, 1))) * (6.28318530718 / 4294967296.0);
    float n00 = dot(vec2(cos(g00), sin(g00)), f);
    float n10 = dot(vec2(cos(g10), sin(g10)), f - vec2(1.0, 0.0));
    float n01 = dot(vec2(cos(g01), sin(g01)), f - vec2(0.0, 1.0));
    float n11 = dot(vec2(cos(g11), sin(g11)), f - vec2(1.0, 1.0));
    return clamp(0.5 + mix(mix(n00, n10, u.x), mix(n01, n11, u.x), u.y) * 1.2, 0.0, 1.0);
}

// A second grid turned off the first's, so two scales of noise never line up.
const mat2 DriftTurn = mat2(0.8, 0.6, -0.6, 0.8);

// A place in a wind's frame (metres; the way it blows, a unit vector): x across the wind, y along it.
vec2 windFrame(vec2 world, vec2 way)
{
    vec2 across = vec2(-way.y, way.x);
    return vec2(dot(world, across), dot(world, way));
}

// The snow's shaped for one of WindWays fixed ways the wind can blow, each the two nearest the wind's own blended by how near it is
// to each (k: which; share: how much), so as the wind swings its dunes and drifts fade from one lie to the next, never jumping (a
// pattern turned with the wind itself, about anywhere, would sweep across the land as it turned).
const int WindWays = 16;

void windWays(vec2 wind, out vec2 first, out vec2 second, out float share)
{
    float step = 6.2831853 / float(WindWays);
    float angle = atan(wind.y, wind.x) / step;
    float k = floor(angle);
    share = angle - k;
    first = vec2(cos(k * step), sin(k * step));
    second = vec2(cos((k + 1.0) * step), sin((k + 1.0) * step));
}

// Its dunes' height (0 to 1) at a place for wind blowing one way.
float dunesFor(vec2 world, vec2 way)
{
    vec2 w = windFrame(world, way);
    vec2 p = vec2(w.x / 22.0, w.y / 8.0);
    float dune = weatherNoise(p) * 0.65 + weatherNoise(DriftTurn * p * 2.7) * 0.35;
    // (Steeper on the lee: the crest pushed downwind by how high it already stands.)
    float lee = weatherNoise(vec2(p.x, p.y - dune * 0.35));
    return mix(dune, lee, 0.5);
}

// How deep snow lies on open ground at a place (metres; world: x east, z south), for snow this deep on the whole: gentle, as fields of it
// are (within about a fifth of its depth, from wind-tracked field data, not the drifts behind things: snow_field.comp): low dunes with
// their crests across the wind, a gentle slope up from the windward and a steeper face down the lee, eight metres or so apart and a few
// times that long, and broad swells under them.
float snowLyingAt(vec2 world, vec2 wind, float depth)
{
    vec2 first, second;
    float share;
    windWays(wind, first, second, share);
    float dune = mix(dunesFor(world, first), dunesFor(world, second), share);
    float swell = weatherNoise(DriftTurn * world / 70.0);
    return depth + min(depth * 0.2, 0.4) * (dune * 2.0 - 1.0) + depth * 0.12 * (swell * 2.0 - 1.0);
}

// The track (TrackMesh): the rails' heads over the formation (metres, RailTop), and how far each head's inner and outer faces are from the
// track's middle.
const float SnowRailTop = 0.685;
const float SnowRailInner = 0.7175, SnowRailOuter = 0.792;

// What a train's plows leave at a distance across the track (r, metres from its middle), snow this deep beside it (undisturbed, metres):
// how high the snow's top is over the formation (the ground under the track), and how much of it's thrown (0 to 1: the banks and what's
// spattered past them) and packed (1 in the cut). Its lumps are the world's, so they run on unbroken from one piece of track to the next:
// wall, where the cut's wall is on this side (world metres, x east and z south: the nearest point of the track's middle pushed out to
// it), and here, the place itself. Across from the middle: the snow between the rails cut a few centimetres under their heads (the rails
// show as lines in it); the flangeways, inside each rail, cut deeper (the flanger's groove); a lumpy ridge of what the flanger threw just
// outside each rail; the cut's floor over the ballast's shoulders; its walls near upright (packed snow stands), two metres and a bit
// out, wavering along the line; and past them the bank the wedge threw, up to half again the snow's depth over it, lumpy, falling off
// over a few metres, with thrown snow spattered a dozen metres beyond.
const float PlowedWall = 2.3;

// How high the track's ballast stands over its formation at a distance across it (r, metres from its middle: TrackMesh's bed, its top
// flat to its shoulders, its sides one in two down to its toes). The snow field's ground is the bed's top where it lies (snow_beds.vert),
// so the plows' cut, shaped over the formation, is taken down by this to be over the ground there.
const float SnowBedTop = 0.458, SnowBedShoulder = 1.6005;

float bedOver(float r)
{
    return clamp(SnowBedTop - max(r - SnowBedShoulder, 0.0) * 0.5, 0.0, SnowBedTop);
}

float plowedTop(float r, vec2 wall, vec2 here, float depth, out float thrown, out float packed)
{
    float wallAt = PlowedWall + (weatherNoise(wall * 0.45) - 0.5) * 0.45;
    float floorTop;
    if (r < SnowRailInner - 0.095)
        floorTop = SnowRailTop - 0.035;
    else if (r < SnowRailOuter + 0.01)
        floorTop = SnowRailTop - 0.12;
    else if (r < 1.15)
        floorTop = SnowRailTop - 0.03 + 0.07 * weatherNoise(here * 2.3 + 3.0) * smoothstep(SnowRailOuter, 0.95, r) * (1.0 - smoothstep(1.0, 1.15, r));
    else
        floorTop = SnowRailTop - 0.05 + (r - 1.15) * 0.04;
    floorTop = min(floorTop, depth);

    float wallFloor = min(SnowRailTop - 0.05 + (wallAt - 1.15) * 0.04, depth);
    float bank = max(depth - wallFloor, 0.0) * mix(0.5, 1.5, weatherNoise(wall * 0.18 + 7.0));
    float x = r - wallAt;
    float falls = 1.0 + 4.0 * mix(0.7, 1.3, weatherNoise(wall * 0.3 + 1.0));
    float rises = smoothstep(0.0, 0.35, x);
    float banked = bank * rises * (1.0 - smoothstep(1.0, 1.0 + falls, x));
    // (Its heaps broken into lumps, as thrown snow lands.)
    banked *= mix(0.75, 1.25, weatherNoise(here * 1.7 + 11.0));
    float spatter = 0.06 * (1.0 - smoothstep(1.0, 12.0, x)) * weatherNoise(here * 2.1 + 5.0) * smoothstep(0.05, 0.2, depth);
    float outside = depth + banked + spatter * rises;

    packed = 1.0 - rises;
    thrown = rises * (1.0 - smoothstep(1.0 + falls, 12.0, x));
    return x < 0.0 ? floorTop : mix(wallFloor, outside, rises);
}

// What a road plow leaves at a distance across a road (r, metres from its middle; half: its half width with its shoulders), snow this
// deep beside it: the road scraped to its surface (nothing left to stand over it), and past a little more scraped off its shoulder, the
// windrow its blade rolled off, sloping up from the cleared edge, as high as the snow it moved (the road's half width of it, heaped over
// a couple of metres: up to about its depth again over the snow), lumpy, falling off over a few metres; how much of it's thrown, and
// packed (1 on the road). Its edge wavers along the road (wall: the road's edge here, world metres; here, the place itself).
float plowedRoad(float r, float half_, vec2 wall, vec2 here, float depth, out float thrown, out float packed)
{
    float wallAt = half_ + 0.3 + (weatherNoise(wall * 0.45) - 0.5) * 0.4;
    float bank = depth * clamp(half_ / 3.0, 0.5, 1.3) * mix(0.7, 1.3, weatherNoise(wall * 0.18 + 7.0));
    float x = r - wallAt;
    float falls = 1.5 + 2.5 * weatherNoise(wall * 0.3 + 1.0);
    float rises = smoothstep(0.0, 0.4 + depth, x);
    float banked = bank * rises * (1.0 - smoothstep(0.6, 0.6 + falls, x)) * mix(0.8, 1.2, weatherNoise(here * 1.7 + 11.0));
    packed = 1.0 - rises;
    thrown = rises * (1.0 - smoothstep(0.6 + falls, 6.0, x));
    return x < 0.0 ? 0.0 : (depth + banked) * rises;
}

#endif
