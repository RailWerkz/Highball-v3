#version 450
// Lakes and rivers (Water): each tile's water as flat quads at its levels (the tile's corner its origin), and the skirt fading out
// round them, drawn from the camera.

layout(location = 0) in vec4 inPosition; // xyz: where; w: how far in from the skirt's outer edge (0 out to 1 in the water)

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;  // the tile's corner, from the camera (xyz)
    vec4 camera;  // the camera's place in the world (xyz); w: seconds, wrapped
    vec4 sun;     // the sun's direction (xyz); w: the camera's near distance
    vec4 look;    // xz: the wind (m/s); y: how many waves (Water quality); w: how frozen (0 open to 1 ice)
} pc;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out float vEdge;

void main()
{
    vRelative = inPosition.xyz + pc.offset.xyz;
    vEdge = inPosition.w;
    gl_Position = pc.viewProjection * vec4(vRelative, 1.0);
}
