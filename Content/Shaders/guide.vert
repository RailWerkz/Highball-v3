#version 450

// The track guides (TrackGuides): OpenStreetMap's track draped on the ground.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inPattern; // along (metres), across (-1 to 1), look

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vPattern;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the tile's origin relative to the camera
    vec4 camera;         // camera position in world metres
    vec4 sun;
} pc;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    // Lifted off the ground, further the further off it is: there the ground's drawn coarser than the points it's draped on.
    relative.y += 0.12 + length(relative) * 0.0015;
    vRelative = relative;
    vPattern = inPattern;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
