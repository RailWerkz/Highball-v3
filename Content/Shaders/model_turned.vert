#version 450

// A bridge's moving parts (MovingBridgeMeshes): as track.vert, each about where it's hung and turned there; shaded by model.frag.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // where the part's hung, from the camera
    vec4 camera;
    vec4 sun;
    vec4 turn;           // x, y and z of its turn (a unit quaternion, its w never below zero); w unused
} pc;

vec3 turned(vec3 v)
{
    float w = sqrt(max(1.0 - dot(pc.turn.xyz, pc.turn.xyz), 0.0));
    return v + 2.0 * cross(pc.turn.xyz, cross(pc.turn.xyz, v) + w * v);
}

void main()
{
    vec3 relative = turned(inPosition) + pc.offset.xyz;
    vRelative = relative;
    vNormal = turned(inNormal);
    vUv = inUv;
    vMaterial = inMaterial;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
