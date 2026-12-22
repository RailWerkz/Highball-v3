// The wind on the plants (PlantWind, set 4): how far it moves a point of a plant (plant.vert, and impostor.vert its main bend).
//
// Three movements (after Sousa, GPU Gems 3 ch. 16): the whole plant's bend, pushed over from its foot, the more the higher up (its
// length kept, so it doesn't stretch), swaying about that; its limbs pushed on downwind by the gust where each one is, swaying
// together; and its leaves fluttering, quick and small, along their normals. Grass bends from its foot alone, with the gust where it stands. What it
// feels is the wind times the gust there: a field of noise blown across the world with the wind, so a gust rolls over a meadow and on
// into the trees.
//
// And the air a passing train pushes (PlantWind's pieces): from 20 mph, all of it by 30, as its speed squared, beside each of its
// vehicles everything's pushed away from it and dragged a little along, buffeting, dying away over a few metres from its side; behind its
// last, its wake drags it after the train and swirls it, dying away behind. Up to about its roof: grass and bushes all of them, a tree
// only its lower branches.
#ifndef PLANT_WIND_GLSL
#define PLANT_WIND_GLSL

#include "wind_field.glsl"

// A broadleaf's year (Vegetation.TurnsOf), each tree on its own days (its number: up to SeasonSpread days early or late): its leaves come
// out from LeafOut, fresh and light for a few weeks; turn from Turn over a month; fall from Fall, gone a month later; bare till spring.
const float SeasonSpread = 10.0;
const vec2 LeafOut = vec2(100.0, 132.0);
const vec2 Fresh = vec2(140.0, 175.0);
const vec2 Turn = vec2(258.0, 292.0);
const vec2 Fall = vec2(292.0, 322.0);
// An evergreen's needles dulling toward its winter colour (when it has one) from Dull's first day to its second, and back to green
// from Green's first to its second; never more than WinterDull of the way.
const vec2 Dull = vec2(300.0, 340.0);
const vec2 Green = vec2(60.0, 110.0);
const float WinterDull = 0.35;

// A tree's leaves this time of year (species, its number): the colour they turn and how far they've turned (w); how many have fallen
// (x, 0 to 1) and how fresh they are (y). An evergreen's only its winter dulling, if it has a colour for it.
vec4 seasonOf(int species, float random, out vec2 leaves)
{
    vec4 a = wind.autumn[species];
    leaves = vec2(0.0);
    float day = wind.year.x + (random - 0.5) * 2.0 * SeasonSpread;
    if (a.w < 0.5)
    {
        if (dot(a.rgb, vec3(1.0)) <= 0.0)
            return vec4(0.0);
        float winter = max(smoothstep(Dull.x, Dull.y, day), 1.0 - smoothstep(Green.x, Green.y, day));
        return vec4(a.rgb, winter * WinterDull * (0.8 + 0.4 * fract(random * 5.17)));
    }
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

// The species in an instance's code (Vegetation.Coded: its species, plus 64 for each ring, plus its random number).
int windSpecies(float code)
{
    return int(floor(code)) % 64;
}

// How hard the trains' air pushes a point (relative to the camera) of a plant standing at foot, and which way (across the ground: about 1
// beside a vehicle at TrainAirAt, more faster); own: its plant's own number, so neighbours buffet each their own way.
// (Beside a train, only its vehicle pushing hardest there: added up, two meeting at a gap pushed twice as hard, and the grass jolted as
// each gap went by. Its wake's added to that.)
// past: as it pushed last frame (each piece back where it was then, along its way at its speed).
vec2 trainPush(vec3 point, vec3 foot, float own, bool past)
{
    int count = int(wind.trains.x + 0.5);
    vec2 push = vec2(0.0);
    vec2 beside = vec2(0.0);
    float besideMost = 0.0;
    float clock = wind.trains.y - (past ? wind.before.z : 0.0);
    for (int k = 0; k < count; k++)
    {
        vec4 a = wind.piece[k * 2];
        vec4 b = wind.piece[k * 2 + 1];
        vec2 ab = b.xz - a.xz;
        float length2 = max(dot(ab, ab), 1e-4);
        if (past)
        {
            // (It goes from b to a: last frame it was that much further back, toward b.)
            vec2 back = ab * inversesqrt(length2) * a.w * wind.before.z;
            a.xz += back;
            b.xz += back;
        }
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

vec2 trainPush(vec3 point, vec3 foot, float own)
{
    return trainPush(point, foot, own, false);
}

// How far the wind moves a point of a plant (metres, in the world). model: the point in its model (at a size of 1, its foot at 0);
// normal: its normal, turned as the instance is; size: how big it's drawn; random: its instance's number; place: where it stands (x, z,
// wrapped); leaf: whether it's a leaf (flutters), not bark.
// A tree's trunk taking up a gust (seconds behind it), and how far its limbs give on that (a share of its bend).
const float TrunkLag = 0.6;
const float LimbGive = 0.5;

// How far a push (m/s) drags a tree over, as a share of its bend: as the push's square, and a little more in a breeze.
float treeDrag(float push)
{
    return min(push * push / 300.0 + push / 40.0, 2.2);
}

// past: where the wind had it last frame (for its motion).
vec3 weatherWind(vec3 model, vec3 normal, int species, float size, float random, vec2 place, bool leaf, bool past)
{
    vec2 air = wind.air.xz;
    float speed = length(air);
    if (speed < 0.05)
        return vec3(0.0);
    vec2 dir = air / speed;
    vec2 across = vec2(-dir.y, dir.x);
    vec4 shape = wind.shape[species];
    vec4 phase = wind.phase[species];
    if (past)
        phase.xy -= wind.step[species].xy;

    // (What it feels here and now: less than the wind between gusts, more in one.)
    float push = speed * mix(0.45, 1.35, gustAt(place, past));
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

    // The whole plant's bend: its top pushed downwind (bend: a share of its height, about at 15 m/s), by the gust a moment ago where it
    // stands (the gust field's blown downwind, so that's the gust a little downwind now), the trunk taking it up late; swaying about
    // that at its own pace, and a little across.
    float trunkPush = speed * mix(0.45, 1.35, gustAt(place + dir * min(speed * TrunkLag, 12.0), past));
    float drag = treeDrag(trunkPush);
    float lean = shape.z * tall * drag;
    float sway = sin(phase.x + own) * (0.22 * lean + 0.08 * shape.z * tall * min(trunkPush / 5.0, 1.0));
    // (Sway read at 0.71 and 1.7 times: whole turns over the hundred PlantWind wraps it after, so it never jumps.)
    float side = sin(phase.x * 0.71 + own * 1.3) * 0.12 * lean;
    vec2 bend = (dir * (lean + sway) + across * side) * h * h;
    float up = max(model.y * size, 1e-3);
    vec3 off = vec3(bend.x, -dot(bend, bend) / (2.0 * up), bend.y);

    // Its limbs: pushed on downwind by the gust where each one is (turned as plant.vert turns the model: plant_common.glsl's turnOf), so a
    // gust rolls through the crown, its far side taking it after its near; the further out from the trunk and the higher, the more; each
    // swaying about that, whole limbs together (their phase smooth across the crown, by the angle round the trunk and the height), and
    // dipping a little as they're pushed. Bark and leaves the same, so the leaves stay on their twigs.
    float out_ = clamp(length(model.xz) / shape.y, 0.0, 1.0);
    if (out_ > 0.0)
    {
        float turn = fract(random * 37.7) * 6.2831853;
        vec2 t = vec2(cos(turn), sin(turn));
        vec2 at = vec2(model.x * t.x - model.z * t.y, model.x * t.y + model.z * t.x) * size;
        float limbPush = speed * mix(0.45, 1.35, gustAt(place + at, past));
        float limbPhase = own + atan(model.z, model.x) * 2.0 + h * 2.5;
        float limbSway = sin(phase.x * 1.7 + limbPhase);
        float give = LimbGive * shape.z * tall * out_ * h;
        vec2 limb = (dir * treeDrag(limbPush) * (0.7 + 0.3 * limbSway) + across * 0.3 * limbSway * min(limbPush / 8.0, 1.0)) * give;
        off += vec3(limb.x, -0.25 * length(limb), limb.y);
    }

    // Its leaves: a small flutter along their normals, harder in a gust, its phase running smoothly through the crown (so a card
    // ripples, and a ripple runs over the crown, rather than each bit of it shaking its own way).
    if (leaf)
    {
        float leafPhase = own + dot(model, vec3(1.3, 0.9, 1.5));
        float flutter = sin(phase.y + leafPhase) * shape.w * 0.02 * min(trunkPush / 6.0, 1.5) * (0.3 + out_);
        off += normal * flutter;
    }

    return off;
}

// The weather's wind and the trains' air together; foot: where the plant stands (relative to the camera, as it's drawn); past: as they
// had it last frame.
vec3 windOffset(vec3 model, vec3 normal, int species, float size, float random, vec2 place, bool leaf, vec3 foot, bool past)
{
    vec3 off = weatherWind(model, normal, species, size, random, place, leaf, past);
    if (wind.trains.x < 0.5)
        return off;
    vec2 push = trainPush(foot + vec3(0.0, model.y * size, 0.0), foot, random, past);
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

vec3 windOffset(vec3 model, vec3 normal, int species, float size, float random, vec2 place, bool leaf, vec3 foot)
{
    return windOffset(model, normal, species, size, random, place, leaf, foot, false);
}

// A plant's motion pass (Vegetation.Draw: its models and impostors drawn again with plant_motion.frag, writing only where they're
// what's seen) says so by a sun.y of 3; drawn for its colour or a shadow, none's worked out.
const float MotionPass = 2.5;

#endif
