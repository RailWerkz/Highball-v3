// The sun on leaves and grass (plant.frag, impostor.frag). Include after lighting.glsl.
//
// A leaf isn't a solid painted surface: it's thin, and a crown isn't a solid ball. So the sun's light wraps part way round a crown
// past the edge where its leaves turn from it (Wrap), rather than stopping dead there, and a leaf turned from the sun is still lit
// by what comes through it from behind (Transmission), in its own colour, more where it's seen against the sun.

// How far round past the turn the sun's light reaches (0: it stops at the turn; 1: it reaches the far side's middle).
const float Wrap = 0.5;

// How much of the sun comes through a leaf seen from its far side, and how much more where it's seen against the sun.
const float Transmission = 0.4;
const float AgainstSun = 1.0;

// The sun's light on a leaf, its colour there (shadowed by the caller): its diffuse wrapped round and come through, and its shine.
vec3 shadeFoliageSun(Surface s, vec3 sun, vec3 light)
{
    float nl = dot(s.normal, sun);
    float wrapped = max((nl + Wrap) / (1.0 + Wrap), 0.0);
    float against = pow(max(dot(-s.view, sun), 0.0), 4.0);
    float through = max(-nl, 0.0) * Transmission * (1.0 + AgainstSun * against);
    Surface shine = s;
    shine.albedo = vec3(0.0);
    return s.albedo * light * (wrapped + through) + shadeLight(shine, sun, light);
}

// The normal a leaf's sun shadow's looked up along: turned to the sun, so the side lit through it is shadowed as the side facing it.
vec3 foliageShadowNormal(vec3 n, vec3 sun)
{
    return dot(n, sun) < 0.0 ? -n : n;
}
