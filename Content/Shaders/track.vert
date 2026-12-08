#version 450

// The track (TrackMesh): ballast, ties, plates and rails, a tile at a time; and the models built whole (model.frag). (Deep snow buries
// it under a surface of its own: snow_surface.)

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
    vec4 offset;         // the tile's corner relative to the camera
    vec4 camera;         // camera position in world metres
    vec4 sun;
    vec4 texOrigin;
} pc;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    vRelative = relative;
    vNormal = inNormal;
    vUv = inUv;
    vMaterial = inMaterial;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
