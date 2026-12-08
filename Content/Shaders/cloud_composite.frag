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

void main()
{
    // (The pixel's place from its own coordinates, top left first, as the clouds' pictures and the depth are: drawn with the world's
    // flipped viewport, the triangle's own uv runs bottom up.)
    vec2 uv = gl_FragCoord.xy / vec2(textureSize(sceneDepth, 0));
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    vec3 dir = normalize(pc.forward.xyz + pc.right.xyz * ndc.x + pc.up.xyz * ndc.y);
    vec4 c = texture(cloudColor, uv);
    float start = texture(cloudDistance, uv).r;
    float depth = texture(sceneDepth, uv).r;
    float surface = depth > 0.0 ? pc.forward.w / depth / max(dot(dir, pc.forward.xyz), 1e-4) : 1e9;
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
