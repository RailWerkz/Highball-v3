#version 450

// Rail vehicles' parts into the sun's shadows (VehicleMeshes): as vehicle.vert puts them.

layout(location = 0) in vec3 inPosition;

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the part's origin relative to the camera; w: how much of its height it keeps (1: all)
    vec4 turn;   // the part's turn (x, y, z, w)
} pc;

void main()
{
    vec3 q = inPosition * vec3(1.0, pc.offset.w, 1.0);
    vec3 p = q + 2.0 * cross(pc.turn.xyz, cross(pc.turn.xyz, q) + pc.turn.w * q);
    gl_Position = pc.light * vec4(p + pc.offset.xyz, 1.0);
}
