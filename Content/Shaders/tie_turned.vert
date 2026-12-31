#version 450
#extension GL_GOOGLE_include_directive : require
#include "ties.glsl"
#include "turned.glsl"

// A moving bridge's ties, plates and spikes (BridgeTrack): as tie.vert, each lying along its part and made as deep as it's to be (inDeep), the
// part about where it's hung and turned there; shaded by track.frag.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;
layout(location = 4) in vec4 inTopSeed;
layout(location = 5) in vec2 inDirection;
layout(location = 6) in vec2 inStretch;
layout(location = 8) in float inDeep;     // how many times as deep as the route's a tie is (TieInstance.Bed)
layout(location = 9) in float inShape;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;
layout(location = 4) out float vToe;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset; // where the part's hung, from the camera; w how far from it the fastenings are drawn in full
    vec4 camera;
    vec4 sun;
    vec4 turn;   // x, y and z of its turn
} pc;

void main()
{
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    vec3 across = vec3(inDirection.y, 0.0, -inDirection.x);
    int code = int(inMaterial.x + 0.5);
    int piece = code == 2 ? pieceOf(inMaterial.x) : 0;
    vec3 top = pc.offset.xyz + turnedBy(pc.turn.xyz, inTopSeed.xyz);
    vec3 at = code == 1 ? tieLies(inPosition, inShape, inTopSeed.w) * vec3(1.0, inDeep, 1.0) : pieceLies(inPosition, piece, inShape, inTopSeed.w, 0.0, length(top), pc.offset.w);
    vec3 relative = top + turnedBy(pc.turn.xyz, across * (at.x * inStretch.x) + vec3(0.0, at.y, 0.0) + along * at.z);
    vRelative = relative;
    vNormal = turnedBy(pc.turn.xyz, across * inNormal.x + vec3(0.0, inNormal.y, 0.0) + along * inNormal.z);
    vUv = abs(inNormal.x) < 0.5 ? vec2(inUv.x * inStretch.x, inUv.y) : inUv;
    vMaterial = vec2(inMaterial.x, inMaterial.y > 0.0 ? inMaterial.y : inTopSeed.w);
    vToe = code == 1 ? inShape : code == 2 ? float(piece % SimplePieces) : 1.0;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
