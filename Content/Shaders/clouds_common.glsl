// What the clouds' compute passes share (Clouds.cs): their uniforms, and where cloud is, how thick, and how it scatters, as v2's clouds
// had it. Each layer's a shell round the Earth between two heights. Where it has clouds comes from the weather map (clouds_weather.comp:
// the lower layer its red, the upper its blue, thresholded by the layer's coverage, the map pushed about and leant over with height);
// each place its own base and top, as tall as the map's kind of cloud there says, each cloud's shape with height from a curve set for its
// type, carved by billowing noise. Each cloud lives: smooth noise moving through time pushes its coverage up and down, so it forms,
// grows taller, shrinks and goes; its billows rise through it, bump its top into domes and rag its base. Up to four volumes (two skies'
// while one turns into the other, each so much of it), and up to two thin ice sheets over them: cirrus, cirrostratus or cirrocumulus.

#define PI 3.14159265
#define saturate(x) clamp(x, 0.0, 1.0)

#include "phase.glsl"

struct CloudLayer
{
    vec4 heights; // bottom and top as heights in metres (the world's), coverage, density per metre
    vec4 tiles;   // the noise's size in metres: where clouds are in x and z, their shape, their detail
    vec4 profile; // base fade, top start, top reach, anvil
    vec4 look;    // cells, ramp, erosion, sharpness
    vec4 look2;   // skylight, broad, shear, sun
    vec4 relief;  // how far the base rises and the top falls from place to place, as parts of the layer's height; variety; lowest top
    vec4 flow;    // how far broad noise pushes the map (a part of the shape's tile), how fast that changes with height; dome; bulge
    vec4 life;    // how much of it there is (0 to 1), its life's place in time (the noise's y), how far its coverage swings, its billows' rise (metres)
    vec4 life2;   // the size of the patches that live together (metres), its top's bumps, its base's rag (parts of a cloud's height)
};

layout(set = 0, binding = 0) uniform CloudUniforms
{
    mat4 previousViewProjection;
    vec4 right;    // camera right * tan(half fov x)
    vec4 up;       // camera up * tan(half fov y)
    vec4 forward;  // w: the camera's near plane
    vec4 sun;
    vec4 sunColor;
    vec4 zenith;
    vec4 horizon;
    vec4 offset;   // xyz: where the camera is in the noise, wind included; w: its height in metres (the world's)
    vec4 frame;    // x: the frame; y: the march's grid (one pixel in n x n a frame); z: 1 when last frame's are usable; w: half the shadow map's width
    vec4 ground;   // x: the ground under the shadow map, relative to the camera; y: how many volumes; zw: the map's middle, relative to the camera
    vec4 motion;   // xyz: what to add to a point relative to the camera to get where it was relative to last frame's camera
    vec4 high;     // the ice sheet: height, opacity, kind (below 0 for none), how much to thin it by
    vec4 quality;  // x: the most steps through a layer; y: steps toward the sun; z: how far rays go (metres)
    vec4 lowSize;  // xy: the clouds' pictures' size
    CloudLayer layers[4];
    vec4 weather;  // x: one over the weather map's width (metres)
    vec4 high2;    // a second ice sheet (at the first's height), as high has it: while one kind turns into another
} clouds;

layout(set = 0, binding = 1) uniform sampler3D noiseTexture;
layout(set = 0, binding = 2) uniform sampler2D weatherMap;

const float EarthRadius = 6371000.0;

vec3 PlanetCentre()
{
    return vec3(0.0, -(EarthRadius + clouds.offset.w), 0.0);
}

// Distances along a ray to the near and far sides of a sphere round the planet's centre; negative when behind the ray's start.
vec2 SphereHits(vec3 origin, vec3 direction, float radius)
{
    vec3 o = origin - PlanetCentre();
    float b = dot(o, direction);
    float c = dot(o, o) - radius * radius;
    float d = b * b - c;
    if (d < 0.0)
        return vec2(-1.0);
    d = sqrt(d);
    return vec2(-b - d, -b + d);
}

// The ray (from the camera, unit) through a place on the clouds' picture (0 to 1, y down).
vec3 RayAt(vec2 uv)
{
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    return normalize(clouds.forward.xyz + ndc.x * clouds.right.xyz + ndc.y * clouds.up.xyz);
}

// Which pixel of its n x n block a frame marches: going round the block in an order that spreads them (a Bayer matrix).
const int Order[16] = int[](0, 10, 2, 8, 5, 15, 7, 13, 1, 11, 3, 9, 4, 14, 6, 12);

ivec2 MarchedIn(ivec2 block, int n)
{
    int k = int(clouds.frame.x) % (n * n);
    int at = n == 4 ? Order[k] : n == 2 ? (k == 0 ? 0 : k == 1 ? 3 : k == 2 ? 1 : 2) : 0;
    return block * n + ivec2(at % n, at / n);
}

// --- Scattering (Wrenninge's octaves, two-lobed phase, Nubis's dark edges, Horizon Zero Dawn's erosion, as v2 had them). ---

float BeerAbsorption(float density)
{
    return exp(-density);
}

// Multiple scattering, several octaves of single scattering ("Oz: The Great and Volumetric", Wrenninge 2013), as a rational fit.
float BeerAbsorptionMultipleScattering(float density)
{
    return 1.0 / (1.0 + 0.35 * density + 0.065 * density * density);
}

// Strong forward scattering for the direct light; diffuse, and some back, for the scattered.
void GetPhaseFunctions(float dotLight, out float directLightingPhaseFunction, out float indirectLightingPhaseFunction)
{
    directLightingPhaseFunction = 0.2 * phaseHG(dotLight, 0.8);
    indirectLightingPhaseFunction = 2.5 * phaseHG(dotLight, 0.2) + 0.7 * phaseHG(dotLight, -0.4);
}

float Remap(float value, float inputMin, float inputMax, float outputMin, float outputMax)
{
    return outputMin + (value - inputMin) / (inputMax - inputMin) * (outputMax - outputMin);
}

// A cloud's edges darker than its middle, as scattered light makes them (from how deep inside it a place is).
float GetMultipleScatteringEdgeEffect(float dimensionalProfile, float noiseProfile)
{
    return Remap(dimensionalProfile, 0.0, 1.0, 0.05, 1.0);
}

// The rough shape eaten into by the fine, as far in as erosionMaxDepth, its edge as hard as edgeSharpness.
float ApplyErosion(float highDetail, float lowDetail, float erosionMaxDepth, float edgeSharpness, out float erodedValue)
{
    highDetail = highDetail * erosionMaxDepth + (1.0 - erosionMaxDepth);
    float threshold = 1.0 - lowDetail;
    erodedValue = highDetail - threshold;
    return clamp(erodedValue / (1.0 - edgeSharpness), 0.0, 1.0);
}

// --- Where cloud is. ---

// Density per metre of a layer at a point relative to the camera. dimensional is how deep inside the cloud's rough shape it is,
// noiseDepth how deep inside the carved one, and h how far up the layer, 0 to 1.
float CloudDensity(int index, vec3 relative, float lod, out float dimensional, out float noiseDepth, out float h)
{
    dimensional = 0.0;
    noiseDepth = 0.0;

    vec4 heights = clouds.layers[index].heights;
    vec4 tiles = clouds.layers[index].tiles;
    vec4 profile = clouds.layers[index].profile;
    vec4 look = clouds.layers[index].look;
    vec4 look2 = clouds.layers[index].look2;

    float height = length(relative - PlanetCentre()) - EarthRadius;
    float shell = (height - heights.x) / (heights.y - heights.x);
    h = shell;
    if (shell <= 0.0 || shell >= 1.0)
        return 0.0;

    vec3 p = relative + clouds.offset.xyz;

    // Lean the map over with height, and let broad noise push it about, or every cloud's a straight-sided column. Only smooth noise
    // will do for this: anything sharper, pulled this far, folds the map over itself.
    float anvil = profile.w * smoothstep(0.6, 0.85, shell);
    float shear = look2.z * h + anvil * 5000.0;
    vec4 flow = clouds.layers[index].flow;
    vec3 pushAt = vec3(p.x, p.y * flow.y, p.z) / tiles.z;
    float push = textureLod(noiseTexture, pushAt, 2.0).b;
    float pushOther = textureLod(noiseTexture, pushAt + vec3(0.37, 0.11, 0.73), 2.0).b;
    vec2 map = p.xz + vec2(shear, shear * 0.35) + (vec2(push, pushOther) - 0.5) * tiles.z * flow.x;

    // What the sky's doing here: how much cloud, what kind, and this cloud's own lumps.
    vec4 weather = textureLod(weatherMap, map * clouds.weather.x, 0.0);
    float spread = index == 0 ? weather.r : weather.b;
    float kind = weather.g;
    float lumps = weather.a;
    spread = mix(spread, clamp((kind - 0.5) * 1.1 + 0.5 + (lumps - 0.5) * 0.3, 0.0, 1.0), look2.y);

    // Its life: smooth noise moving through time (its y) pushing the coverage up and down, so clouds form where it rises and thin away
    // where it falls; alive is how far along, 0 dying to 1 at its height.
    vec4 life = clouds.layers[index].life;
    vec4 life2 = clouds.layers[index].life2;
    float alive = 0.5;
    if (life.z > 0.0)
    {
        alive = textureLod(noiseTexture, vec3(map.x / life2.x, life.y, map.y / life2.x), 1.0).b;
        spread += (alive - 0.5) * life.z * 2.0;
    }

    // The layer's height is only how far clouds can reach: each place its own base and top, so a deck has no flat top or underside.
    // With variety, the kind of cloud sets the top: low and flat, heaped, or towering to the layer's top.
    vec4 relief = clouds.layers[index].relief;
    float tall = clamp(kind * 0.85 + (lumps - 0.5) * 0.4, 0.0, 1.0);
    float localBase = relief.x * lumps;
    // (The tallest kept under the layer's top by room for their bumps and their growth, or they'd flatten against it; an anvil's
    // spreads out along it, as a storm's top does at the tropopause.)
    float room = (life2.y * 1.5 + life.z * 0.15) * (1.0 - profile.w);
    float localTop = mix(1.0 - relief.y * (1.0 - lumps), mix(relief.w, 1.0 - room, tall * tall), relief.z);
    // (Growing, taller; dying, lower. Its turrets, below, only ever bring it lower still: above this, there's none.)
    localTop = localBase + (localTop - localBase) * (1.0 + (alive - 0.5) * life.z * 1.2);
    if (shell <= localBase || shell >= localTop)
        return 0.0;

    // Honeycomb cells for the types that have them, inside the map's patches.
    vec3 uv = vec3(map.x / tiles.x, 0.17, map.y / tiles.y);
    if (look.x > 0.0)
        spread = mix(spread, spread * (0.4 + 1.2 * textureLod(noiseTexture, uv, 0.5).r), look.x);

    // Turrets: the edge moved in and out by broad noise, up a tower's sides as well as across.
    if (flow.w > 0.0)
        spread += (textureLod(noiseTexture, p / tiles.z + vec3(0.61, 0.29, 0.47), 1.0).b - 0.5) * flow.w;

    // A storm's top spreads out only round the tallest towers.
    if (anvil > 0.0)
        spread = max(spread, smoothstep(0.7, 0.95, tall) * anvil * (1.0 - smoothstep(0.92, 1.0, shell)));

    float threshold = 1.0 - heights.z;
    float coverage = smoothstep(threshold - 0.04, threshold + look.y, spread);
    if (coverage < 0.01)
        return 0.0;

    // Its top risen into turrets, each a dome over a cell of the billow noise, a few to a cloud, so even a flat cloud's top isn't
    // level. (Only inside a cloud: clear air never reads it.)
    if (life2.y > 0.0)
    {
        float turret = textureLod(noiseTexture, vec3(map.x / tiles.z, 0.53, map.y / tiles.z), 1.0).r;
        localTop = localBase + (localTop - localBase) * (1.0 - life2.y * 1.6 * (1.0 - turret));
    }
    h = (shell - localBase) / max(localTop - localBase, 0.02);
    if (h <= 0.0 || h >= 1.0)
        return 0.0;

    // Bases and rounded tops, reaching higher where there's more cloud (further in, for a dome).
    float core = smoothstep(threshold - 0.04, threshold + max(look.y, flow.z), spread);
    float topStart = mix(profile.y, max(profile.y, 0.5), (1.0 - smoothstep(0.15, 0.45, kind)) * relief.z);
    float topFalls = topStart + profile.z * core;

    // Its billows, rising through it: bumping its top up and down into domes (more in its middle), and ragging its base.
    vec3 risen = vec3(p.x, p.y - life.w, p.z);
    float baseH = h;
    if (life2.y > 0.0 || life2.z > 0.0)
    {
        float billow = textureLod(noiseTexture, risen / (tiles.z * 0.5), min(lod, 2.0)).r;
        topFalls += (billow - 0.5) * life2.y * (0.4 + 0.6 * core);
        baseH = h - billow * life2.z;
    }
    float shapeGradient = smoothstep(0.0, profile.x, baseH) * (1.0 - smoothstep(min(topFalls, 0.8), min(topFalls + 0.15 + 0.3 * core, 1.0), h));
    float densityGradient = mix(0.55, 1.0, smoothstep(0.0, 0.5, h));

    dimensional = coverage + shapeGradient - 1.0;
    if (dimensional < 0.01)
        return 0.0;

    float detail = textureLod(noiseTexture, risen / tiles.w, min(lod, 3.0)).g;
    float noise = mix(textureLod(noiseTexture, risen / tiles.z, min(lod, 2.0)).r, detail, 0.45);

    return ApplyErosion(noise, dimensional, look.z, look.w, noiseDepth) * heights.w * densityGradient;
}

// How much a thin ice sheet (clouds.high or high2) at a point in it covers, 0 to 1. Noise is stretched along x, so its strands run
// with the high wind.
float HighCloudCover(vec4 high, vec3 relative, float lod)
{
    if (high.z < -0.5 || high.y <= 0.0)
        return 0.0;
    vec2 p = relative.xz + clouds.offset.xz;
    float patches = textureLod(noiseTexture, vec3(p.y / 180000.0, 0.31, p.x / 180000.0), 1.0).b;
    float kind = high.z;
    float thin = high.w;
    float cover;

    if (kind < 0.5)
    {
        // Cirrus: soft tufts, mostly a thin veil, with short strands in it; broad noise turns the strands from one part of the sky to
        // another.
        vec2 turn = vec2(textureLod(noiseTexture, vec3(p.x / 90000.0, 0.63, p.y / 90000.0), 1.5).b, textureLod(noiseTexture, vec3(p.y / 90000.0, 0.13, p.x / 90000.0), 1.5).b) - 0.5;
        vec2 q = p + vec2(turn.x * 12000.0, turn.y * 14000.0);
        float tuft = textureLod(noiseTexture, vec3(p.x / 36000.0, 0.41, p.y / 24000.0), 1.0).b;
        float soft = textureLod(noiseTexture, vec3(q.x / 12600.0, 0.57, q.y / 7200.0), lod).b;
        float wisp = textureLod(noiseTexture, vec3(q.x / 14400.0, 0.47, q.y / 1800.0), lod).b;
        float strand = textureLod(noiseTexture, vec3(q.x / 5040.0, 0.83, q.y / 630.0), lod).b;
        float where = smoothstep(0.5 + thin, 0.76 + thin, patches * 0.3 + tuft * 0.7 + (soft - 0.5) * 0.25);
        cover = where * (0.5 + 0.5 * smoothstep(0.38, 0.75, wisp * 0.6 + strand * 0.4));
    }
    else if (kind < 1.5)
    {
        // Cirrostratus: a veil, barely varying.
        float veil = textureLod(noiseTexture, vec3(p.x / 60000.0, 0.11, p.y / 24000.0), max(lod, 1.0)).b;
        cover = (0.8 + 0.35 * (veil - 0.5)) * smoothstep(-0.05 + thin, 0.25 + thin, patches);
    }
    else
    {
        // Cirrocumulus: tiny flakes in rows, in patches.
        float flakes = textureLod(noiseTexture, vec3(p.x / 2400.0, 0.71, p.y / 1600.0), lod).g;
        float rows = textureLod(noiseTexture, vec3(p.x / 24000.0, 0.27, p.y / 6000.0), max(lod, 1.0)).b;
        cover = smoothstep(0.52, 0.7, flakes) * smoothstep(0.4 + thin, 0.62 + thin, patches * 0.6 + rows * 0.4);
    }

    return clamp(cover, 0.0, 1.0) * high.y;
}

// Whether there's an ice sheet at all.
bool HasHighCloud()
{
    return (clouds.high.z > -0.5 && clouds.high.y > 0.0) || (clouds.high2.z > -0.5 && clouds.high2.y > 0.0);
}
