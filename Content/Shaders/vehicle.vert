#version 450

// Rail vehicles' parts (VehicleMeshes): each part's mesh about its own origin (a car's body, a truck, an axle, a coupler), squashed
// upright about it (a truck's springs, pressed by the car's weight), turned and put where it is this frame. The models' push block
// (model.frag's), its last vector the part's turn: a unit quaternion.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) out vec2 vMaterial;     // x: how much of the sky's light is kept off it by what's round it (worked out when it's built: a cab's inside)
layout(location = 4) out vec3 vModel; // where on its model (a lamp's lens glows by which end it's at: vehicle.frag)
layout(location = 5) out vec3 vBack;  // where this point was last frame, from where it is now (MotionVectors)

// (Placed exactly alike in the depth pass and the colour pass, which draws only where the depth pass left it: vehicle_depth.frag.)
invariant gl_Position;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the part's origin relative to the camera; w: how much of its height it keeps (1: all)
    vec4 camera;         // camera position in world metres
    vec4 sun;
    vec4 turn;           // the part's turn (x, y, z, w)
    vec4 moved;          // where the part's origin was last frame, from where it is now
    vec4 before;         // how the part was turned last frame
} pc;

vec3 turned(vec4 q, vec3 v)
{
    return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
}

void main()
{
    vec3 model = inPosition * vec3(1.0, pc.offset.w, 1.0);
    vec3 relative = turned(pc.turn, model) + pc.offset.xyz;
    vBack = pc.moved.xyz + turned(pc.before, model) - turned(pc.turn, model);
    vRelative = relative;
    vNormal = turned(pc.turn, normalize(inNormal * vec3(1.0, 1.0 / pc.offset.w, 1.0)));
    vUv = inUv;
    vMaterial = inMaterial;
    vModel = inPosition;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
