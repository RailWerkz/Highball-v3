#version 450

// The chain link fences (FenceLine.Build): their round pipes as they are; and over the world, each pipe as a ribbon turned to face the
// eye (a little wider than it is, for its soft edges: fence.frag), a strand of barbed wire the same, and the mesh's sheets as they are.

layout(location = 0) in vec3 inPosition; // a ribbon's: its pipe's middle here
layout(location = 1) in vec3 inNormal;   // a ribbon's: the way its pipe runs
layout(location = 2) in vec2 inUv;       // a sheet's: along it and up it (metres); a ribbon's y: which edge (-1 or 1); barbed wire's x: along it
layout(location = 3) in vec2 inMaterial; // what it's of (fence.glsl's Sheet, Ribbon, Round and Barbed), and its pipe's radius (how far its barbs reach)

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv; // a ribbon's y: how far across from its pipe's middle (metres)
layout(location = 3) flat out vec2 vMaterial;

#include "fence.glsl"

void main()
{
    vec3 relative = turned(inPosition) + pc.offset.xyz;
    vec3 normal = turned(inNormal);
    int what = int(inMaterial.x + 0.5);
    vUv = inUv;
    if (what == Ribbon || what == Barbed)
    {
        float dist = max(length(relative), 1e-3);
        vec3 side = cross(normal, -relative / dist);
        float sideLength = length(side);
        side = sideLength > 1e-4 ? side / sideLength : vec3(0.0, 1.0, 0.0);
        vUv.y = inUv.y * (inMaterial.y + dist * pc.camera.w);
        relative += side * vUv.y;
    }

    vRelative = relative;
    vNormal = normal;
    vMaterial = inMaterial;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
