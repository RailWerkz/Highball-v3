#version 450

// The wires between poles (ObjectMeshes.HangWires): each a ribbon along its middle, turned to face the eye and as wide as the wire, or a
// pixel where that's thinner (so a wire far off stays a line, not a broken dotted one), and then faded to what of that pixel the wire
// really covers (track.frag blends it over what's behind), so far off it's a faint line and a pole line's wires don't run together
// into a black band; shaded by track.frag (its Cable), its normal leaning out to each edge as a round cable's does, so it's lit round.

layout(location = 0) in vec3 inPosition; // the wire's middle here
layout(location = 1) in vec3 inNormal;   // the way it runs here
layout(location = 2) in vec2 inUv;       // x: how far along the wire (metres); y: which edge of the ribbon (-1 or 1)
layout(location = 3) in vec2 inMaterial; // track.frag's Cable, and the wire's radius

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial; // x: track.frag's Cable; y: what of its width the wire covers
layout(location = 4) out float vToe; // (track.frag's: a ground bed's only)

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the tile's corner relative to the camera
    vec4 camera;         // w: a pixel, as an angle (WorldRenderer: from the view's height and the world's pixels up it)
    vec4 sun;
    vec4 texOrigin;
} pc;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    vec3 toEye = -relative;
    float distance = max(length(toEye), 1e-3);
    vec3 run = normalize(inNormal);
    vec3 side = cross(run, toEye / distance);
    float sideLength = length(side);
    side = sideLength > 1e-4 ? side / sideLength : vec3(0.0, 1.0, 0.0);
    float radius = inMaterial.y, pixel = distance * pc.camera.w * 0.5;
    float halfWidth = max(radius, pixel);
    relative += side * (halfWidth * inUv.y);

    // (Facing the eye at its middle, leaning out to each edge (round it), and a little up, to catch the sky as a round top does.)
    vec3 facing = normalize(cross(side, run));
    if (dot(facing, toEye) < 0.0)
        facing = -facing;
    vRelative = relative;
    vNormal = normalize(facing * 0.6 + side * inUv.y + vec3(0.0, 0.1, 0.0));
    vUv = inUv;
    vMaterial = vec2(inMaterial.x, radius / halfWidth);
    vToe = 1.0;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
