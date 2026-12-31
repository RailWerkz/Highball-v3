#version 450
#extension GL_GOOGLE_include_directive : require

// The loose stones drawn into the track's own fine shadow map (SunShadows.RenderTrack), where stone.vert puts them.

#include "stones.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 2) in vec2 inUv;
layout(location = 4) in vec4 inTopSeed;
layout(location = 5) in vec2 inDirection;
layout(location = 6) in vec2 inStretch;
layout(location = 8) in float inBed;

layout(location = 9) in float inShape;   // which tie it is (TieInstance.Shape)

layout(location = 10) in float inAnchored; // (whether an oil mat covers it: TieInstance.Anchored)

layout(location = 11) in vec2 inShoulders; // where its ballast's shoulders are (TieInstance.Shoulders)

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the tile's corner relative to the camera
} pc;

void main()
{
    Stone s = stoneOf(int(inUv.x + 0.5), pc.offset.xyz, inTopSeed, inDirection, inStretch, inShape, inAnchored, inShoulders);
    gl_Position = s.size > 0.0 && inBed >= 0.0 ? pc.light * vec4(s.centre + s.turn * inPosition * s.size, 1.0) : vec4(0.0, 0.0, -2.0, 1.0);
}
