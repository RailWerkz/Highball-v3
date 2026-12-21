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

#endif
