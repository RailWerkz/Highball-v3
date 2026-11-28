// Lamps (street lights, yard towers, signals, headlights), however many there are, each pixel shading only those that can reach it
// (LocalLights.cs). The screen's cut into cells, each with a bit for every light whose reach touches it (lights_cull.comp); the
// lights are sorted by how far ahead of the camera they reach from, and the depth ahead's cut into thin bands, each with the first
// and last light reaching into it. A pixel takes its band's run of lights, and of those only the ones its cell's bits say reach it.
// Include after lighting.glsl, with LIGHT_SET defined as the descriptor set it's bound at.

#ifndef LIGHT_SET
#error "LIGHT_SET: the descriptor set lights are bound at"
#endif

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

// One lamp's light on a surface: its fall with distance (as the square, brought smoothly to nothing at its reach) and its beam's edge.
vec3 shadeLocalLight(Surface s, vec3 relative, LocalLight light)
{
    vec3 to = light.placeRange.xyz - relative;
    float d2 = dot(to, to);
    float range = light.placeRange.w;
    if (d2 >= range * range)
        return vec3(0.0);
    vec3 l = to * inversesqrt(max(d2, 1e-6));
    float fade = d2 / (range * range);
    fade = clamp(1.0 - fade * fade, 0.0, 1.0);
    float strength = fade * fade / max(d2, 0.25);
    if (light.colorOuter.w > -0.99)
    {
        // (Its edge from the street side's round to the pole side's as the light turns toward its pole.)
        vec3 facing = light.facingInner.xyz;
        float along = dot(-l, facing);
        vec3 sideways = -l - facing * along;
        float across = length(sideways);
        float toPole = across > 1e-4 ? clamp(dot(sideways.xz, light.sides.xy) / across, 0.0, 1.0) : 0.0;
        float edge = mix(light.sides.z, light.sides.w, toPole);
        strength *= smoothstep(edge, max(light.facingInner.w, edge + 1e-3), along);
    }
    return strength > 0.0 ? shadeLight(s, l, light.colorOuter.rgb * strength) : vec3(0.0);
}

vec3 shadeLocalLights(Surface s, vec3 relative)
{
    uint count = uint(lighting.counts.x);
    float ahead = dot(relative, lighting.forward.xyz);
    if (count == 0u || ahead <= 0.0)
        return vec3(0.0);
    uint band = min(uint(ahead * lighting.measures.z), uint(lighting.counts.y) - 1u);
    uint run = lightBands[band];
    uint first = run & 0xFFFFu;
    uint last = run >> 16;
    if (first > last)
        return vec3(0.0);

    uvec2 cell = min(uvec2(gl_FragCoord.xy * lighting.measures.x), uvec2(uint(lighting.measures.y), uint(lighting.counts.z)) - 1u);
    uint base = (cell.y * uint(lighting.measures.y) + cell.x) * uint(lighting.measures.w);
    vec3 sum = vec3(0.0);
    for (uint word = first >> 5; word <= (last >> 5); word++)
    {
        uint bits = lightCells[base + word];
        uint low = word == (first >> 5) ? (first & 31u) : 0u;
        uint high = word == (last >> 5) ? (last & 31u) : 31u;
        bits &= (0xFFFFFFFFu << low) & (0xFFFFFFFFu >> (31u - high));
        while (bits != 0u)
        {
            uint bit = uint(findLSB(bits));
            bits &= bits - 1u;
            sum += shadeLocalLight(s, relative, localLights[word * 32u + bit]);
        }
    }

    return sum;
}
