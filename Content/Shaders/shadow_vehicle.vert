#version 450

// Rail vehicles' parts into the sun's shadows (VehicleMeshes): as vehicle.vert puts them.

layout(location = 0) in vec3 inPosition;

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the part's origin relative to the camera
    vec4 turn;   // the part's turn (x, y, z, w)
} pc;

void main()
{
    vec3 p = inPosition + 2.0 * cross(pc.turn.xyz, cross(pc.turn.xyz, inPosition) + pc.turn.w * inPosition);
    gl_Position = pc.light * vec4(p + pc.offset.xyz, 1.0);
}
