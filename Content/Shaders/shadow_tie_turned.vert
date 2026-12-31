#version 450
#extension GL_GOOGLE_include_directive : require
#include "ties.glsl"

// A moving bridge's ties and plates near the camera drawn into the track's own fine shadow map (SunShadows.RenderTrack): each copy where
// tie_turned.vert puts it.

layout(location = 0) in vec3 inPosition;
layout(location = 3) in vec2 inMaterial;
layout(location = 4) in vec4 inTopSeed;
layout(location = 5) in vec2 inDirection;
layout(location = 6) in vec2 inStretch;
layout(location = 8) in float inDeep;
layout(location = 9) in float inShape;

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // where the part's hung, from the camera
    vec4 turn;   // its turn (x, y, z, w)
} pc;

void main()
{
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    vec3 across = vec3(inDirection.y, 0.0, -inDirection.x);
    int code = int(inMaterial.x + 0.5);
    vec3 at = code == 1 ? tieLies(inPosition, inShape, inTopSeed.w) * vec3(1.0, inDeep, 1.0)
        : pieceLies(inPosition, code == 2 ? pieceOf(inMaterial.x) : 0, inShape, inTopSeed.w, 0.0, 0.0, 1.0);
    vec3 p = inTopSeed.xyz + across * (at.x * inStretch.x) + vec3(0.0, at.y, 0.0) + along * at.z;
    p += 2.0 * cross(pc.turn.xyz, cross(pc.turn.xyz, p) + pc.turn.w * p);
    gl_Position = pc.light * vec4(p + pc.offset.xyz, 1.0);
}
