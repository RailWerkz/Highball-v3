// Henyey-Greenstein: how much of the light meeting air goes off at an angle to the way it was going (cosine), for an anisotropy g
// (0 every way alike; towards 1, mostly straight on: a lamp coming at you glares).
#ifndef PHASE_GLSL
#define PHASE_GLSL

float phaseHG(float cosine, float g)
{
    float g2 = g * g;
    return (1.0 - g2) / (4.0 * 3.14159265 * pow(max(1.0 + g2 - 2.0 * g * cosine, 1e-4), 1.5));
}

#endif
