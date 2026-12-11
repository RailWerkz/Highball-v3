// How a plant's place is kept (Vegetation): its x and z less whole periods (Camera.WrapPeriod), so a float holds them to under a
// centimetre however far from the origin it stands.
#ifndef PLANT_PLACE_GLSL
#define PLANT_PLACE_GLSL

const float WrapPeriod = 131072.0;

// A plant's place in the period nearest the camera's (x, z, as the shaders are given it).
vec3 placeNear(vec3 place, vec2 camera)
{
    place.xz -= WrapPeriod * floor((place.xz - camera) / WrapPeriod + 0.5);
    return place;
}

#endif
