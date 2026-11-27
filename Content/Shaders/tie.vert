#version 450

// The track's ties (TrackMeshes.DrawTies): one tie (with its plates, near) drawn for each TieInstance, turned to the way the track runs
// there; shaded by track.frag as the rest of the track is.

layout(location = 0) in vec3 inPosition; // the model's: across x, up y (its top at 0), along z
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;
layout(location = 4) in vec4 inTopSeed;  // the instance's: where its top's middle is, and the number that picks its variant
layout(location = 5) in vec2 inDirection; // the way the track runs (x east, z south)

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset; // the tile's corner relative to the camera
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

void main()
{
    // (Across, up and along, turned without mirroring, so its triangles keep their winding.)
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    vec3 across = vec3(inDirection.y, 0.0, -inDirection.x);
    vec3 relative = pc.offset.xyz + inTopSeed.xyz + across * inPosition.x + vec3(0.0, inPosition.y, 0.0) + along * inPosition.z;
    vRelative = relative;
    vNormal = across * inNormal.x + vec3(0.0, inNormal.y, 0.0) + along * inNormal.z;
    vUv = inUv;
    vMaterial = vec2(inMaterial.x, inTopSeed.w);
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
