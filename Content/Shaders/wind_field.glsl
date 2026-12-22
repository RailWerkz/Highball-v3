// The wind (PlantWind's uniforms) and its gust field, for what moves with it (plant_wind.glsl: the plants and the grass's blades).
#ifndef WIND_FIELD_GLSL
#define WIND_FIELD_GLSL

layout(set = 4, binding = 0) uniform PlantWindUniforms
{
    vec4 air;        // x, z: the wind (m/s, east and south)
    vec4 gust;       // x, y: how far the gust field's been blown (metres, east and south)
    vec4 shape[64];  // each species': its model's height, its crown's reach from the trunk (at a size of 1), its bend, its flutter
    vec4 phase[64];  // each species': its sway's phase, its leaves' flutter's (radians), 1 if it's grass
    vec4 trains;     // x: how many pieces of trains' air; y: seconds, wrapped
    vec4 piece[64];  // each piece's lead (relative to the camera; w its speed, m/s) and trail (w: how much of it's felt, 0 to 1, plus 2 for a wake)
    vec4 year;       // x: the day of the year (1 to 365, and the hour's share)
    vec4 autumn[64]; // each species': the colour its leaves turn (linear), and 1 if it drops them (PlantWind.Turns); an evergreen's, what it dulls toward in the winter
    vec4 before;     // since last frame: x, y how far the gust field's been blown (metres); z the seconds (for where a plant was then: motion)
    vec4 step[64];   // each species': how far its sway's and its leaves' flutter's phases have run on since last frame
} wind;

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

// How much of a gust's at a place (x, z, wrapped as a plant's is), 0 to 1; past: as it was last frame.
float gustAt(vec2 place, bool past)
{
    vec2 p = (place - wind.gust.xy + (past ? wind.before.xy : vec2(0.0))) / GustCell;
    return gustNoise(p) * 0.65 + gustNoise(p * 2.0 + 17.0) * 0.35;
}

float gustAt(vec2 place)
{
    return gustAt(place, false);
}

#endif
