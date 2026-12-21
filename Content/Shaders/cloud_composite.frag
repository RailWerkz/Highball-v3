#version 450
#include "atmosphere.glsl"
#include "shadows.glsl"

// The clouds laid over the world (Clouds.cs), after it's drawn: their settled picture, scaled up to the screen, where they start nearer
// than the world's surface (a mountain or a tree in front of them hides them).
// Premultiplied: the world's kept by how much shows through the cloud, the cloud's light added over it.

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D cloudColor;
layout(set = 0, binding = 1) uniform sampler2D cloudDistance;
layout(set = 0, binding = 2) uniform sampler2D sceneDepth;

layout(push_constant) uniform Push
{
    vec4 right;   // xyz: the camera's right times the half view's tangent across
    vec4 up;      // xyz: its up times the half view's tangent up
    vec4 forward; // xyz: the way it looks; w: the near plane
    vec4 camera;  // y: its height (for the haze)
    vec4 sun;     // xyz: towards what lights the world
} pc;

// How much one of the clouds' pixels is taken for a screen pixel by how far apart what each stops at is (depth-aware: a cloud pixel
// marched up to a tree's leaf, its cloud cut short there, isn't spread over the sky beside it, or the sky's over the leaf).
const float DepthTrust = 6.0;

// The clouds' picture at a screen pixel (its uv, its depth): its four nearest pixels as bilinear filtering weighs them, each weighed
// again by how near what it was marched up to (the depth at its own centre, as clouds_march.comp read it) is to this pixel's; where
// none is near enough to trust, filtered as they are.
void upscale(vec2 uv, float depth, out vec4 colour, out float start)
{
    vec2 lowSize = vec2(textureSize(cloudColor, 0));
    ivec2 last = ivec2(lowSize) - 1;
    vec2 at = uv * lowSize - 0.5;
    ivec2 corner = ivec2(floor(at));
    vec2 f = at - vec2(corner);
    float here = depth > 0.0 ? log(depth) : -40.0;
    colour = vec4(0.0);
    start = 0.0;
    float total = 0.0;
    for (int k = 0; k < 4; k++)
    {
        ivec2 o = ivec2(k & 1, k >> 1);
        ivec2 texel = clamp(corner + o, ivec2(0), last);
        float d = textureLod(sceneDepth, (vec2(texel) + 0.5) / lowSize, 0.0).r;
        float there = d > 0.0 ? log(d) : -40.0;
        float w = (o.x == 1 ? f.x : 1.0 - f.x) * (o.y == 1 ? f.y : 1.0 - f.y) * exp(-DepthTrust * abs(there - here));
        colour += texelFetch(cloudColor, texel, 0) * w;
        start += texelFetch(cloudDistance, texel, 0).r * w;
        total += w;
    }

    if (total > 1e-4)
    {
        colour /= total;
        start /= total;
    }
    else
    {
        colour = texture(cloudColor, uv);
        start = texture(cloudDistance, uv).r;
    }
}

void main()
{
    // (The pixel's place from its own coordinates, top left first, as the clouds' pictures and the depth are: drawn with the world's
    // flipped viewport, the triangle's own uv runs bottom up.)
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(sceneDepth, 0));
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    vec3 dir = normalize(pc.forward.xyz + pc.right.xyz * ndc.x + pc.up.xyz * ndc.y);
    float depth = texture(sceneDepth, uv).r;
    float surface = depth > 0.0 ? pc.forward.w / depth / max(dot(dir, pc.forward.xyz), 1e-4) : 1e9;
    vec4 c;
    float start;
    upscale(uv, depth, c, start);
    if (c.a > 0.999 || surface < start)
        discard;

    // (Hazed already as they were marched, with distance. The light in the air nearer than them (Atmospherics: a headlight's beam in
    // the mist, sun shafts) was laid on the world under them, which they'd cover as much as they cover it: it's in front of them, so
    // they're dimmed by the air and its light's put back over them, as applyAir would have had it.)
    if (shadow.air.w > 0.5)
    {
        float along = min(start, 1e6) * dot(dir, shadow.forward.xyz);
        float t = log(max(along, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
        vec4 air = textureLod(airVolume, vec3(uv, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0);
        c.rgb = c.rgb * air.a + air.rgb * (1.0 - c.a);
    }

    outColor = c;
}
