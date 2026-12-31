#version 450
#extension GL_GOOGLE_include_directive : require

// The loose stones round the ties near the camera (stones.glsl), shaded by track.frag as its Stone.

#include "stones.glsl"

layout(location = 0) in vec3 inPosition; // the stone's own shape, about 1 from its middle
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;       // x: which of its tie's it is
layout(location = 4) in vec4 inTopSeed;  // the tie (tie.vert)
layout(location = 5) in vec2 inDirection;
layout(location = 6) in vec2 inStretch;
layout(location = 8) in float inBed;     // its ballast's look (MaterialLibrary), 0 for its use's own; under 0: it lies on none

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;
layout(location = 4) out float vToe; // (how far across the track it is: track.frag's Stone)

layout(location = 9) in float inShape;   // which tie it is (TieInstance.Shape)

layout(location = 10) in float inAnchored; // (whether an oil mat covers it: TieInstance.Anchored)

layout(location = 11) in vec2 inShoulders; // where its ballast's shoulders are (TieInstance.Shoulders)

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset; // the tile's corner relative to the camera
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

const float StoneCode = 14.0;

void main()
{
    Stone s = stoneOf(int(inUv.x + 0.5), pc.offset.xyz, inTopSeed, inDirection, inStretch, inShape, inAnchored, inShoulders);
    float size = inBed < 0.0 ? 0.0 : s.size;
    vRelative = s.centre + s.turn * inPosition * size;
    vNormal = s.turn * inNormal;
    vec3 way = abs(inNormal);
    vUv = (way.y > way.x && way.y > way.z ? inPosition.xz : way.x > way.z ? inPosition.zy : inPosition.xy) * s.size;
    vMaterial = vec2(StoneCode + 32.0 * max(inBed, 0.0), s.number);
    vToe = s.across;
    gl_Position = size > 0.0 ? pc.viewProjection * vec4(vRelative, 1.0) : vec4(0.0, 0.0, -2.0, 1.0);
}
