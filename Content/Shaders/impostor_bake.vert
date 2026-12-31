#version 450
// A tree drawn into one frame of its impostor (ImpostorBaker, impostor.glsl): seen straight along the frame's direction, framed on
// the cylinder round it as far as it reaches each way (impostor.glsl's frameScale), nearer greater (reverse-Z, as the world is drawn).

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;

layout(location = 0) out vec3 vNormal;
layout(location = 1) out vec2 vUv;
layout(location = 2) out float vDepth;

layout(push_constant) uniform Push
{
    vec4 right;  // w: how far the cylinder reaches across the frame
    vec4 up;     // w: up it
    vec4 view;   // xyz: towards the viewer; w: how far the cylinder reaches along it
    vec4 centre; // xyz: the cylinder's centre; w: 0 colour, 1 normal and depth
    vec4 cut;    // x: 1 cut out, 0 solid; y: 1 its cut-out a map of its own (binding 1), 0 its colour map's alpha; z: how much its cut-out's raised a mip (plant_maps.glsl's holdCoverage)
} pc;

void main()
{
    vec3 p = inPosition - pc.centre.xyz;
    float depth = dot(p, pc.view.xyz) / pc.view.w;
    vNormal = inNormal;
    vUv = inUv;
    vDepth = depth;
    gl_Position = vec4(dot(p, pc.right.xyz) / pc.right.w, dot(p, pc.up.xyz) / pc.up.w, 0.5 + 0.5 * depth, 1.0);
}
