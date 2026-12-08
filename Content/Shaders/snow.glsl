// Lying snow for what's shaded with it (weather.glsl): how deep it lies at a place as the weather says. Its shape is snow_shape.glsl's;
// deep snow's own surface (the snow field, its plowed cuts and its drifts) is snow_surface's. Include after shadows.glsl, whose set
// carries the snow's depth and the wind.
#ifndef SNOW_GLSL
#define SNOW_GLSL

#include "snow_shape.glsl"

// How deep the snow lies on open ground at a place (metres), as the weather says.
float snowLying(vec2 world)
{
    return snowLyingAt(world, shadow.wind.xz, shadow.weather.x);
}

#endif
