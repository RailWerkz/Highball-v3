// Light in standing grass (grass_blade.vert, grass_blade.frag): how much of the sun and the sky gets down to a point of a blade, and how
// much of them what's seen of a field gets on average.
#ifndef GRASS_LIGHT_GLSL
#define GRASS_LIGHT_GLSL

// The sun's light left where it's come down through so much grass (along its slant: a low sun crosses more of it, so it lights only the
// tips): what comes straight between the blades (Beer's law), and what's come through them or off them, which gets deeper in and is
// greener for it. The slant's held to that of a sun 14 degrees up, and the sky's light, from all over, dimmed less.
const float Scattered = 0.4, ScatterDims = 0.35, SkyDims = 0.35, LowestSun = 0.25;
const vec3 ScatterTint = vec3(0.90, 1.08, 0.55);

vec3 sunThrough(float deep, vec3 sun)
{
    float path = deep / max(sun.y, LowestSun);
    float straight = exp(-path);
    return vec3(straight) + ScatterTint * max(exp(-path * ScatterDims) - straight, 0.0) * Scattered;
}

// A light dimmed by e to the minus (dims times how deep), on average over what's seen of grass so deep in all (whole) by an eye whose way
// down through it is so many times as long as straight down (look): seen as far in as the blades over a point let the eye.
float seenThrough(float whole, float look, float dims)
{
    if (whole < 0.01)
        return 1.0;
    // (Blades aren't all one height: the lower the eye, the more of what it sees is the tips standing over the rest.)
    look *= 1.0 + 0.2 * (look - 1.0);
    // (Nor is a low sun shut out as evenly as a high one: it comes in through the gaps between clumps.)
    dims = dims > 1.0 ? pow(dims, 0.65) : dims;
    return look / (look + dims) * (1.0 - exp(-(look + dims) * whole)) / (1.0 - exp(-look * whole));
}

// What's left over between the blades and the ground they stand for, as Tests' grass-look measures it: the dark between thick blades, and,
// where they thin out, the shade in the ground's own texture, which a blade has none of. x: thick; y: thinned out.
const vec2 GroundEven = vec2(1.17, 0.94);

// sunThrough's average over what's seen.
vec3 sunSeen(float whole, float look, vec3 sun)
{
    float slant = 1.0 / max(sun.y, LowestSun);
    float straight = seenThrough(whole, look, slant);
    return vec3(straight) + ScatterTint * max(seenThrough(whole, look, slant * ScatterDims) - straight, 0.0) * Scattered;
}

// A blade's colour at its foot and its tip over its grass's (which is about what it is along most of it): it yellows a little toward its
// tip, its oldest part, and is a fuller green toward its foot.
const float Foot = 0.75, Tip = 1.2;
const vec3 TipHue = vec3(1.12, 1.00, 0.80), FootHue = vec3(0.92, 1.02, 0.98);

vec3 alongColour(float t)
{
    float along = smoothstep(0.0, 1.0, t);
    return mix(Foot, Tip, along) * mix(FootHue, TipHue, along);
}

// And that on average over what's seen: about its colour at the depth seen to on average (its hue not quite all, so the field stays as
// yellow as its tips).
vec3 alongSeen(float whole, float look)
{
    float deep = look * whole;
    float down = deep < 0.01 ? 0.5 : 1.0 / deep - exp(-deep) / (1.0 - exp(-deep));
    vec3 seen = alongColour(1.0 - clamp(down, 0.0, 1.0));
    return mix(vec3(dot(seen, vec3(0.2126, 0.7152, 0.0722))), seen, 0.7);
}

#endif
