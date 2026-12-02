#version 450

// A selected vehicle's part flat into the outline's mask (VehicleOutline): its mesh about its own origin, squashed upright as vehicle.vert
// has it, turned and put where it is this frame, unjittered (the outline lies over the finished picture).

layout(location = 0) in vec3 inPosition;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin, unjittered
    vec4 offset;         // the part's origin relative to the camera; w: how much of its height it keeps (1: all)
    vec4 turn;           // the part's turn (x, y, z, w)
} pc;

vec3 turned(vec4 q, vec3 v)
{
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

void main()
{
    vec3 model = inPosition * vec3(1.0, pc.offset.w, 1.0);
    gl_Position = pc.viewProjection * vec4(turned(pc.turn, model) + pc.offset.xyz, 1.0);
}
