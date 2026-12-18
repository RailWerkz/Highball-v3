// The wind on the plants (PlantWind, set 4): how far it moves a point of a plant (plant.vert, and impostor.vert its main bend).
//
// Three movements (after Sousa, GPU Gems 3 ch. 16): the whole plant's bend, pushed over from its foot, the more the higher up (its
// length kept, so it doesn't stretch), swaying about that; its branches bobbing, each at its own phase, the more the further out; and
// its leaves fluttering, quick and small, along their normals. Grass bends from its foot alone, with the gust where it stands. What it
// feels is the wind times the gust there: a field of noise blown across the world with the wind, so a gust rolls over a meadow and on
// into the trees.
//
// And the air a passing train pushes (PlantWind's pieces): from 20 mph, all of it by 30, as its speed squared, beside each of its
// vehicles everything's pushed away from it and dragged a little along, buffeting, dying away over a few metres from its side; behind its
// last, its wake drags it after the train and swirls it, dying away behind. Up to about its roof: grass and bushes all of them, a tree
// only its lower branches.
#ifndef PLANT_WIND_GLSL
#define PLANT_WIND_GLSL

layout(set = 4, binding = 0) uniform PlantWindUniforms
{
    vec4 air;        // x, z: the wind (m/s, east and south)
    vec4 gust;       // x, y: how far the gust field's been blown (metres, east and south)
    vec4 shape[64];  // each species': its model's height, its crown's reach from the trunk (at a size of 1), its bend, its flutter
    vec4 phase[64];  // each species': its sway's phase, its leaves' flutter's (radians), 1 if it's grass
    vec4 trains;     // x: how many pieces of trains' air; y: seconds, wrapped
    vec4 piece[64];  // each piece's lead (relative to the camera; w its speed, m/s) and trail (w: how much of it's felt, 0 to 1, plus 2 for a wake)
    vec4 year;       // x: the day of the year (1 to 365, and the hour's share)
    vec4 autumn[64]; // each species': the colour its leaves turn (linear), and 1 if it drops them (PlantWind.Turns)
} wind;

// A broadleaf's year (Vegetation.TurnsOf), each tree on its own days (its number: up to SeasonSpread days early or late): its leaves come
// out from LeafOut, fresh and light for a few weeks; turn from Turn over a month; fall from Fall, gone a month later; bare till spring.
const float SeasonSpread = 10.0;
const vec2 LeafOut = vec2(100.0, 132.0);
const vec2 Fresh = vec2(140.0, 175.0);
const vec2 Turn = vec2(258.0, 292.0);
const vec2 Fall = vec2(292.0, 322.0);

// A tree's leaves this time of year (species, its number): the colour they turn and how far they've turned (w); how many have fallen
// (x, 0 to 1) and how fresh they are (y). Nothing for an evergreen.
vec4 seasonOf(int species, float random, out vec2 leaves)
{
    vec4 a = wind.autumn[species];
    leaves = vec2(0.0);
    if (a.w < 0.5)
        return vec4(0.0);
    float day = wind.year.x + (random - 0.5) * 2.0 * SeasonSpread;
    leaves.x = max(smoothstep(Fall.x, Fall.y, day), 1.0 - smoothstep(LeafOut.x, LeafOut.y, day));
    leaves.y = smoothstep(LeafOut.x, LeafOut.y, day) * (1.0 - smoothstep(Fresh.x, Fresh.y, day));
    vec3 colour = mix(a.rgb, vec3(0.92, 0.62, 0.10), fract(random * 7.31) * 0.35);
    return vec4(colour, smoothstep(Turn.x, Turn.y, day));
}


// A vehicle's half width (metres), how far below its couplers its rails are, and from how high over them to how high its air reaches.
const float TrainHalfWidth = 1.6;
const float CouplerHeight = 0.9;
const vec2 TrainAirTop = vec2(4.5, 7.5);
// From how fast to how fast (m/s: 20 and 30 mph) it comes in (TrainLeaves' the same), and the speed it's 1 at (as its square past that).
const vec2 TrainAirFrom = vec2(8.9, 13.4);
const float TrainAirAt = 25.0;

// The gust field: value noise in cells GustCell metres a side, repeating every GustCells of them (PlantWind.GustPeriod: 2048 m, which
// the plants' wrapped places' period (plant_place.glsl) is a whole number of, so it's seamless across that too).
const float GustCell = 32.0;
const float GustCells = 64.0;

float gustHash(vec2 cell)
{
    uvec2 c = uvec2(mod(cell, GustCells));
    uint h = c.x * 1597334677u ^ c.y * 3812015801u;
    h ^= h >> 16;
    h *= 2246822519u;
    h ^= h >> 13;
    return float(h & 0xFFFFu) / 65535.0;
}

float gustNoise(vec2 p)
{
    vec2 i = floor(p);
    vec2 f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(gustHash(i), gustHash(i + vec2(1.0, 0.0)), f.x), mix(gustHash(i + vec2(0.0, 1.0)), gustHash(i + vec2(1.0, 1.0)), f.x), f.y);
}

// How much of a gust's at a place (x, z, wrapped as a plant's is), 0 to 1.
float gustAt(vec2 place)
{
    vec2 p = (place - wind.gust.xy) / GustCell;
    return gustNoise(p) * 0.65 + gustNoise(p * 2.0 + 17.0) * 0.35;
}

// The species in an instance's code (Vegetation.Coded: its species, plus 64 for each ring, plus its random number).
int windSpecies(float code)
{
    return int(floor(code)) % 64;
}

// How hard the trains' air pushes a point (relative to the camera) of a plant standing at foot, and which way (across the ground: about 1
// beside a vehicle at TrainAirAt, more faster); own: its plant's own number, so neighbours buffet each their own way.
// (Beside a train, only its vehicle pushing hardest there: added up, two meeting at a gap pushed twice as hard, and the grass jolted as
// each gap went by. Its wake's added to that.)
vec2 trainPush(vec3 point, vec3 foot, float own)
{
    int count = int(wind.trains.x + 0.5);
    vec2 push = vec2(0.0);
    vec2 beside = vec2(0.0);
    float besideMost = 0.0;
    float clock = wind.trains.y;
    for (int k = 0; k < count; k++)
    {
        vec4 a = wind.piece[k * 2];
        vec4 b = wind.piece[k * 2 + 1];
        vec2 ab = b.xz - a.xz;
        float length2 = max(dot(ab, ab), 1e-4);
        float s = clamp(dot(foot.xz - a.xz, ab) / length2, 0.0, 1.0);
        vec2 off = foot.xz - (a.xz + ab * s);
        float d = length(off);
        float clear = max(d - TrainHalfWidth, 0.0);
        if (clear > 9.0)
            continue;
        float speed = a.w;
        bool wake = b.w > 1.5;
        float felt = b.w - (wake ? 2.0 : 0.0);
        float strength = smoothstep(TrainAirFrom.x, TrainAirFrom.y, speed) * min(speed * speed / (TrainAirAt * TrainAirAt), 1.8) * felt;
        float above = point.y - (mix(a.y, b.y, s) - CouplerHeight);
        strength *= 1.0 - smoothstep(TrainAirTop.x, TrainAirTop.y, above);
        vec2 outward = d > 1e-3 ? off / d : vec2(0.0);
        // (The way it's going: from its trail to its lead; a wake's from its far end to the train.)
        vec2 going = -ab * inversesqrt(length2);
        if (!wake)
        {
            float buffet = sin(clock * (5.0 + speed * 0.25) + own * 6.2831853 + dot(foot.xz, vec2(0.37, 0.29)));
            float here = strength * exp(-clear / 2.5);
            if (here > besideMost)
            {
                besideMost = here;
                beside = (outward * (0.8 + 0.4 * buffet) + going * 0.35) * here;
            }
        }
        else
        {
            float left = (1.0 - s) * (1.0 - s);
            float swirl = sin(clock * 4.0 + s * 12.0 + own * 6.2831853);
            float swirl2 = cos(clock * 3.1 + s * 9.0 + own * 4.0);
            push += (going * 0.5 + outward * swirl * 0.6 + vec2(-outward.y, outward.x) * swirl2 * 0.3) * strength * left * exp(-clear / 3.0);
        }
    }
    return push + beside;
}

// How far the wind moves a point of a plant (metres, in the world). model: the point in its model (at a size of 1, its foot at 0);
// normal: its normal, turned as the instance is; size: how big it's drawn; random: its instance's number; place: where it stands (x, z,
// wrapped); leaf: whether it's a leaf (flutters), not bark.
vec3 weatherWind(vec3 model, vec3 normal, int species, float size, float random, vec2 place, bool leaf)
{
    vec2 air = wind.air.xz;
    float speed = length(air);
    if (speed < 0.05)
        return vec3(0.0);
    vec2 dir = air / speed;
    vec2 across = vec2(-dir.y, dir.x);
    vec4 shape = wind.shape[species];
    vec4 phase = wind.phase[species];

    // (What it feels here and now: less than the wind between gusts, more in one.)
    float push = speed * mix(0.45, 1.35, gustAt(place));
    float h = clamp(model.y / shape.x, 0.0, 1.0);
    float tall = shape.x * size;
    float own = random * 6.2831853;

    if (phase.z > 0.5)
    {
        // Grass: over from its foot, as far as the push says (drag: as its square), swaying a little about that, its tips fluttering.
        float lean = min(shape.z * push * push / 150.0, 0.75);
        float sway = 1.0 + 0.25 * sin(phase.x + own);
        float flutter = sin(phase.y + own * 5.0 + model.y * 3.0) * 0.06 * min(push / 6.0, 1.0);
        vec2 off = (dir * lean * sway + across * flutter) * tall * h * h;
        float up = model.y * size;
        return vec3(off.x, -dot(off, off) / max(2.0 * up, 1e-3), off.y);
    }

    // The whole plant's bend: its top pushed so far (bend, a share of its height, at 20 m/s; as the push's square), swaying about it.
    float drag = min(push * push / 400.0, 1.6);
    float lean = shape.z * tall * drag;
    // (Swaying a third of its lean, and a little even in a breeze too light to lean it.)
    float sway = sin(phase.x + own) * (0.3 * lean + 0.1 * shape.z * tall * min(push / 5.0, 1.0));
    vec2 bend = dir * (lean + sway) * h * h;
    float up = model.y * size;
    vec3 off = vec3(bend.x, -dot(bend, bend) / max(2.0 * up, 1e-3), bend.y);

    // Its branches: bobbing, each its own way, the more the further out from the trunk and the higher.
    float out_ = clamp(length(model.xz) / shape.y, 0.0, 1.0);
    float branchPhase = dot(floor(model * 2.0), vec3(1.7, 3.1, 2.3));
    float branch = sin(phase.x * 2.0 + branchPhase + own) * 0.012 * tall * min(push / 10.0, 1.5) * out_ * h * (shape.z / 0.035);
    off += vec3(dir.x * 0.5, 1.0, dir.y * 0.5) * branch;

    // Its leaves: a quick small flutter along their normals, each card's corners their own way, so they turn as they flutter.
    if (leaf)
    {
        float leafPhase = fract(sin(dot(floor(model * 8.0), vec3(12.9898, 78.233, 37.719))) * 43758.5453) * 6.2831853;
        float flutter = sin(phase.y + leafPhase) * shape.w * 0.03 * min(push / 6.0, 1.5) * (0.3 + out_);
        off += normal * flutter;
    }

    return off;
}

// The weather's wind and the trains' air together; foot: where the plant stands (relative to the camera, as it's drawn).
vec3 windOffset(vec3 model, vec3 normal, int species, float size, float random, vec2 place, bool leaf, vec3 foot)
{
    vec3 off = weatherWind(model, normal, species, size, random, place, leaf);
    if (wind.trains.x < 0.5)
        return off;
    vec2 push = trainPush(foot + vec3(0.0, model.y * size, 0.0), foot, random);
    if (dot(push, push) < 1e-6)
        return off;
    vec4 shape = wind.shape[species];
    float h = clamp(model.y / shape.x, 0.0, 1.0);
    float tall = shape.x * size;
    float up = max(model.y * size, 1e-3);
    if (wind.phase[species].z > 0.5)
    {
        // (Grass laid over from its foot, its length kept.)
        float strength = length(push);
        vec2 lean = push / strength * min(strength * 0.5, 0.8) * tall * h * h;
        return off + vec3(lean.x, -dot(lean, lean) / (2.0 * up), lean.y);
    }
    // (A bush bent whole; a tree's branches pushed, the further out the more.)
    float out_ = clamp(length(model.xz) / shape.y, 0.0, 1.0);
    float give = tall < 6.0 ? h * min(tall, 4.0) * 0.12 : out_ * 0.3;
    vec2 bend = push * give;
    return off + vec3(bend.x, -dot(bend, bend) / (2.0 * up), bend.y);
}

#endif
