#version 450
// The far woods (canopy.frag): the ground's own patches (terrain.vert's) drawn again, raised where the land cover (or what's painted
// over it) is woods to about where the tops of its trees are, so a forest past where its trees are drawn still stands up off the ground
// and shows against the sky along a ridge.

#include "cover.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the patch's origin relative to the camera
    vec4 camera;         // xyz: camera position in world metres; w: where the far woods begin (Vegetation.WoodsFrom)
    vec4 sun;            // xyz: towards the sun; w: a number that changes every frame
    vec4 texOrigin;
} pc;

// How high the woods stand at their thickest (metres: about where a grown tree's crown is thickest), and a little off the ground
// wherever they're drawn at all, so the two never fight over the same depth.
const float CanopyHeight = 13.0;
const float Lift = 1.0;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    vec2 world = pc.camera.xz + relative.xz;
    vec4 cover, materials;
    groundAt(world, cover, materials);
    relative.y += Lift + CanopyHeight * smoothstep(0.1, 0.5, canopyAt(world, cover.a));
    vRelative = relative;
    vNormal = inNormal;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
