#version 450
#extension GL_GOOGLE_include_directive : require
#include "ties.glsl"

// The ties, timbers and plates near the camera drawn into the track's own fine shadow map (SunShadows.RenderTrack): each copy where
// tie.vert puts it.

layout(location = 0) in vec3 inPosition;
layout(location = 3) in vec2 inMaterial;
layout(location = 4) in vec4 inTopSeed;
layout(location = 5) in vec2 inDirection;
layout(location = 6) in vec2 inStretch;
layout(location = 9) in float inShape;
layout(location = 10) in float inAnchored;

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the tile's corner relative to the camera
} pc;

void main()
{
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    float rollSin = inStretch.y, rollCos = sqrt(max(1.0 - rollSin * rollSin, 0.0));
    vec3 flatAcross = vec3(inDirection.y, 0.0, -inDirection.x);
    vec3 across = flatAcross * rollCos - vec3(0.0, rollSin, 0.0);
    vec3 up = vec3(0.0, rollCos, 0.0) + flatAcross * rollSin;
    int code = int(inMaterial.x + 0.5);
    vec3 at = code == 1 ? tieLies(inPosition, inShape, inTopSeed.w)
        : pieceLies(inPosition, code == 2 ? pieceOf(inMaterial.x) : 0, inShape, inTopSeed.w, inAnchored, 0.0, 1.0);
    vec3 relative = pc.offset.xyz + inTopSeed.xyz + across * (at.x * inStretch.x) + up * at.y + along * at.z;
    gl_Position = pc.light * vec4(relative, 1.0);
}
