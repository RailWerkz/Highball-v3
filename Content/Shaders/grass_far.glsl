// Standing grass past the blades (terrain_ground.glsl): the ground lit spot by spot as GrassPictures' pictures of the grass have it, so it
// goes on looking like grass where no blades are drawn. Light and dark only, about 1 on average: the ground's colour is its own.
//
// Each patch of ground (hex.glsl's lattice, blended the same way) turns its picture to face the eye, about its own middle, as a far
// tree's does: a blade stands up from the ground whichever way it's seen from. Everything about how a patch is seen is taken at its middle,
// so its picture's never bent.
layout(set = 0, binding = 5) uniform sampler2DArray grassPictures;

// GrassPictures' WideMetres, DeepMetres, Slopes and Average.
const float PictureWide = 8.0;
const vec3 PictureDeep = vec3(48.0, 12.0, 8.0);
const vec3 PictureSlope = vec3(0.0875, 0.364, 1.732);
const float PictureAverage = 0.2;

// The kinds (Vegetation's GrassKind), and how tall each stands (metres).
const int FarMeadow = 0, FarLawn = 1, FarTall = 2, FarWet = 3, FarBunch = 4;
const float FarTallness[5] = float[5](0.30, 0.075, 0.62, 0.55, 0.42);

// Twice how far apart the patches' middles are (metres): a whole number of these fits WorldRenderer.TexturePeriod.
const float PatchTile = 12.0;

// Where it comes in, over how far the blades reach: as they thin out.
const vec2 FarFrom = vec2(0.4, 0.75);
// Its blades and clumps go as a pixel covers this much across (metres), about where they're too small to see, leaving the broad patches.
const vec2 FarPixel = vec2(0.16, 0.36);
// And looking down steeper than this (a tangent), where grass is all tops, and a patch would spin as the eye passed over it.
const vec2 FarSteep = vec2(1.2, 2.4);

// How much of it shows: dist, how far off; reach, how far the blades do (0: no grass drawn); limit, how far this does (the Grass distance
// setting), easing out over its last fifth.
float grassFarShows(float dist, float reach, float limit)
{
    return reach > 0.0 ? smoothstep(FarFrom.x, FarFrom.y, dist / reach) * (1.0 - smoothstep(0.8, 1.0, dist / limit)) : 0.0;
}

// How bright the grass is here over its average: x, in the sun; y, under the sky. tex: the place, within the texture period (eye: the
// camera's own); kind: which grass; wrap: how far the world's ahead of it; relative: from the camera; dx, dy: tex's footprint.
vec2 grassFar(int kind, vec2 tex, vec2 eye, vec2 wrap, vec3 relative, vec3 n, vec2 dx, vec2 dy, float sunHeight)
{
    float across = min(length(dx), length(dy));
    float fine = 1.0 - smoothstep(FarPixel.x, FarPixel.y, across);
    if (fine <= 0.0)
        return vec2(1.0);
    Hex h = hexAt(tex / PatchTile, wrap / PatchTile, dx, dy);
    // (How fast the ground climbs, each way.)
    vec2 climb = -n.xz / max(n.y, 0.2);
    vec3 sum = vec3(0.0);
    float total = 0.0;
    for (int i = 0; i < 3; i++)
    {
        if (h.w[i] <= HexSkip)
            continue;
        vec2 d = h.from[i] * PatchTile;
        vec2 middle = tex - d - eye;
        float off = max(length(middle), 1.0);
        vec2 ahead = middle / off;
        vec2 side = vec2(-ahead.y, ahead.x);
        // How steeply the eye looks down on it, the ground's own slope counted.
        float slope = max((dot(d, climb) - relative.y) / off + dot(climb, ahead), 0.012);
        float shows = h.w[i] * (1.0 - smoothstep(FarSteep.x, FarSteep.y, slope));
        total += h.w[i];
        sum += vec3(h.w[i] - shows);
        if (shows <= 0.0)
            continue;
        // (Between the pictures either side of that, by its logarithm.)
        float at = slope < PictureSlope.y ? log(slope / PictureSlope.x) / log(PictureSlope.y / PictureSlope.x)
            : 1.0 + log(slope / PictureSlope.y) / log(PictureSlope.z / PictureSlope.y);
        at = clamp(at, 0.0, 2.0);
        int low = int(min(at, 1.0));
        float high = smoothstep(0.3, 0.7, at - float(low));
        for (int k = low; k <= low + 1; k++)
        {
            float share = k == low ? 1.0 - high : high;
            if (share <= 0.0)
                continue;
            // (Drawn out or in along the ground, so a blade's as tall as it stands however low the eye.)
            vec2 scale = vec2(1.0 / PictureWide, slope / (PictureSlope[k] * PictureDeep[k]));
            vec2 uv = vec2(dot(d, side), dot(d, ahead)) * scale + h.shift[i];
            sum += textureGrad(grassPictures, vec3(uv, float(kind * 3 + k)), vec2(dot(dx, side), dot(dx, ahead)) * scale,
                vec2(dot(dy, side), dot(dy, ahead)) * scale).rgb / PictureAverage * (shows * share);
        }
    }
    sum /= total;
    // (The sun's slant through the grass, as grass_blade.frag holds it: 1 from straight up to 4.)
    float low = (1.0 - exp(-0.9 * (1.0 / max(sunHeight, 0.25) - 1.0))) / 0.933;
    return mix(vec2(1.0), vec2(mix(sum.r, sum.g, clamp(low, 0.0, 1.0)), sum.b), fine);
}
