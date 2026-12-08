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

// How lit a point is in a shadow layer, 0 to 1: four filtered taps (each the hardware's own 2 x 2 compare) three quarters of a
// texel off each way, for an edge a couple of texels soft at under half the cost of a 3 x 3 grid. lift: how far off the
// surface along its normal it's looked up, so a surface doesn't shadow itself.
float shadowInLayer(int layer, mat4 cascade, vec3 relative, vec3 n, float lift)
{
    vec4 p = cascade * vec4(relative + n * lift, 1.0);
    // The world's viewport is flipped so +y is up, and these were drawn the same way.
    vec2 uv = vec2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);

    vec2 step = vec2(1.0) / vec2(textureSize(shadowMap, 0).xy);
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
    float lit = shadowInLayer(cascade, shadow.cascades[cascade], relative, n, lift);
    if (shadow.moving[cascade] > 0.5)
        lit = min(lit, shadowInLayer(cascade + 4, shadow.cascades[cascade], relative, n, lift));
    return lit;
}

float cascadeShadow(vec3 relative, vec3 n, float nl, float depth);

// How much of the sun reaches a point past what's on the ground. Cascades blend over the last tenth of their reach, and the
// last fades out.
float groundShadow(vec3 relative, vec3 n, vec3 sun)
{
    if (shadow.forward.w < 0.5)
        return 1.0;

    float nl = max(dot(n, sun), 0.0);
    if (nl <= 0.0)
        return 1.0; // already facing away: no direct light for a shadow to take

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
// be), else none: what's just come into view has no occlusion of its own yet.
float screenOcclusion(vec3 relative, vec3 ownMove)
{
    if (shadow.occlusion.x < 0.5)
        return 1.0;
    vec3 then = relative + shadow.occlusionMoved.xyz + ownMove;
    vec4 clip = shadow.occlusionViewProjection * vec4(then, 1.0);
    if (clip.w <= 0.0)
        return 1.0;
    vec2 uv = vec2(clip.x / clip.w * 0.5 + 0.5, 0.5 - clip.y / clip.w * 0.5);
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))))
        return 1.0;
    vec2 found = textureLod(occlusionMap, uv, 0.0).rg;
    float distance = length(then);
    // (Eased off towards the edge of last frame's view: off it there's none, and with the camera moving back or aside its edge comes
    // into this frame's, a hard-cornered rectangle across bright ground, snow most of all, where it stopped.)
    vec2 edge = min(uv, 1.0 - uv);
    float kept = smoothstep(0.0, 0.06, edge.x) * smoothstep(0.0, 0.06, edge.y);
    return abs(found.y - distance) <= distance * 0.06 + 0.1 ? mix(1.0, found.x, shadow.occlusion.y * kept) : 1.0;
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
