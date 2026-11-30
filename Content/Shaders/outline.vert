#version 450

// An outline round what the pointer's over (a turnout's stand: SwitchMeshes.DrawOutline): its mesh swelled out along its normals, drawn
// with its front faces culled behind the mesh itself, so only a rim of it shows round its edges.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the mesh's origin relative to the camera; w: how far it's swelled (metres)
    vec4 camera;
    vec4 sun;
    vec4 colour;         // the outline's colour
} pc;

void main()
{
    vec3 relative = inPosition + normalize(inNormal) * pc.offset.w + pc.offset.xyz;
    vRelative = relative;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
