#version 450

// The model viewer (ModelView): a model's parts, about the origin, seen from the camera.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) flat out vec2 vMaterial;
layout(location = 3) out vec2 vUv;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 camera;         // where the camera is, in the model's metres
    vec4 sun;            // the way to the sun
} pc;

void main()
{
    vec3 relative = inPosition - pc.camera.xyz;
    vRelative = relative;
    vNormal = inNormal;
    vMaterial = inMaterial;
    vUv = inUv;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
