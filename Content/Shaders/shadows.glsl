// The sun's shadows, from SunShadows (set 2). Positions are relative to the camera, as everywhere in the world shaders.

layout(set = 2, binding = 0) uniform ShadowUniforms
{
    mat4 cascades[4];
    vec4 splits;  // how far each cascade reaches along the view
    vec4 forward; // the view's direction; w: 1 when there are shadows to read
    vec4 texels;  // each cascade's texel, in metres
    vec4 horizon; // xy: the horizon map's middle relative to the camera; z: 1 / its width; w: 1 when there is one
    vec4 clouds;      // the clouds' shadow map (Clouds): xy its middle relative to the camera; z: one over its width; w: 1 when there is one
    mat4 occlusionViewProjection; // the camera as it was when the ambient occlusion was worked out (Gtao: last frame's)
    vec4 occlusion;   // x: 1 when there's ambient occlusion to read; y: how much of it's taken
    vec4 occlusionMoved; // how far the camera's moved since then
    vec4 moving;      // each cascade's: 1 where anything moving was drawn into its moving layer
    mat4 topDown;     // the map looking straight down on what's round the camera (SunShadows.RenderTopDown)
    vec4 topDownArea; // x: 1 when there is one; y: its texel (metres)
    vec4 weather;     // x: snow lying (metres); y: the ground's wetness; z: how hard rain's falling; w: seconds, wrapped
    vec4 wind;        // xz: the wind (m/s, east and south); y: the air's temperature (°C); w: how hard snow's falling
    vec4 air;         // the light in the air (Atmospherics): x its near, y its far (metres), z its slices; w 1 when there is any
    vec4 screen;      // the world's picture: width and height in pixels, and one over each
    vec4 swept;       // the swept map: x, z its north-west corner relative to the camera; y metres a cell; w cells a side (0: none)
    vec4 lampCount;   // x: how many lamps have shadows
    mat4 lamps[8];    // each shadowed lamp's view (SunShadows.RenderLamps)
    vec4 snowArea;    // the snow field (SnowField): x, z its north-west corner relative to the camera; y metres a texel; w texels a side (0: none)
    vec4 snowLevel;   // x: the height its tops are measured from, relative to the camera; y: how far out its surface is drawn (metres)
    mat4 cabLight;    // the cab ridden in's own map (SunShadows.RenderCab)
    vec4 cabCentre;   // inside the cab ridden in, widened: its middle relative to the camera; w 1 when there's one
    vec4 cabTurn;     // its turn (a quaternion)
    vec4 cabHalf;     // xyz: half its size; w: its map's texel (metres)
    vec4 rooms;       // x: how many of the buildings' rooms round the camera there are (IndoorRooms); yz: the middle of a circle round them
                      // all, relative to the camera; w: its radius squared
    vec4 roomPlace[8]; // each's middle, at its roof's underside where that's highest, relative to the camera; w: how far its corners
                       // are from that, squared
    vec4 roomTurn[8];  // xy: its across, east and south; z: how much its roof falls a metre; w: where along its fall it's highest
    vec4 roomHalf[8];  // x, y: half its size across and along; z: 1 when its roof falls along it; w: how far down it goes
    vec4 roomSides[8]; // where the ways in its sides end: across - and +, along - and + (its first after the last room's)
    vec4 roomWays[96]; // xy: from where to where along its side; z: its top, relative to the camera; w: how far in from the side it's for (an
                       // open one's, all: 1e9 out of doors, 2e9 to the next room)
    vec4 roomProbes[8]; // xyz: how many probes of the light in it across, up and along (none: 0); w: its first's place in the list (indoor.glsl)
    vec4 roomProbeFirst[8]; // its first's, from its middle, in its own axes
    vec4 roomProbeStep[8];  // one over how far apart they are
    vec4 roomLamps;    // x: how much of their light the rooms' lamps have, for how bright the day is
    mat4 trackLight[3];   // the track's own fine maps, each wider than the last (SunShadows.RenderTrack)
    vec4 trackCentre[3];  // each's middle relative to the camera; w: its texel (metres), 0 when there's none
} shadow;

layout(set = 2, binding = 1) uniform sampler2DArrayShadow shadowMap;
// How high the land rises round each point, in eight directions from east going round towards +z, as the sine of the angle.
layout(set = 2, binding = 2) uniform sampler2D horizonMap0;
layout(set = 2, binding = 3) uniform sampler2D horizonMap1;
// How much of the light gets through the clouds over the ground round the camera (r).
layout(set = 2, binding = 4) uniform sampler2D cloudShadowMap;
// The ambient occlusion worked out last frame (Gtao): r what of the sky's open at a point; g its distance from the eye then.
layout(set = 2, binding = 5) uniform sampler2D occlusionMap;
// What's open to the sky round the camera, looked at from straight above (compared: 1 open, 0 under something).
layout(set = 2, binding = 6) uniform sampler2DArrayShadow topDownMap;
// The shadowed lamps' depth, a layer each.
layout(set = 2, binding = 7) uniform sampler2DArrayShadow lampShadowMap;
// The light in the air, gathered from the eye out (Atmospherics): rgb what's scattered in towards the eye, a what of the light behind
// gets through, at each place on the screen and depth.
layout(set = 2, binding = 8) uniform sampler3D airVolume;
// The swept map: how cleared of snow each cell of track round the camera is, a byte each, four to a word.
layout(std430, set = 2, binding = 9) readonly buffer SweptCells
{
    uint sweptCells[];
};
// The snow's grain (snow.glsl, weather.glsl): its normal map (x and y in red and green) and its height map (red), repeating.
layout(set = 2, binding = 10) uniform sampler2D snowNormalMap;
layout(set = 2, binding = 11) uniform sampler2D snowHeightMap;
// Deep snow's surface round the camera (SnowField): r its top over the level shadow.snowLevel.x gives, g how deep it is there, b how
// much of it plows threw, a how much is packed in a plowed cut.
layout(set = 2, binding = 12) uniform sampler2D snowField;
// The shadow map's depths themselves (1 nearest the sun), for how far off what's in the way is.
layout(set = 2, binding = 13) uniform sampler2DArray shadowDepthMap;
// The cab ridden in's own depth, seen from the sun, only it in it, its glass left out (one layer).
layout(set = 2, binding = 14) uniform sampler2DArrayShadow cabShadowMap;
// The rails, ties and plates near the camera, seen from the sun, finely (one layer).
layout(set = 2, binding = 16) uniform sampler2DArrayShadow trackShadowMap;

// The snow field at a place (x, z relative to the camera), for a field lying where area says (shadow.snowArea's form: given, for what's
// drawn before this frame's uniforms are); none off it.
vec4 snowFieldRead(vec2 relative, vec4 area)
{
    if (area.w < 1.0)
        return vec4(0.0);
    vec2 uv = (relative - area.xz) / (area.y * area.w);
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))))
        return vec4(0.0);
    return textureLod(snowField, uv, 0.0);
}

// How open a point is to the sky above (1 open, 0 under a bridge, a tree, a canopy or a train): 1 off the map.
float skyOpen(vec3 relative)
{
    if (shadow.topDownArea.x < 0.5)
        return 1.0;
    vec4 p = shadow.topDown * vec4(relative + vec3(0.0, 0.05, 0.0), 1.0);
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    // (Off its sides, or under its floor where nothing was drawn: open.)
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || p.z < 0.0)
        return 1.0;
    // (Softened over a few texels, so the edge of a bridge's dry patch isn't stepped.)
    vec2 step = vec2(1.5) / vec2(textureSize(topDownMap, 0).xy);
    float open = texture(topDownMap, vec4(uv + vec2(-step.x, -step.y), 0.0, p.z))
               + texture(topDownMap, vec4(uv + vec2(step.x, -step.y), 0.0, p.z))
               + texture(topDownMap, vec4(uv + vec2(-step.x, step.y), 0.0, p.z))
               + texture(topDownMap, vec4(uv + vec2(step.x, step.y), 0.0, p.z));
    return open * 0.25;
}

// How lit a point is by a shadowed lamp (its layer), 1 out of its view.
float lampShadow(int layer, vec3 relative, vec3 n)
{
    vec4 p = shadow.lamps[layer] * vec4(relative + n * 0.04, 1.0);
    if (p.w <= 0.0)
        return 1.0;
    p.xyz /= p.w;
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))))
        return 1.0;
    vec2 off = vec2(0.75) / vec2(textureSize(lampShadowMap, 0).xy);
    return (texture(lampShadowMap, vec4(uv + vec2(-off.x, -off.y), float(layer), p.z))
          + texture(lampShadowMap, vec4(uv + vec2(off.x, -off.y), float(layer), p.z))
          + texture(lampShadowMap, vec4(uv + vec2(-off.x, off.y), float(layer), p.z))
          + texture(lampShadowMap, vec4(uv + vec2(off.x, off.y), float(layer), p.z))) * 0.25;
}

// How cleared of snow the track at a point is (0 buried to 1 swept), blended between the cells round it; 0 off the map.
float sweptByte(ivec2 c)
{
    int side = int(shadow.swept.w);
    if (c.x < 0 || c.y < 0 || c.x >= side || c.y >= side)
        return 0.0;
    int i = c.y * side + c.x;
    return float((sweptCells[i >> 2] >> ((i & 3) * 8)) & 0xFFu) / 255.0;
}

float sweptAt(vec3 relative)
{
    if (shadow.swept.w < 1.0)
        return 0.0;
    vec2 f = (relative.xz - shadow.swept.xz) / shadow.swept.y - 0.5;
    ivec2 c = ivec2(floor(f));
    vec2 t = f - vec2(c);
    return mix(mix(sweptByte(c), sweptByte(c + ivec2(1, 0)), t.x), mix(sweptByte(c + ivec2(0, 1)), sweptByte(c + ivec2(1, 1)), t.x), t.y);
}

// How many of the cascades, nearest first, soften with distance; how many texels a shadow's edge is ever softened each way, how much
// (metres each way) for each metre between what casts it and what it falls on (the sun's own width makes it 0.005: more, as leaves'
// shadows are too fine for the map), and the taps it's made of. (HARD_SHADOWS, for what's too many points or too soft to show: none.)
const int SoftCascades = 2;
const float SoftMost = 5.0;
const float SoftPerMetre = 0.012;
const int SoftTaps = 16;

// Whether what's being shadowed is leaves (foliageSunShadow), and how they're softened in the far cascades: how many texels round, in
// how many taps.
bool shadowFoliage = false;
const float LeafFarSoft = 1.5;
const int LeafFarTaps = 8;

// How much of the sun the leaves of a tree's crown keep in the last cascade, and past it (crownSunShadow; else 1): its texels are metres
// wide and it's looked up that far off a surface, so out of the crown, whose own leaves no longer shade each other: without this every
// crown past it came out lighter, a line across the woods where it begins.
const float CrownLit = 0.75;
float lastCascadeLit = 1.0;

// How lit a point is in a shadow layer, 0 to 1: four filtered taps (each the hardware's own 2 x 2 compare) three quarters of a
// texel off each way, for an edge a couple of texels soft at under half the cost of a 3 x 3 grid. lift: how far off the
// surface along its normal it's looked up, so a surface doesn't shadow itself.
float shadowInLayer(int layer, mat4 cascade, vec3 relative, vec3 n, float lift, float nl)
{
    vec4 p = cascade * vec4(relative + n * lift, 1.0);
    // The world's viewport is flipped so +y is up, and these were drawn the same way.
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);

    vec2 step = vec2(1.0) / vec2(textureSize(shadowMap, 0).xy);
#ifndef HARD_SHADOWS
    // (The near cascades': softer the further off what's in the way is, as the sun's shadows are: a leaf's blurred, a rail's crisp, so
    // trees' dapples don't strobe as they pass. What's in the way is looked for within the most it's ever softened; where there's
    // nothing, or it's close by, the four taps below.)
    int c = layer & 3;
    if (c < SoftCascades)
    {
        float metres = 1.0 / length(vec3(cascade[0].z, cascade[1].z, cascade[2].z)); // how far a whole depth is
        // (A slope rises towards the sun across what's looked at round it: that much isn't in its own way.)
        float slope = shadow.texels[c] * min(sqrt(max(1.0 - nl * nl, 0.0)) / max(nl, 0.05), 2.0) / metres;
        float away = 0.0, found = 0.0;
        for (int k = 0; k < 5; k++)
        {
            vec2 at = k == 0 ? vec2(0.0) : vec2((k & 1) * 2 - 1, (k & 2) - 1) * SoftMost * 0.7;
            vec4 depths = textureGather(shadowDepthMap, vec3(uv + at * step, float(layer)), 0);
            vec4 nearer = depths - (p.z + slope * SoftMost);
            vec4 blocks = vec4(greaterThan(nearer, vec4(0.0)));
            away += dot(max(depths - p.z, 0.0), blocks);
            found += dot(blocks, vec4(1.0));
        }

        float soft = found > 0.0 ? min(away / found * metres * SoftPerMetre / shadow.texels[c], SoftMost) : 0.0;
        if (soft > 1.0)
        {
            float sum = 0.0;
            for (int k = 0; k < SoftTaps; k++)
            {
                float r = sqrt((float(k) + 0.5) / float(SoftTaps)) * soft;
                float a = float(k) * 2.39996323;
                sum += texture(shadowMap, vec4(uv + vec2(cos(a), sin(a)) * r * step, float(layer), p.z + slope * r));
            }
            return sum / float(SoftTaps);
        }
    }
#endif

    // (Leaves in the far cascades: a fixed blur, LeafFarSoft texels round, so the dapples of leaves about a texel across don't flicker.)
    if (shadowFoliage && (layer & 3) >= SoftCascades)
    {
        float sum = 0.0;
        for (int k = 0; k < LeafFarTaps; k++)
        {
            float r = sqrt((float(k) + 0.5) / float(LeafFarTaps)) * LeafFarSoft;
            float a = float(k) * 2.39996323;
            sum += texture(shadowMap, vec4(uv + vec2(cos(a), sin(a)) * r * step, float(layer), p.z));
        }
        return sum / float(LeafFarTaps);
    }

    vec2 off = step * 0.75;
    float lit = texture(shadowMap, vec4(uv + vec2(-off.x, -off.y), float(layer), p.z))
              + texture(shadowMap, vec4(uv + vec2(off.x, -off.y), float(layer), p.z))
              + texture(shadowMap, vec4(uv + vec2(-off.x, off.y), float(layer), p.z))
              + texture(shadowMap, vec4(uv + vec2(off.x, off.y), float(layer), p.z));
    return lit * 0.25;
}

// A cascade's what stays put (its layer) and, where anything moving was drawn into it, what moves (the layer four on, drawn the same
// way): the darker of the two.
float shadowInCascade(int cascade, vec3 relative, vec3 n, float nl)
{
    // Off the surface along its normal, more when the sun grazes it.
    float lift = shadow.texels[cascade] * (1.0 + 2.0 * (1.0 - nl));
    float lit = shadowInLayer(cascade, shadow.cascades[cascade], relative, n, lift, nl);
    if (shadow.moving[cascade] > 0.5)
        lit = min(lit, shadowInLayer(cascade + 4, shadow.cascades[cascade], relative, n, lift, nl));
    return lit;
}

float cascadeShadow(vec3 relative, vec3 n, float nl, float depth);

// How soft the cab's own shadows' edges are (metres each way: the sun's width, a window's frame a metre off), and how far past its box
// towards the sun the cascades are read for the rest of the world (clear of its walls and roof, and of their blur in the cascades).
const float CabSoft = 0.005;
const float CabClear = 0.3;

// A vector (relative to the cab's box's middle) in the box's own frame: turned back by its turn.
vec3 cabFrame(vec3 v)
{
    vec3 q = -shadow.cabTurn.xyz;
    return v + 2.0 * cross(q, cross(q, v) + shadow.cabTurn.w * v);
}

// How lit a point inside the cab ridden in is by what of the cab's in the way, 0 to 1: its own map, lifted off the surface and
// softened by its own texel (millimetres), as shadowInLayer does a cascade.
float cabShadow(vec3 relative, vec3 n, float nl)
{
    float texel = shadow.cabHalf.w;
    vec4 p = shadow.cabLight * vec4(relative + n * texel * (1.0 + 2.0 * (1.0 - nl)), 1.0);
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    vec2 step = vec2(1.0) / vec2(textureSize(cabShadowMap, 0).xy);
#ifndef HARD_SHADOWS
    float metres = 1.0 / length(vec3(shadow.cabLight[0].z, shadow.cabLight[1].z, shadow.cabLight[2].z));
    float slope = texel * min(sqrt(max(1.0 - nl * nl, 0.0)) / max(nl, 0.05), 2.0) / metres;
    float soft = max(CabSoft / texel, 1.0);
    float sum = 0.0;
    for (int k = 0; k < SoftTaps; k++)
    {
        float r = sqrt((float(k) + 0.5) / float(SoftTaps)) * soft;
        float a = float(k) * 2.39996323;
        sum += texture(cabShadowMap, vec4(uv + vec2(cos(a), sin(a)) * r * step, 0.0, p.z + slope * r));
    }
    return sum / float(SoftTaps);
#else
    vec2 off = step * 0.75;
    return (texture(cabShadowMap, vec4(uv + vec2(-off.x, -off.y), 0.0, p.z))
          + texture(cabShadowMap, vec4(uv + vec2(off.x, -off.y), 0.0, p.z))
          + texture(cabShadowMap, vec4(uv + vec2(-off.x, off.y), 0.0, p.z))
          + texture(cabShadowMap, vec4(uv + vec2(off.x, off.y), 0.0, p.z))) * 0.25;
#endif
}

// The room a point's in (-1: none), and where it is in it: across and along from its middle.
int roomOf(vec3 relative, out vec2 at)
{
    at = vec2(0.0);
    vec2 near = relative.xz - shadow.rooms.yz;
    if (dot(near, near) > shadow.rooms.w)
        return -1;
    int rooms = int(shadow.rooms.x);
    for (int r = 0; r < rooms; r++)
    {
        vec4 place = shadow.roomPlace[r];
        vec3 d = relative - place.xyz;
        if (d.y > 0.0 || dot(d.xz, d.xz) > place.w)
            continue;
        vec2 across = shadow.roomTurn[r].xy;
        at = vec2(dot(d.xz, across), dot(d.xz, vec2(-across.y, across.x)));
        vec4 size = shadow.roomHalf[r];
        float fall = abs((size.z > 0.5 ? at.y : at.x) - shadow.roomTurn[r].w) * shadow.roomTurn[r].z;
        if (all(lessThan(abs(at), size.xy)) && d.y < -fall && d.y > -size.w)
            return r;
    }

    return -1;
}

// Where the ways in a side of a room (0 to 3: across - and +, along - and +) are in roomWays: the first, and the one past the last.
ivec2 waysOf(int r, int side)
{
    return ivec2(side > 0 ? shadow.roomSides[r][side - 1] : r > 0 ? shadow.roomSides[r - 1].w : 0.0, shadow.roomSides[r][side]);
}

// Whether a point in a room is outside a shut door's sheet: in the door's way (its edges are widened by IndoorRooms.Edge), out from the sheet.
bool shutOut(int r, vec2 at, float up)
{
    vec2 deep = shadow.roomHalf[r].xy - abs(at);
    bool side = deep.x < deep.y;
    float d = side ? deep.x : deep.y;
    if (d > 0.4)
        return false;
    float by = side ? at.y : at.x;
    ivec2 ways = waysOf(r, side ? (at.x > 0.0 ? 1 : 0) : (at.y > 0.0 ? 3 : 2));
    for (int w = ways.x; w < ways.y; w++)
    {
        vec4 hole = shadow.roomWays[w];
        if (hole.w < 1e8 && d <= hole.w && by > hole.x + 0.14 && by < hole.y - 0.14 && up < hole.z - 0.14)
            return true;
    }

    return false;
}

// How wide a lamp's taken to be, for how soft a building's shadow of it is at its edges (metres).
const float LampWide = 1.5;

// How much of a lamp gets by a building's edge that the way to a point cuts through, in and out of it so far along (0 to 1 of its length):
// more the less of it it cuts through, softer the further past it the point is. None where the lamp or the point's in it.
float lampGetsBy(float in_, float out_, float length_)
{
    if (in_ <= 0.0 || out_ >= 1.0)
        return 0.0;
    return 1.0 - smoothstep(0.0, 2.0 * LampWide * (1.0 - out_), (out_ - in_) * length_);
}

// How much of a lamp in none of the rooms gets to a point past those of them its light reaches (a bit each: IndoorRooms.Reached): what goes
// through one goes in and out by its open ways, softly at their edges, and lights a shut door's outside; none goes through a wall or a roof.
float lampGetsPast(int reached, vec3 lamp, vec3 relative)
{
    float share = 1.0;
    for (int left = reached; left != 0; left &= left - 1)
    {
        int r = findLSB(left);
        vec4 turn = shadow.roomTurn[r], size = shadow.roomHalf[r];
        vec2 across = turn.xy, along = vec2(-across.y, across.x);
        vec3 a = lamp - shadow.roomPlace[r].xyz, b = relative - shadow.roomPlace[r].xyz;
        vec2 from = vec2(dot(a.xz, across), dot(a.xz, along)), to = vec2(dot(b.xz, across), dot(b.xz, along));
        // (Where the way from the lamp to the point goes in and out between its sides.)
        vec2 way = to - from;
        way = mix(way, vec2(1e-5), lessThan(abs(way), vec2(1e-5)));
        vec2 towards = sign(way), comes = (-towards * size.xy - from) / way, goes = (towards * size.xy - from) / way;
        float t0 = max(max(comes.x, comes.y), 0.0), t1 = min(min(goes.x, goes.y), 1.0);
        if (t0 >= t1)
            continue;
        // (And between its bottom and its roof's two falls: how far out of each it is where it comes in at the sides, and where it goes.)
        vec2 u = (size.z > 0.5 ? vec2(mix(from.y, to.y, t0), mix(from.y, to.y, t1)) : vec2(mix(from.x, to.x, t0), mix(from.x, to.x, t1))) - turn.w;
        vec2 up = mix(vec2(a.y), vec2(b.y), vec2(t0, t1));
        vec3 in_ = vec3(up.x + u.x * turn.z, up.x - u.x * turn.z, -up.x - size.w), out_ = vec3(up.y + u.y * turn.z, up.y - u.y * turn.z, -up.y - size.w);
        if (any(lessThan(max(-in_, -out_), vec3(0.0))))
            continue;
        if (any(greaterThan(in_, vec3(0.0))) || any(greaterThan(out_, vec3(0.0))))
        {
            // (Over it, or through its roof: over it where it's come down past one fall only after it's gone up past the other.)
            vec3 t = in_ / (in_ - out_ + vec3(1e-9));
            vec3 first = mix(vec3(0.0), t, greaterThan(in_, vec3(0.0))), last = mix(vec3(1.0), t, greaterThan(out_, vec3(0.0)));
            float under = max(max(first.x, first.y), first.z), over = min(min(last.x, last.y), last.z);
            if (under >= over)
                continue;
            share *= lampGetsBy(mix(t0, t1, under), mix(t0, t1, over), distance(a, b));
            if (share <= 0.0)
                return 0.0;
            continue;
        }

        float through = 1.0;

        for (int end = t0 > 0.0 ? 0 : 1; end < (t1 < 1.0 ? 2 : 1); end++)
        {
            float t = end == 0 ? t0 : t1;
            bool side = end == 0 ? comes.x > comes.y : goes.x < goes.y;
            vec2 at = mix(from, to, t);
            float by = side ? at.y : at.x, high = (end == 0 ? up.x : up.y) + shadow.roomPlace[r].y;
            float deep = side ? size.x - abs(to.x) : size.y - abs(to.y);
            float soft = 0.05 + 0.08 * distance(a, b) * (1.0 - t);
            float open = 0.0;
            ivec2 ways = waysOf(r, side ? (at.x > 0.0 ? 1 : 0) : (at.y > 0.0 ? 3 : 2));
            for (int w = ways.x; w < ways.y; w++)
            {
                vec4 hole = shadow.roomWays[w];
                float inside = min(min(by - hole.x, hole.y - by), hole.z - high);
                if (hole.w > 1e8)
                    open = max(open, smoothstep(-soft, soft, inside));
                else if (end == 0 && t1 >= 1.0 && inside > 0.0 && deep <= hole.w)
                    open = 1.0;
            }

            through *= open;
        }

        share *= max(through, lampGetsBy(t0, t1, distance(a, b)));
        if (share <= 0.0)
            return 0.0;
    }

    return share;
}

// How much of a lamp in a room gets to a point by its open ways (through the next rooms too), softly at a way's edges, softer the further
// past it; none past a wall, a shut door or a roof, or from a lamp in no room here.
float lampReachesOut(vec3 lamp, vec3 relative)
{
    vec3 from = lamp;
    float share = 1.0;
    bool next = true;
    for (int step = 0; step < 4; step++)
    {
        vec2 at;
        int r = roomOf(from, at);
        if (r < 0)
            return next ? 0.0 : share;
        vec3 to = relative - from;
        vec2 across = shadow.roomTurn[r].xy, along = vec2(-across.y, across.x);
        vec2 way = vec2(dot(to.xz, across), dot(to.xz, along));
        vec2 far = (shadow.roomHalf[r].xy - at * sign(way)) / max(abs(way), vec2(1e-5));
        float t = min(far.x, far.y);
        if (t >= 1.0)
            return share;
        bool side = far.x < far.y;
        vec2 out_ = at + way * t;
        float by = side ? out_.y : out_.x;
        float up = from.y + to.y * t;
        if (up > shadow.roomPlace[r].y - abs((shadow.roomHalf[r].z > 0.5 ? out_.y : out_.x) - shadow.roomTurn[r].w) * shadow.roomTurn[r].z)
            return 0.0;
        float soft = 0.05 + 0.08 * length(to) * (1.0 - t);
        float open = 0.0;
        next = false;
        ivec2 ways = waysOf(r, side ? (way.x > 0.0 ? 1 : 0) : (way.y > 0.0 ? 3 : 2));
        for (int w = ways.x; w < ways.y; w++)
        {
            vec4 hole = shadow.roomWays[w];
            float its = hole.w > 1e8 ? smoothstep(-soft, soft, min(min(by - hole.x, hole.y - by), hole.z - up)) : 0.0;
            if (its > open)
            {
                open = its;
                next = hole.w > 1.5e9; // (into the next room, not out of doors)
            }
        }

        share *= open;
        if (share <= 0.0)
            return 0.0;
        from += to * t;
        from.xz += side ? across * sign(way.x) * 0.01 : along * sign(way.y) * 0.01;
    }

    return 0.0;
}

// Whether the sun can reach a point by the buildings' rooms: anything out of them, and what's in one whose way to the sun leaves it by one
// of its ways in (through the next room too, where that's what the way leads to), the shadow map telling the rest. The map alone lets it in
// under a roof: its casters are pushed off the sun, metres where it's low over the roof.
bool sunReachesIn(vec3 relative, vec3 sun)
{
    for (int step = 0; step < 3; step++)
    {
        vec2 at;
        int r = roomOf(relative, at);
        if (r < 0)
            return true;
        vec2 across = shadow.roomTurn[r].xy;
        vec2 way = vec2(dot(sun.xz, across), dot(sun.xz, vec2(-across.y, across.x)));
        vec2 off = shadow.roomHalf[r].xy - at * sign(way);
        vec2 far = off / max(abs(way), vec2(1e-5));
        bool side = far.x < far.y;
        float t = min(far.x, far.y);
        vec2 out_ = at + way * t;
        float along = side ? out_.y : out_.x;
        float up = relative.y + sun.y * t;
        // (Out through the roof before it comes to that side, where the way's as high as the roof.)
        float under = shadow.roomPlace[r].y - abs((shadow.roomHalf[r].z > 0.5 ? out_.y : out_.x) - shadow.roomTurn[r].w) * shadow.roomTurn[r].z;
        if (up > under)
            return false;
        float deep = side ? off.x : off.y;
        int k = side ? (way.x > 0.0 ? 1 : 0) : (way.y > 0.0 ? 3 : 2);
        ivec2 ways = waysOf(r, k);
        bool through = false;
        for (int w = ways.x; w < ways.y && !through; w++)
        {
            vec4 hole = shadow.roomWays[w];
            through = along > hole.x && along < hole.y && up < hole.z && deep <= hole.w;
        }

        if (!through)
            return false;
        // (On from just past that side.)
        relative += sun * t;
        relative.xz += side ? across * sign(way.x) * 0.01 : vec2(-across.y, across.x) * sign(way.y) * 0.01;
    }

    return true;
}

// How much of the sun reaches a point past what's on the ground. Cascades blend over the last tenth of their reach, and the
// last fades out.
float groundShadow(vec3 relative, vec3 n, vec3 sun)
{
    // (Before what faces away's let by: a room's lining does, its painted ribs don't.)
    // (Leaves aren't looked for in rooms: there are none.)
    if (!shadowFoliage && shadow.rooms.x > 0.5 && !sunReachesIn(relative, sun))
        return 0.0;
    float nl = max(dot(n, sun), 0.0);
    if (nl <= 0.0)
        return 1.0; // already facing away: no direct light for a shadow to take
    if (shadow.forward.w < 0.5)
        return 1.0;

    // (Inside the cab ridden in: what of the cab's in the way from its own map, fine enough to tell its thin roof from the open cab
    // under it and to edge the sun through its windows with their frames; the rest of the world from the cascades, read on the way to
    // the sun just past its box, where the cab's no longer in the way.)
    if (shadow.cabCentre.w > 0.5)
    {
        vec3 o = cabFrame(relative - shadow.cabCentre.xyz);
        if (all(lessThanEqual(abs(o), shadow.cabHalf.xyz)))
        {
            vec3 d = cabFrame(sun);
            vec3 safe = vec3(abs(d.x) < 1e-6 ? 1e-6 : d.x, abs(d.y) < 1e-6 ? 1e-6 : d.y, abs(d.z) < 1e-6 ? 1e-6 : d.z);
            vec3 far_ = max((-shadow.cabHalf.xyz - o) / safe, (shadow.cabHalf.xyz - o) / safe);
            vec3 past = relative + sun * (max(min(far_.x, min(far_.y, far_.z)), 0.0) + CabClear);
            return cabShadow(relative, n, nl) * cascadeShadow(past, sun, 1.0, dot(past, shadow.forward.xyz));
        }
    }

    return cascadeShadow(relative, n, nl, dot(relative, shadow.forward.xyz));
}

float cascadeShadow(vec3 relative, vec3 n, float nl, float depth)
{
    for (int c = 0; c < 4; c++)
    {
        float reach = shadow.splits[c];
        if (depth >= reach)
            continue;

        float lit = shadowInCascade(c, relative, n, nl);
        float edge = smoothstep(reach * 0.9, reach, depth);
        if (edge > 0.0)
            lit = mix(lit, c < 3 ? shadowInCascade(c + 1, relative, n, nl) * (c == 2 ? lastCascadeLit : 1.0) : 1.0, edge);
        return c == 3 ? lit * lastCascadeLit : lit;
    }

    return lastCascadeLit;
}

// How much of the sun gets past the land between it and a point, however far away that land is. Softly, since the map is coarse, the
// sun isn't a point, and the point itself may stand a little above or below the map's idea of the ground.
float horizonShadow(vec3 relative, vec3 sun)
{
    if (shadow.horizon.w < 0.5)
        return 1.0;

    vec2 uv = (relative.xz - shadow.horizon.xy) * shadow.horizon.z + 0.5;
    vec2 edges = min(uv, 1.0 - uv);
    float inside = smoothstep(0.0, 0.03, min(edges.x, edges.y));
    if (inside <= 0.0)
        return 1.0;

    float around = atan(sun.z, sun.x) / (3.14159265 / 4.0);
    around = around < 0.0 ? around + 8.0 : around;
    int low = int(around) % 8;
    int high = (low + 1) % 8;
    vec4 east = texture(horizonMap0, uv);
    vec4 west = texture(horizonMap1, uv);
    float a = low < 4 ? east[low] : west[low - 4];
    float b = high < 4 ? east[high] : west[high - 4];
    float rise = mix(a, b, fract(around));
    if (rise <= 0.0)
        return 1.0;

    return mix(1.0, smoothstep(rise - 0.006, rise + 0.014, sun.y), inside);
}

// How much of the light the clouds let through to a point (relative to the camera): their shadow map's, where it reaches.
float cloudShadow(vec3 relative)
{
    if (shadow.clouds.w < 0.5)
        return 1.0;
    vec2 uv = (relative.xz - shadow.clouds.xy) * shadow.clouds.z + 0.5;
    float edge = smoothstep(0.5, 0.42, max(abs(uv.x - 0.5), abs(uv.y - 0.5)));
    return mix(1.0, textureLod(cloudShadowMap, uv, 0.0).r, edge);
}

// How much of the sky a point sees past what's round it (ambient occlusion), 0 to 1: last frame's, found where the point was then (its
// own move given, for one that moves: a rail vehicle's), taken only where what was there was the point (as far from the eye as it would
// be), else none: what's just come into view has no occlusion of its own yet. Just off last frame's view, as what's come in at the
// screen's edge as the camera turned or moved is, it's what's at the edge there, less the further off.
float screenOcclusion(vec3 relative, vec3 ownMove)
{
    if (shadow.occlusion.x < 0.5)
        return 1.0;
    vec3 then = relative + shadow.occlusionMoved.xyz + ownMove;
    vec4 clip = shadow.occlusionViewProjection * vec4(then, 1.0);
    if (clip.w <= 0.0)
        return 1.0;
    vec2 uv = vec2(clip.x / clip.w * 0.5 + 0.5, 0.5 - clip.y / clip.w * 0.5);
    // (Eased off outside last frame's view, never within it: all of it to the screen's edge, and no hard line where that view ended,
    // which shows across bright ground, snow most of all, as the camera moves back or aside.)
    vec2 edge = clamp(uv, vec2(0.0), vec2(1.0));
    vec2 off = abs(uv - edge);
    float kept = (1.0 - smoothstep(0.0, 0.06, off.x)) * (1.0 - smoothstep(0.0, 0.06, off.y));
    if (kept <= 0.0)
        return 1.0;
    vec2 found = textureLod(occlusionMap, edge, 0.0).rg;
    float distance = length(then);
    // (Off it, what's at the edge is nearer or further than the point by about as much as the point's off.)
    float apart = 0.06 + 2.0 * max(off.x, off.y);
    if (abs(found.y - distance) <= distance * apart + 0.1)
        return mix(1.0, found.x, shadow.occlusion.y * kept);
    // (Just come out from behind something: what's beside it then, if that's as far off, rather than none, which flashes.)
    vec2 reach = 8.0 / vec2(textureSize(occlusionMap, 0));
    float sum = 0.0, count = 0.0;
    for (int k = 0; k < 4; k++)
    {
        vec2 beside = textureLod(occlusionMap, clamp(edge + vec2((k & 1) * 2 - 1, (k & 2) - 1) * reach, vec2(0.0), vec2(1.0)), 0.0).rg;
        if (abs(beside.y - distance) <= distance * apart + 0.1)
        {
            sum += beside.x;
            count += 1.0;
        }
    }
    return count > 0.0 ? mix(1.0, sum / count, shadow.occlusion.y * kept) : 1.0;
}

float screenOcclusion(vec3 relative)
{
    return screenOcclusion(relative, vec3(0.0));
}

// How much of the sun reaches a point, 0 to 1.
float sunShadow(vec3 relative, vec3 n, vec3 sun)
{
    return groundShadow(relative, n, sun) * horizonShadow(relative, sun) * cloudShadow(relative);
}

// How much of the sun one of the track's fine maps lets past, softened by a texel or so.
float trackRing(int ring, vec3 at)
{
    vec4 p = shadow.trackLight[ring] * vec4(at, 1.0);
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    vec2 step = vec2(1.0) / vec2(textureSize(trackShadowMap, 0).xy);
    float lit = 0.0;
    for (int k = 0; k < 8; k++)
    {
        float r = sqrt((float(k) + 0.5) / 8.0) * 1.5;
        float a = float(k) * 2.39996323;
        lit += texture(trackShadowMap, vec4(uv + vec2(cos(a), sin(a)) * r * step, float(ring), p.z));
    }
    return lit / 8.0;
}

// How much of the sun the rails, ties and plates let past to a point on the track, 0 to 1: they stand only centimetres tall, too little
// for the cascades, whose texels are as big. From the finest map the point's in, run on into the next over its last quarter, gone at the
// last's edge. Past the first there are only the rails in them, so what lies under the rails (bed: ballast, ties, stones) needs no more
// than a hair's lift off itself, where the texels would lift it past the rails' tops.
const float TrackBedLift = 0.015;
float trackShadow(vec3 relative, vec3 n, vec3 sun, bool bed)
{
    float nl = dot(n, sun);
    if (nl <= 0.0)
        return 1.0;
    float size = float(textureSize(trackShadowMap, 0).x);
    float lit = 1.0, left = 1.0;
    for (int ring = 0; ring < 3 && left > 0.0; ring++)
    {
        float texel = shadow.trackCentre[ring].w;
        float reach = texel * size * 0.5;
        float off = length(relative - shadow.trackCentre[ring].xyz);
        if (texel <= 0.0 || off >= reach)
            continue;
        float kept = left * (1.0 - smoothstep(0.75, 0.95, off / reach));
        if (kept > 0.0)
            lit -= kept * (1.0 - trackRing(ring, relative + n * (bed && ring > 0 ? TrackBedLift : texel * (1.0 + 2.0 * (1.0 - nl)))));
        left -= kept;
    }
    return lit;
}

// The same to the ground beside the track, which shows between a bed's stones at its toes and past a turnout's long ties: from the finest
// map only, gone where the ties' shadows are on the bed itself. Only by what's close over it, a long tie's end: past that (GroundShadowNear to
// GroundShadowFar, metres toward the sun) it's the ties and rails up on the bed, which the bed, not in the map, would keep off the ground.
const float GroundShadowNear = 0.9, GroundShadowFar = 1.4;
float trackGroundShadow(vec3 relative, vec3 n, vec3 sun)
{
    float texel = shadow.trackCentre[0].w;
    float reach = texel * float(textureSize(trackShadowMap, 0).x) * 0.5;
    float off = length(relative - shadow.trackCentre[0].xyz);
    float nl = dot(n, sun);
    if (texel <= 0.0 || off >= reach * 0.95 || nl <= 0.0)
        return 1.0;
    vec3 at = relative + n * texel * (1.0 + 2.0 * (1.0 - nl));
    float lit = trackRing(0, at);
    if (lit >= 1.0)
        return 1.0;
    float beyond = 0.5 * (trackRing(0, at + sun * GroundShadowNear) + trackRing(0, at + sun * GroundShadowFar));
    return mix(1.0 - max(beyond - lit, 0.0), 1.0, smoothstep(0.75, 0.95, off / reach));
}

// How much of the sun reaches a leaf, 0 to 1: as sunShadow, softened in the far cascades.
float foliageSunShadow(vec3 relative, vec3 n, vec3 sun)
{
    shadowFoliage = true;
    float lit = sunShadow(relative, n, sun);
    shadowFoliage = false;
    return lit;
}

// The same for a tree's leaves, or its impostor (CrownLit).
float crownSunShadow(vec3 relative, vec3 n, vec3 sun)
{
    lastCascadeLit = CrownLit;
    float lit = foliageSunShadow(relative, n, sun);
    lastCascadeLit = 1.0;
    return lit;
}
