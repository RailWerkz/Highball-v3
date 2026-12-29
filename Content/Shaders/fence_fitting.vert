#version 450

// The chain link fences' small parts (FenceFittings), copies of one mesh each turned the way it goes: lit by fence_pipe.frag.

layout(location = 0) in vec3 inPosition; // x the way it's turned to, y up, z to the mesh
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial; // what it's of (fence.glsl's Round or Tie); the radius of the pipe it's on, or of the tie's wire
layout(location = 4) in vec4 inAtSide;   // where it is, from its tile's corner; w: the side the mesh is on
layout(location = 5) in vec4 inWayTall;  // the way it's turned to; w: how tall it is

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;

#include "fence.glsl"

void main()
{
    vec3 at = turned(inAtSide.xyz) + pc.offset.xyz;
    vec3 way = turned(inWayTall.xyz);
    vec3 left = normalize(cross(vec3(0.0, 1.0, 0.0), way));
    mat3 turn = mat3(way, cross(way, left), left * inAtSide.w);
    vec3 position = inPosition * vec3(1.0, inWayTall.w, 1.0);
    vMaterial = inMaterial;
    if (int(inMaterial.x + 0.5) == Tie)
    {
        // (A tie thins to nothing as its wire gets thinner than a pixel, so it never breaks up into dashes.)
        float pixels = pipePixels(inMaterial.y, length(at));
        position -= inNormal * inMaterial.y * (1.0 - smoothstep(0.9, 1.6, pixels));
    }

    vec3 relative = turn * position + at;
    vRelative = relative;
    vNormal = turn * inNormal;
    vUv = inUv;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
