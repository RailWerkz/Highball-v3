#version 450
#include "vehicle_number.glsl"

// Rail vehicles' depth (VehicleMeshes, vehicle.vert), drawn before their colour: their holes (alpha under a half) left out, as
// vehicle.frag leaves them, and a number face's all but its digits (vehicle_number.glsl). The colour pass then draws only what's
// nearest, so only the surface seen writes where it was last frame (MotionVectors), never a part behind it drawn after.

layout(location = 2) in vec2 vUv;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 turn;
    vec4 moved;
    vec4 before;
    vec4 number; // xy: its road number's digits' count and the digits (a number face's; none, nought); w: a gauge's digit's glyph plus one
} pc;

void main()
{
    vec2 strip, dx, dy;
    bool digit = numberUv(vUv, pc.number, strip, dx, dy);
    if (glyphAlpha(textureGrad(albedoMap, strip, dx, dy).a, pc.number, vec2(textureSize(albedoMap, 0)), dx, dy) < 0.5 || !digit)
        discard;
}
