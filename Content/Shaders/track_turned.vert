#version 450
#extension GL_GOOGLE_include_directive : require
#include "turned.glsl"

// A moving bridge's rails (BridgeTrack): as track.vert, each part's about where it's hung and turned there; shaded by track.frag.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;
layout(location = 4) out float vToe;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // where the part's hung, from the camera
    vec4 camera;
    vec4 sun;
    vec4 turn;           // x, y and z of its turn (where the ballast's texture is laid from, which nothing here reads)
} pc;

void main()
{
    vec3 relative = turnedBy(pc.turn.xyz, inPosition) + pc.offset.xyz;
    vRelative = relative;
    vNormal = turnedBy(pc.turn.xyz, inNormal);
    vUv = inUv;
    vMaterial = inMaterial;
    vToe = clamp(fract(inMaterial.x) / 0.45, 0.0, 1.0);
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
