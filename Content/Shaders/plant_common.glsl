// What the plants' shaders share (Vegetation: plant.vert, plant.frag, impostor.vert, impostor.frag): their push constants, how an
// instance stands, and how one level of detail hands over to the next.

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 camera;         // xyz: the camera (metres from the origin tile) as a float; w: a number that changes every frame
    vec4 cameraLow;      // xyz: what the float camera's short of the real one; w: an impostor's sphere's centre's height (at a size of 1)
    vec4 sun;            // xyz: towards the sun; w: an impostor's sphere's radius (at a size of 1)
    vec4 band;           // x, y: from and to how far off this level's drawn; z: how far the plant reaches, thinning to it; w: how
                         // much its normals lean up (0: a solid thing, lit on the side seen)
} pc;

// Where an instance stands relative to the camera: its place less the camera's float, exact (the two are near each other at any
// distance from the origin), less what that's short of the camera.
vec3 standingAt(vec3 place)
{
    return (place - pc.camera.xyz) - pc.cameraLow.xyz;
}

// How big an instance is drawn this far off: thinned toward the plant's reach, its own random number saying how soon, so a far
// hillside thins out without any popping.
float thinned(float size, float away, float random)
{
    return size * (1.0 - smoothstep(0.75, 1.0, away / (pc.band.z * mix(0.25, 1.0, random))));
}

// Its turn about the vertical (cos, sin), from its random number.
vec2 turnOf(float random)
{
    float turn = fract(random * 37.7) * 6.2831853;
    return vec2(cos(turn), sin(turn));
}

// Each instance moves its level changes by up to a tenth, the same for every level of it, so they don't all change at once.
float staggerOf(float random)
{
    return 0.9 + 0.2 * fract(random * 13.1);
}

// Between two levels (a tree's full model and its reduced one, the reduced one and its impostor) both are drawn over a short
// stretch of distance, and each pixel is answered by exactly one of them: the pixel's own random number against how far through
// the stretch the instance is, the same in both draws, so the two never both show nor both leave a hole. The number changes every
// frame, which the temporal pass blends into a smooth fade (after SmartImposter's dithered transitions, MIT).
const float FadeWidth = 0.12;

// x: how much of the way it's come in at the near edge (1: all of it); y: how far it's gone out at the far one (0: none).
vec2 levelFade(float away, float from, float to)
{
    float fadeIn = from > 0.0 ? smoothstep(from * (1.0 - 0.5 * FadeWidth), from * (1.0 + 0.5 * FadeWidth), away) : 1.0;
    float fadeOut = to < 1e8 ? smoothstep(to * (1.0 - 0.5 * FadeWidth), to * (1.0 + 0.5 * FadeWidth), away) : 0.0;
    return vec2(fadeIn, fadeOut);
}

// Whether the instance has any of this level to draw at all (outside its stretches it's collapsed away).
bool levelShown(float away, float from, float to)
{
    return away >= from * (1.0 - 0.5 * FadeWidth) && away < to * (1.0 + 0.5 * FadeWidth);
}

// A pixel's random number this frame: interleaved gradient noise (Jimenez 2014), moved on every frame.
float pixelRandom(vec2 fragCoord, float seed)
{
    float ign = fract(52.9829189 * fract(dot(fragCoord, vec2(0.06711056, 0.00583715))));
    return fract(ign + fract(seed * 157.31));
}

bool fadedOut(vec2 fade, vec2 fragCoord)
{
    float h = pixelRandom(fragCoord, pc.camera.w);
    return h >= fade.x || h < fade.y;
}
