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

layout(location = 0) in vec2 inAlong; // x: how far along it (0 its foot, 1 its tip); y: which edge (-1, 1; 0 the tip)
layout(location = 3) in vec4 inRoot;
layout(location = 4) in vec4 inShape;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out float vAlong;
layout(location = 3) flat out vec3 vColour;
layout(location = 4) flat out float vGust;
layout(location = 6) out float vDeep;    // how much grass stands over this point (0 at its top; straight up, as grass_blade.frag's light takes it)
layout(location = 5) out vec3 vBack;     // from this point to where it was last frame, as the wind had it then (MotionVectors)

// How much each kind gives to the wind (grass_colour.glsl's kinds: meadow, lawn, tall grass, wetland, bunchgrass).
const float KindGive[5] = float[5](1.0, 0.35, 1.15, 0.55, 0.7);

// How tall each kind stands (metres: grass_blades.comp's KindShape), and how much its leaves stop of light coming straight down through
// all of it at its thickest (an optical depth: e to the minus so much gets to its foot).
const float KindTall[5] = float[5](0.30, 0.075, 0.62, 0.55, 0.42);
const float KindDeep[5] = float[5](2.20, 1.30, 2.60, 2.20, 2.00);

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
vec3 bladePoint(vec3 foot, vec2 lean, float h, vec2 along, float width, float facing, out vec3 tangent)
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
    return point + widthWay * along.y * width * 0.5 * (1.0 - pow(t, 1.8));
}

void main()
{
    uint bits = floatBitsToUint(inRoot.w);
    float facing = float(bits & 1023u) / 1023.0 * 6.2831853;
    float random = float((bits >> 10) & 1023u) / 1023.0;
    uint kind = min((bits >> 20) & 7u, 4u);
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
    vec3 point = bladePoint(foot, lean, h, inAlong, inShape.y, facing, tangent);
    vBack = bladePoint(foot, leanBefore, h, inAlong, inShape.y, facing, tangentBefore) - point;
    float t = inAlong.x;
    vec3 side = vec3(cos(facing), 0.0, sin(facing));
    vec3 face = normalize(cross(side, tangent));

    vRelative = point;
    vNormal = normalize(face + side * inAlong.y * 0.6);
    vAlong = t;
    // (By how far under the grass's top it is: a blade bent low by a gust is deeper in it, one standing over the rest is clear of it.)
    float thick = float((bits >> 23) & 127u) / 127.0;
    float top = KindTall[kind] * h / max(inShape.x, 1e-3);
    vDeep = KindDeep[kind] * thick * clamp(1.0 - (point.y - foot.y) / top, 0.0, 1.0);
    vColour = colour;
    gl_Position = pc.viewProjection * vec4(point, 1.0);
    // (Buried: nothing drawn.)
    if (under > 0.92)
        gl_Position = vec4(0.0, 0.0, -2.0, 1.0);
}
