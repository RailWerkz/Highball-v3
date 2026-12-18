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

// How much of the sun reaches a point past what's on the ground. Cascades blend over the last tenth of their reach, and the
// last fades out.
float groundShadow(vec3 relative, vec3 n, vec3 sun)
{
    if (shadow.forward.w < 0.5)
        return 1.0;

    float nl = max(dot(n, sun), 0.0);
    if (nl <= 0.0)
        return 1.0; // already facing away: no direct light for a shadow to take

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
            lit = mix(lit, c < 3 ? shadowInCascade(c + 1, relative, n, nl) : 1.0, edge);
        return lit;
    }

    return 1.0;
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

// How much of the sun reaches a leaf, 0 to 1: as sunShadow, softened in the far cascades.
float foliageSunShadow(vec3 relative, vec3 n, vec3 sun)
{
    shadowFoliage = true;
    float lit = sunShadow(relative, n, sun);
    shadowFoliage = false;
    return lit;
}
