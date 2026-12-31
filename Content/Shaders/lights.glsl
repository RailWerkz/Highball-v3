// Lamps (street lights, yard towers, signals, headlights), however many there are, each pixel shading only those that can reach it
// (LocalLights.cs). The screen's cut into cells, each with a bit for every light whose reach touches it (lights_cull.comp); the
// lights are sorted by how far ahead of the camera they reach from, and the depth ahead's cut into thin bands, each with the first
// and last light reaching into it. A pixel takes its band's run of lights, and of those only the ones its cell's bits say reach it.
// Include after lighting.glsl, with LIGHT_SET defined as the descriptor set it's bound at.

#ifndef LIGHT_SET
#error "LIGHT_SET: the descriptor set lights are bound at"
#endif

#include "phase.glsl"

layout(std140, set = LIGHT_SET, binding = 0) uniform LightUniforms
{
    vec4 forward;  // the camera's forward (unit)
    vec4 right;    // its right, as far as the screen's edge is at one metre ahead
    vec4 up;       // its up, the same
    vec4 measures; // cells per pixel, cells across, bands per metre ahead, words a cell's bits take
    vec4 counts;   // lights, bands, cells down, a cell's size in pixels
    vec4 screen;   // width and height in pixels, words in use, cells in all
} lighting;

struct LocalLight
{
    vec4 placeRange;  // relative to the camera; how far it reaches
    vec4 colorOuter;  // its light a metre away (as the sun's light's measured); the cosine of its beam's edge furthest out (-1 all round)
    vec4 facingInner; // the way it points; the cosine of where its beam starts to fade
    vec4 sides;       // which way its pole is (level: x and z); the cosines of its beam's edge away from it and on its side
    vec4 shadowed;    // x: its layer in the lamps' shadows, plus one (0: it casts none); z, w: the way across its room (level: x and z; none, 0)
    vec4 room;        // the room it hangs in, whose walls its light stops at: its least and most across and along, from the lamp (x, z, x, z);
                      // in none, x: which of the buildings' rooms its light reaches, a bit each
};

layout(std430, set = LIGHT_SET, binding = 1) readonly buffer LocalLightList
{
    LocalLight localLights[];
};

layout(std430, set = LIGHT_SET, binding = 2) readonly buffer LightBands
{
    uint lightBands[]; // first light in the low 16 bits, last in the high (first above last: none)
};

layout(std430, set = LIGHT_SET, binding = 3) readonly buffer LightCells
{
    uint lightCells[];
};

// Whether the point being lit is on a shut door's outside (shutOut), where no lamp in a room lights it: found once for all its lamps.
bool outsideDoor = false;

// One lamp's strength at a point (relative to the camera) whose surface faces normal (nought for air): its fall with distance (as the
// square, brought smoothly to nothing at its reach), its beam's edge and its shadow. l: the way to it (unit); 0 where it doesn't reach.
float localLightStrength(vec3 relative, vec3 normal, LocalLight light, out vec3 l)
{
    vec3 to = light.placeRange.xyz - relative;
    float d2 = dot(to, to);
    float range = light.placeRange.w;
    l = vec3(0.0);
    if (d2 >= range * range)
        return 0.0;
    l = to * inversesqrt(max(d2, 1e-6));
    // (A lamp hung in a building lights nothing past its walls, but by their open ways.)
    bool past = false;
    vec2 across = light.shadowed.zw;
    if (across != vec2(0.0))
    {
        if (outsideDoor)
            return 0.0;
        vec2 at = vec2(-dot(to.xz, across), -dot(to.xz, vec2(-across.y, across.x)));
        past = any(lessThan(at, light.room.xy)) || any(greaterThan(at, light.room.zw));
        if (past && (shadow.rooms.x < 0.5 || dot(normal, l) < 0.0))
            return 0.0;
    }
    float fade = d2 / (range * range);
    fade = clamp(1.0 - fade * fade, 0.0, 1.0);
    float strength = fade * fade / max(d2, 0.25);
    if (light.colorOuter.w > -0.99)
    {
        // (Its edge from the street side's round to the pole side's as the light turns toward its pole.)
        vec3 facing = light.facingInner.xyz;
        float along = dot(-l, facing);
        vec3 sideways = -l - facing * along;
        float aside = length(sideways);
        float toPole = aside > 1e-4 ? clamp(dot(sideways.xz, light.sides.xy) / aside, 0.0, 1.0) : 0.0;
        float edge = mix(light.sides.z, light.sides.w, toPole);
        strength *= smoothstep(edge, max(light.facingInner.w, edge + 1e-3), along);
    }
    if (past && strength > 0.0)
        strength *= lampReachesOut(light.placeRange.xyz, relative);
    // (Nor does one out of doors light what's in one, or past it.)
    if (across == vec2(0.0) && light.room.x > 0.5 && strength > 0.0)
        strength *= lampGetsPast(int(light.room.x + 0.5), light.placeRange.xyz, relative);
    // (Cut by what stands in its beam, for the few lamps that cast shadows: LampShadow.)
    if (light.shadowed.x > 0.5 && strength > 0.0)
        strength *= lampShadow(int(light.shadowed.x) - 1, relative, normal);
    return strength;
}

// One lamp's light on a surface.
vec3 shadeLocalLight(Surface s, vec3 relative, LocalLight light)
{
    vec3 l;
    float strength = localLightStrength(relative, s.normal, light, l);
    return strength > 0.0 ? shadeLight(s, l, light.colorOuter.rgb * strength) : vec3(0.0);
}

// The run of lights that can reach a point (relative to the camera) at a place on the screen (pixels): the first and last of its band,
// and where its cell's bits start. False when there are none.
bool localLightRun(vec3 relative, vec2 pixel, out uint first, out uint last, out uint base)
{
    first = 1u;
    last = 0u;
    base = 0u;
    uint count = uint(lighting.counts.x);
    float ahead = dot(relative, lighting.forward.xyz);
    if (count == 0u || ahead <= 0.0)
        return false;
    uint band = min(uint(ahead * lighting.measures.z), uint(lighting.counts.y) - 1u);
    uint run = lightBands[band];
    first = run & 0xFFFFu;
    last = run >> 16;
    if (first > last)
        return false;

    uvec2 cell = min(uvec2(pixel * lighting.measures.x), uvec2(uint(lighting.measures.y), uint(lighting.counts.z)) - 1u);
    base = (cell.y * uint(lighting.measures.y) + cell.x) * uint(lighting.measures.w);
    return true;
}

// One word of a cell's bits (lights word * 32 on), kept to those of the run from first to last.
uint localLightBits(uint base, uint word, uint first, uint last)
{
    uint bits = lightCells[base + word];
    uint low = word == (first >> 5) ? (first & 31u) : 0u;
    uint high = word == (last >> 5) ? (last & 31u) : 31u;
    return bits & (0xFFFFFFFFu << low) & (0xFFFFFFFFu >> (31u - high));
}

// (Not in a compute pass, which has no pixel of its own: AIR_ONLY.)
#ifndef AIR_ONLY
vec3 shadeLocalLights(Surface s, vec3 relative)
{
    uint first, last, base;
    if (!localLightRun(relative, gl_FragCoord.xy, first, last, base))
        return vec3(0.0);
    vec2 at;
    int room = shadow.rooms.x > 0.5 ? roomOf(relative, at) : -1;
    outsideDoor = room >= 0 && shutOut(room, at, relative.y);
    vec3 sum = vec3(0.0);
    for (uint word = first >> 5; word <= (last >> 5); word++)
    {
        uint bits = localLightBits(base, word, first, last);
        while (bits != 0u)
        {
            uint bit = uint(findLSB(bits));
            bits &= bits - 1u;
            sum += shadeLocalLight(s, relative, localLights[word * 32u + bit]);
        }
    }

    return sum;
}
#endif

// The lamps' light scattered towards the eye by air at a point (relative to the camera) seen along view (the way from the eye, unit),
// per unit of scattering: each lamp that reaches it, as shadeLocalLight finds it (its fall, its beam, its shadow), through the phase.
// pixel: where the point is on the screen (pixels), for its cell's lamps. beams: whether the lamps whose beams lamp_beams.frag works out
// are taken too (the froxels leave them out; a mote or a flake in a headlight takes it).
vec3 airLamps(vec3 relative, vec3 view, float g, vec2 pixel, bool beams)
{
    uint first, last, base;
    if (!localLightRun(relative, pixel, first, last, base))
        return vec3(0.0);
    vec3 sum = vec3(0.0);
    for (uint word = first >> 5; word <= (last >> 5); word++)
    {
        uint bits = localLightBits(base, word, first, last);
        while (bits != 0u)
        {
            uint bit = uint(findLSB(bits));
            bits &= bits - 1u;
            LocalLight light = localLights[word * 32u + bit];
            // (Those whose beams are worked out for each pixel instead: lamp_beams.frag.)
            if (!beams && light.shadowed.y > 0.5)
                continue;
            vec3 l;
            float strength = localLightStrength(relative, vec3(0.0), light, l);
            if (strength <= 0.0)
                continue;
            // (Light from it heading away from the lamp, -l, turned towards the eye, -view.)
            sum += light.colorOuter.rgb * strength * Pi * phaseHG(dot(-l, -view), g);
        }
    }

    return sum;
}

#ifdef AIR_SLICES
// The same for a whole froxel (froxel_inject.comp): the stretch of the ray through its middle (view, unit) from one distance to another,
// so wide (metres, half of it). Far off a froxel's metres wide and tens deep, and a lamp's light at one place in it says little of the
// rest: the few that fell right by a lamp came out hundreds of times too bright, and flickered as the places moved each frame. So a lamp's
// fall with distance is averaged over the stretch exactly (seen from no nearer than the froxel's half width), and its beam, its reach and
// its shadow looked at where that light's strongest (equiangular; at: 0 to 1, moved each frame).
vec3 airLampsAlong(vec3 view, float from, float to, float wide, float at, float g, vec2 pixel)
{
    // (Every lamp reaching any of the stretch: the runs of the bands along it, close enough together to miss none that lights any of it to speak of.)
    float facing = dot(view, lighting.forward.xyz);
    uint first = 0xFFFFu, last = 0u, base = 0u;
    int looks = clamp(int((to - from) * 0.2) + 2, 2, 24);
    for (int k = 0; k < looks; k++)
    {
        uint f, l, b;
        if (facing > 0.0 && localLightRun(view * mix(from, to, float(k) / float(looks - 1)), pixel, f, l, b))
        {
            first = min(first, f);
            last = max(last, l);
            base = b;
        }
    }
    if (first > last)
        return vec3(0.0);

    // (Near, where a froxel's thin, its one look moves each frame, for the shafts' edges; where it's deep its looks stay where they are.)
    bool deep = to - from > 1.0;
    float within = mix(at, 0.5, smoothstep(1.0, 3.0, to - from));
    vec3 sum = vec3(0.0);
    for (uint word = first >> 5; word <= (last >> 5); word++)
    {
        uint bits = localLightBits(base, word, first, last);
        while (bits != 0u)
        {
            uint bit = uint(findLSB(bits));
            bits &= bits - 1u;
            LocalLight light = localLights[word * 32u + bit];
            // (Those whose beams are worked out for each pixel instead: lamp_beams.frag.)
            if (light.shadowed.y > 0.5)
                continue;
            float closest = dot(light.placeRange.xyz, view);
            // (Only the stretch within its reach.)
            float aside2 = max(dot(light.placeRange.xyz, light.placeRange.xyz) - closest * closest, 0.0);
            float reach2 = light.placeRange.w * light.placeRange.w - aside2;
            if (reach2 <= 0.0)
                continue;
            float reach = sqrt(reach2);
            float t0 = max(from, closest - reach), t1 = min(to, closest + reach);
            if (t1 <= t0)
                continue;
            float h = max(max(sqrt(aside2), wide), 0.5);
            float a0 = atan((t0 - closest) / h), a1 = atan((t1 - closest) / h);
            // (More looks the more of the way round the lamp the stretch goes.)
            int steps = clamp(int(ceil((a1 - a0) * 5.0)), 1, deep ? 8 : 1);
            float lit = 0.0;
            for (int k = 0; k < steps; k++)
            {
                vec3 p = view * clamp(closest + h * tan(mix(a0, a1, (float(k) + within) / float(steps))), t0, t1);
                vec3 l;
                float strength = localLightStrength(p, vec3(0.0), light, l);
                if (strength <= 0.0)
                    continue;
                // (Its fall there taken out: the stretch's own is put in its place.)
                vec3 off = light.placeRange.xyz - p;
                lit += strength * max(dot(off, off), 0.25) * phaseHG(dot(-l, -view), g);
            }
            sum += light.colorOuter.rgb * (lit / float(steps) * Pi * (a1 - a0) / (h * (to - from)));
        }
    }

    return sum;
}
#endif
