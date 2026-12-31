// How grass varies over a field, the same worked out for its blades (grass_blades.comp) and for the ground (terrain_ground.glsl), so the
// field's one field from the eye out to the horizon: patches that turn sooner with the season, stand taller or shorter, and catch the sun
// or lie in the shade of what's beside them. Each evens out to nothing on average, so none changes how bright a field is.
#ifndef GRASS_PATCHES_GLSL
#define GRASS_PATCHES_GLSL

#include "hash.glsl"
#include "plant_place.glsl"

// Smooth noise over the ground, 0 to 1: a place (wrapped) in cells so many metres a side (a power of two, so whole ones go into
// plant_place.glsl's period and there's no seam where it wraps).
float driftAt(vec2 place, float size, uint salt)
{
    vec2 p = place / size;
    vec2 i = floor(p);
    vec2 t = p - i;
    t = t * t * (3.0 - 2.0 * t);
    float side = WrapPeriod / size;
    vec4 r;
    for (int k = 0; k < 4; k++)
    {
        uvec2 c = uvec2(mod(i + vec2(k & 1, k >> 1), side));
        r[k] = float(lowbias32(c.x * 73856093u ^ c.y * 19349663u ^ salt) >> 8) * (1.0 / 16777216.0);
    }
    return mix(mix(r.x, r.y, t.x), mix(r.z, r.w, t.x), t.y);
}

// The same about its middle (-0.5 to 0.5), eased out as a pixel (metres across) gets too big to show it.
float driftSeen(vec2 place, float size, uint salt, float pixel)
{
    float shows = 1.0 - smoothstep(0.25 * size, 0.6 * size, pixel);
    return shows > 0.0 ? (driftAt(place, size, salt) - 0.5) * shows : 0.0;
}

// Drier here and greener there (-0.5 to 0.5): in patches some 16 m across and others some 4 m.
float dryPatch(vec2 place, float pixel)
{
    return driftSeen(place, 16.0, 0x73u, pixel) * 0.55 + driftSeen(place, 4.0, 0x74u, pixel) * 0.45;
}

// How far the grass has turned to straw with the season (seasonDry's share, given), sooner in the drier patches: none in the summer.
float turned(float season, float patchDry)
{
    return clamp(season * (1.0 + 1.1 * patchDry), 0.0, 1.0);
}

// Taller here and shorter there (-0.5 to 0.5): patches some 32 m across, 8 m and 2 m.
float standsAt(vec2 place, float pixel)
{
    return driftSeen(place, 32.0, 0x75u, pixel) * 0.40 + driftSeen(place, 8.0, 0x76u, pixel) * 0.38 + driftSeen(place, 2.0, 0x77u, pixel) * 0.22;
}

// How much lighter or darker its patches are for how tall they stand.
const float PatchTone = 0.7;

// The sun on the grass's top, over that on a level one: what slopes to it catches more, and what's behind something taller less, the
// lower the sun the more. here: standsAt's there.
float reliefSun(vec2 place, float here, vec3 sun, float pixel)
{
    float up = max(sun.y, 0.12);
    vec2 toward = sun.xz / max(length(sun.xz), 1e-3);
    float strength = min(length(sun.xz) / up, 4.0) * 0.45;
    return clamp(1.0 + strength * (here - standsAt(place + toward * 1.2, pixel)) * 1.6, 0.45, 1.55);
}

#endif
