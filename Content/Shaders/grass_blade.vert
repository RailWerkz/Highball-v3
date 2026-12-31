#version 450
// A blade of grass (Vegetation.Blades.cs: grass_blades.comp grew it this frame), one of its levels' strips drawn for each: a curve
// from its foot to its tip (a quadratic Bézier: up from its foot, over to where it leans), tapering to a point, its normal rounded across
// it so it shades as a curved leaf does. Leaning its own way (out of its clump) and with the wind: over as the gust where it stands
// pushes it (plant_wind.glsl's gust field, so a gust rolls across a field), swaying about that, the stiffer kinds less; pushed by a
// passing train's air; pressed down by lying snow, and gone under it once it's deep enough. Seen edge-on, its width's turned toward the
// eye (its shading kept to its own facing), so a blade never thins to nothing and the grass stays thick from every side (after Ghost of
// Tsushima's grass, GDC 2021).
#include "plant_common.glsl"
#include "plant_wind.glsl"
#include "shadows.glsl"
#include "snow.glsl"
#include "grass_light.glsl"

layout(location = 0) in vec2 inAlong; // x: how far along it (0 its foot, 1 its tip); y: which edge (-1, 1; 0 the tip)
layout(location = 3) in vec4 inRoot;
layout(location = 4) in vec4 inShape;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out float vAlong;
layout(location = 3) flat out vec3 vColour;
layout(location = 4) flat out float vGust;
layout(location = 6) out float vDeep;    // how much grass stands over this point (0 at its top; straight up, as grass_blade.frag's light takes it)
layout(location = 7) flat out vec3 vSunEven; // the sun's light and the sky's here over what the grass's depth leaves of them (grass_blade.frag)
layout(location = 8) flat out float vSkyEven;
layout(location = 5) out vec3 vBack;     // from this point to where it was last frame, as the wind had it then (MotionVectors)

// How much each kind gives to the wind (grass_colour.glsl's kinds: meadow, lawn, tall grass, wetland, bunchgrass; then grass_blades.comp's
// other plants: a broad leaf, a seed head, a clover's leaflet).
const float KindGive[8] = float[8](1.0, 0.35, 1.15, 0.55, 0.7, 0.35, 0.9, 0.25);
const uint BroadLeaf = 5u, SeedHead = 6u, Clover = 7u;

// How tall each kind stands (metres: grass_blades.comp's KindShape), and how much its leaves stop of light coming straight down through
// all of it at its thickest (an optical depth: e to the minus so much gets to its foot).
const float KindTall[8] = float[8](0.30, 0.075, 0.62, 0.55, 0.42, 0.30, 0.45, 0.13);
const float KindDeep[8] = float[8](2.20, 1.30, 2.60, 2.20, 2.00, 1.80, 2.20, 1.30);

// How wide a blade is so far along it, of its widest: tapering to its tip; a broad leaf's widest by its middle; a head or a leaflet on a
// thin stalk. (The last level's a triangle, with no middle to be wide at.)
float widthAt(uint kind, float t)
{
    float blade = 1.0 - pow(t, 1.8);
    if (kind < BroadLeaf)
        return blade;
    if (pc.band.x > 1.2)
        return blade * (kind == BroadLeaf ? 0.8 : 0.35);
    return kind == BroadLeaf ? 0.15 + 0.85 * sin(3.14159 * pow(t, 0.8)) : t < 0.62 ? 0.45 : 1.5;
}

// Where the wind leans a blade (its own lean given): bent over as the push's square, its own lean given up to it, swaying about it;
// pushed by a passing train's air. past: as they had it last frame.
vec2 windLean(vec2 lean, vec2 place, vec3 foot, float h, float random, float give, bool past, out float gust)
{
    vec2 air = wind.air.xz;
    float speed = length(air);
    gust = gustAt(place, past);
    if (speed > 0.05)
    {
        vec2 dir = air / speed;
        float push = speed * mix(0.35, 1.4, gust) * give;
        float bend = min(push * push / 110.0, 0.85);
        float clock = wind.trains.y - (past ? wind.before.z : 0.0);
        float sway = sin(clock * (1.7 + 0.9 * random) + random * 6.2831853 + dot(place, vec2(0.21, 0.17))) * 0.2 * min(push / 5.0, 1.0);
        lean = lean * (1.0 - 0.6 * min(bend * 1.5, 1.0)) + dir * bend * (1.0 + sway) + vec2(-dir.y, dir.x) * sway * 0.3 * bend;
    }
    if (wind.trains.x > 0.5)
        lean += trainPush(foot + vec3(0.0, h, 0.0), foot, random, past) * 0.6 * give;
    return lean;
}

// A point of a blade (along: how far along it, and which edge), leaning so far (pressed by snow already), h tall.
vec3 bladePoint(vec3 foot, vec2 lean, float h, vec2 along, float width, float facing, uint kind, out vec3 tangent)
{
    float over = length(lean);
    if (over > 0.92)
    {
        lean *= 0.92 / over;
        over = 0.92;
    }

    vec3 tipWay = vec3(lean.x, sqrt(1.0 - over * over), lean.y);
    vec3 p0 = foot;
    vec3 p1 = foot + vec3(0.0, h * 0.55, 0.0) + vec3(lean.x, 0.0, lean.y) * h * 0.2;
    vec3 p2 = foot + tipWay * h;
    float t = along.x;
    float u = 1.0 - t;
    vec3 point = u * u * p0 + 2.0 * u * t * p1 + t * t * p2;
    tangent = normalize(2.0 * u * (p1 - p0) + 2.0 * t * (p2 - p1) + vec3(0.0, 1e-4, 0.0));
    vec3 side = vec3(cos(facing), 0.0, sin(facing));
    vec2 toward = foot.xz / max(length(foot.xz), 1e-3);
    vec2 across = vec2(-toward.y, toward.x);
    float edgeOn = abs(dot(side.xz, toward));
    vec2 seen = across * (dot(side.xz, across) < 0.0 ? -1.0 : 1.0);
    vec3 widthWay = normalize(vec3(mix(side.xz, seen, smoothstep(0.35, 1.0, edgeOn) * 0.9), 0.0).xzy);
    return point + widthWay * along.y * width * 0.5 * widthAt(kind, t);
}

void main()
{
    uint bits = floatBitsToUint(inRoot.w);
    float facing = float(bits & 255u) / 255.0 * 6.2831853;
    float random = float((bits >> 8) & 255u) / 255.0;
    uint kind = (bits >> 16) & 7u;
    uint look = floatBitsToUint(inShape.w);
    vec3 colour = vec3(float(look & 0xFFu), float((look >> 8) & 0xFFu), float((look >> 16) & 0xFFu)) / 255.0;
    colour = colour * colour * 0.5;
    float leanAngle = float(look >> 24) / 255.0 * 6.2831853;
    float h = inShape.x;
    vec3 foot = standingAt(inRoot.xyz);
    vec2 place = placeNear(inRoot.xyz, pc.camera.xz).xz;

    // (Its own lean, then the wind's; and where the wind had it last frame, for its motion.)
    vec2 own = vec2(cos(leanAngle), sin(leanAngle)) * inShape.z;
    float give = KindGive[kind];
    float gust, gustBefore;
    vec2 lean = windLean(own, place, foot, h, random, give, false, gust);
    vec2 leanBefore = windLean(own, place, foot, h, random, give, true, gustBefore);
    vGust = length(wind.air.xz) > 0.05 ? (gust - 0.5) * min(length(wind.air.xz) / 8.0, 1.0) : 0.0;

    // (Lying snow presses it over and down; deeper than it stands, it's buried.)
    vec3 world = foot + pc.camera.xyz + pc.cameraLow.xyz;
    float snow = shadow.weather.x > 0.0 ? max(snowLying(world.xz), 0.0) : 0.0;
    float under = snow / max(h, 1e-3);
    if (under > 0.0)
    {
        vec2 way = length(lean) > 1e-3 ? normalize(lean) : vec2(cos(facing), sin(facing));
        vec2 wayBefore = length(leanBefore) > 1e-3 ? normalize(leanBefore) : vec2(cos(facing), sin(facing));
        lean += way * min(under, 1.0) * 0.7;
        leanBefore += wayBefore * min(under, 1.0) * 0.7;
        h *= 1.0 - 0.4 * min(under, 1.0);
    }

    vec3 tangent, tangentBefore;
    // (pc.band.x: how much wider this level's drawn, for what its fewer pieces cut off it; y: how deep in the grass its foot's taken to be.
    // Vegetation.Blades.cs's LevelEven.)
    float width = inShape.y * pc.band.x;
    vec3 point = bladePoint(foot, lean, h, inAlong, width, facing, kind, tangent);
    vBack = bladePoint(foot, leanBefore, h, inAlong, width, facing, kind, tangentBefore) - point;
    float t = inAlong.x;
    vec3 side = vec3(cos(facing), 0.0, sin(facing));
    vec3 face = normalize(cross(side, tangent));

    vRelative = point;
    vNormal = normalize(face + side * inAlong.y * 0.6);
    vAlong = 1.0 - (1.0 - t) * pc.band.y;
    // (By how far under the grass's top it is: a blade bent low by a gust is deeper in it, one standing over the rest is clear of it.)
    float thick = float((bits >> 19) & 63u) / 63.0;
    float top = KindTall[kind] * h / max(inShape.x, 1e-3);
    // (A blade laid flat lies on top of the others laid with it; the low plants stand in grass taller than they are.)
    top *= mix(1.0, sqrt(max(1.0 - inShape.z * inShape.z, 0.05)), smoothstep(0.55, 0.8, inShape.z));
    if (kind == BroadLeaf || kind == Clover)
        top = KindTall[kind];
    // (Nearing where the blades end (pc.band.z) fewer and fewer stand, each more in the open: not shaded by the last, as bright as the
    // ground they stand on.)
    float open = pc.band.z > 0.0 ? smoothstep(0.15, 0.7, length(foot.xz) / pc.band.z) : 0.0;
    float whole = KindDeep[kind] * thick * pc.band.y * (1.0 - open);
    vDeep = whole * clamp(1.0 - (point.y - foot.y) / top, 0.0, 1.0);
    // (And all of it made up for by what of it is seen on average from here (grass_light.glsl), so a field's as bright as the ground's drawn past
    // the blades however steeply it's looked down on: no brighter or darker circle about the eye. Then its patch's own share of the sun.)
    vec3 eye = foot + vec3(0.0, top * 0.5, 0.0);
    float look2 = length(eye) / max(-eye.y, 0.05 * length(eye));
    float patchSun = float((bits >> 25) & 31u) / 31.0;
    patchSun *= patchSun * 3.0;
    float ground = mix(GroundEven.x, GroundEven.y, open);
    vSunEven = ground * patchSun / max(sunSeen(whole, look2, pc.sun.xyz), vec3(0.2));
    vSkyEven = ground / max(seenThrough(whole, look2, SkyDims), 0.3);
    vColour = colour / alongSeen(whole, look2);
    gl_Position = pc.viewProjection * vec4(point, 1.0);
    // (Buried: nothing drawn.)
    if (under > 0.92)
        gl_Position = vec4(0.0, 0.0, -2.0, 1.0);
}
