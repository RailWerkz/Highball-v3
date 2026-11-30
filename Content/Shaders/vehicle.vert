#version 450

// Rail vehicles' parts (VehicleMeshes): each part's mesh about its own origin (a car's body, a truck, an axle, a coupler), turned and
// put where it is this frame. The models' push block (model.frag's), its last vector the part's turn: a unit quaternion.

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
    vec4 offset;         // the part's origin relative to the camera
    vec4 camera;         // camera position in world metres
    vec4 sun;
    vec4 turn;           // the part's turn (x, y, z, w)
} pc;

vec3 turned(vec4 q, vec3 v)
{
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

void main()
{
    vec3 relative = turned(pc.turn, inPosition) + pc.offset.xyz;
    vRelative = relative;
    vNormal = turned(pc.turn, inNormal);
    vUv = inUv;
    vMaterial = inMaterial;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
