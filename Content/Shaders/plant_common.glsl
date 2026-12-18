// What the plants' shaders share (Vegetation: plant.vert, plant.frag, impostor.vert, impostor.frag): their push constants, how an
// instance stands, and how one level of detail hands over to the next.

#include "plant_place.glsl"

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 camera;         // xyz: the camera (Camera.Wrapped) as a float; w: a number that changes every frame
    vec4 cameraLow;      // xyz: what the float camera's short of the real one; w: an impostor's sphere's centre's height (at a size of 1)
    vec4 sun;            // xyz: towards the sun; w: an impostor's sphere's radius (at a size of 1)
    vec4 band;           // x, y: from and to how far off this level's drawn; z: how far the plant reaches, thinning to it; w: how
                         // much its normals lean up (0: a solid thing, lit on the side seen)
} pc;

// Where an instance stands relative to the camera: its place (wrapped, so put in the camera's own period of it) less the camera's
// float, exact, the two being near each other, less what that's short of the camera. In that order (precise), or the two parts of the
// camera added together first would lose what the second's for, and every plant shake as the camera moves.
vec3 standingAt(vec3 place)
{
    precise vec3 here = placeNear(place, pc.camera.xz);
    precise vec3 near = here - pc.camera.xyz;
    precise vec3 standing = near - pc.cameraLow.xyz;
    return standing;
}

// Vegetation's ThinFrom: past it, ThinFrom over the distance of the trees are kept, those with the lowest random numbers.
const float ThinFrom = 1500.0;

// The share of trees kept this far off.
float treeShare(float away)
{
    return min(1.0, ThinFrom / max(away, 1.0));
}

// How big an instance is drawn this far off (band.z: the plant's reach; less than nothing, a tree's). Grass and bushes: thinned toward
// their reach, each its own random number saying how soon, so a far hillside thins out without any popping. Trees: all of them kept
// to the last fifth of their reach and gone by it (the far woods, canopy.frag, under them from Vegetation.WoodsFrom); past ThinFrom only
// treeShare of them, each a little bigger to keep the woods' cover; any going shrunk away over a short stretch of random numbers.
float thinned(float size, float away, float random)
{
    if (pc.band.z >= 0.0)
        return size * (1.0 - smoothstep(0.75, 1.0, away / (pc.band.z * mix(0.25, 1.0, random))));
    float share = treeShare(away);
    float kept = share * (1.0 - smoothstep(0.8, 1.0, away / -pc.band.z));
    return size * pow(share, -0.25) * (1.0 - smoothstep(kept, kept + 0.04, random));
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
// the stretch the instance is, the same in both draws, so the two never both show nor both leave a hole (after SmartImposter's
// dithered transitions, MIT). The number stays the same from frame to frame: one changing every frame left the temporal pass to
// blend two different models' leaves into one, which shimmered as the camera moved.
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
    float h = pixelRandom(fragCoord, 0.0);
    return h >= fade.x || h < fade.y;
}

// A leaf's colour with the season (plant_wind.glsl's seasonOf: the colour it turns and how far, w; how many have fallen and how fresh
// they are): fresh, lighter and yellower; turned, its brightness in its autumn colour.
vec3 leafInSeason(vec3 albedo, vec4 season, vec2 leaves)
{
    albedo *= mix(vec3(1.0), vec3(1.12, 1.15, 0.80), leaves.y);
    float bright = dot(albedo, vec3(0.2126, 0.7152, 0.0722));
    return mix(albedo, season.rgb * bright * 3.2, season.w);
}

// Whether a spot of a leaf card's fallen (its place on the card; how many have fallen): a cluster at a time, by where on the card it is,
// so a crown thins rather than fading.
bool leafFallen(vec2 uv, float fallen)
{
    if (fallen <= 0.0)
        return false;
    vec2 cell = floor(uv * 9.0);
    return fract(sin(dot(cell, vec2(12.9898, 78.233)) + 4.1) * 43758.5453) < fallen;
}
