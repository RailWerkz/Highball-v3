// The grass's blades' colour (grass_blades.comp): the land cover's colour there made a blade's green, or straw where it's dry, and
// browning toward straw out of season.
#ifndef GRASS_COLOUR_GLSL
#define GRASS_COLOUR_GLSL

// Grassland's own land-cover colour (linear: Vegetation.Ground.GrassTint's), and its grass's green over it.
const vec3 GrasslandColour = vec3(0.078, 0.100, 0.044);
const vec3 GrassGreen = vec3(0.95, 1.18, 0.62);
// Dry grass's straw at grassland's brightness.
const vec3 StrawColour = vec3(0.235, 0.190, 0.100);

// The kinds of grass (Vegetation.Blades.cs's GrassKind): a meadow's, a mown lawn's, tall grass, a wetland's, arid bunchgrass.
const uint Meadow = 0u, Lawn = 1u, TallGrass = 2u, WetGrass = 3u, Bunchgrass = 4u;

// How dry grass is this time of year (day: 1 to 365): green from late spring through the summer, browning from late summer, dormant and
// part straw over the winter.
float seasonDry(float day)
{
    return max(1.0 - smoothstep(75.0, 125.0, day), smoothstep(225.0, 315.0, day)) * 0.6;
}

// The grass's colour on average (linear): ground, the land cover's colour there; dry, how dry (0 to 1).
vec3 grassColour(vec3 ground, float dry, uint kind)
{
    float bright = clamp(dot(ground, vec3(0.3, 0.59, 0.11)) / 0.092, 0.6, 1.5);
    vec3 green = clamp(ground * GrassGreen, vec3(0.0), vec3(0.4));
    if (kind == WetGrass)
        green *= vec3(0.78, 0.92, 0.80);
    else if (kind == Lawn)
        green *= vec3(0.92, 1.06, 0.85);
    return mix(green, StrawColour * sqrt(bright), clamp(dry, 0.0, 1.0));
}

// Grass so far turned with the season (grass_patches.glsl's turned): a colour's straw, about as light for its kind.
vec3 inSeason(vec3 colour, float share)
{
    float bright = clamp(dot(colour, vec3(0.3, 0.59, 0.11)) / 0.092, 0.6, 1.5);
    return mix(colour, StrawColour * sqrt(bright), share);
}

// Real grass is never one green: its sorts, the soil and the wet under it make it bluer here and more olive there. Its colour over the
// average, by hue (-1 bluest, 0 as it is, 1 yellowest), about as bright either way so a field's average stays the ground's.
const vec3 CoolGrass = vec3(0.80, 1.00, 1.22);
const vec3 WarmGrass = vec3(1.24, 0.99, 0.68);

vec3 grassHue(float hue)
{
    return mix(vec3(1.0), hue < 0.0 ? CoolGrass : WarmGrass, min(abs(hue), 1.0));
}

// How much each kind's hue and dryness drift from place to place (a mown lawn's one sort of grass, and even; a field's many), and how
// many of its blades are dead ones, when it's green and as many more when it's dry.
const float KindDrift[5] = float[5](1.0, 0.45, 1.0, 0.8, 0.8);
const vec2 KindDead[5] = vec2[5](vec2(0.05, 0.25), vec2(0.02, 0.15), vec2(0.08, 0.25), vec2(0.05, 0.20), vec2(0.10, 0.25));

// Seed heads and their stalks, a dull brown, and how many of each kind's blades they are.
const vec3 StalkColour = vec3(0.150, 0.108, 0.064);
const float KindHeads[5] = float[5](0.02, 0.0, 0.07, 0.03, 0.03);

#endif
