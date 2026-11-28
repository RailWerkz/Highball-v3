#version 450

// The wires between poles (ObjectMeshes.HangWires): each a ribbon along its middle, turned to face the eye and as wide as the wire, or a
// pixel or so where that's thinner (so a wire far off stays a line, not a broken dotted one); shaded by track.frag as the poles are.

layout(location = 0) in vec3 inPosition; // the wire's middle here
layout(location = 1) in vec3 inNormal;   // the way it runs here
layout(location = 2) in vec2 inUv;       // x: its radius; y: which edge of the ribbon (-1 or 1)
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the tile's corner relative to the camera
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

// About a pixel, as an angle (a 60 degree view across some 1,100 pixels).
const float PixelAngle = 0.0009;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    vec3 toEye = -relative;
    float distance = max(length(toEye), 1e-3);
    vec3 run = normalize(inNormal);
    vec3 side = cross(run, toEye / distance);
    float sideLength = length(side);
    side = sideLength > 1e-4 ? side / sideLength : vec3(0.0, 1.0, 0.0);
    relative += side * (max(inUv.x, distance * PixelAngle) * inUv.y);

    // (Facing the eye, round the wire, and a little up, to catch the sky as a wire's round top does.)
    vec3 facing = normalize(cross(side, run));
    if (dot(facing, toEye) < 0.0)
        facing = -facing;
    vRelative = relative;
    vNormal = normalize(facing + vec3(0.0, 0.5, 0.0));
    vUv = vec2(0.0);
    vMaterial = inMaterial;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
