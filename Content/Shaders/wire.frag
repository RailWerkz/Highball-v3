#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"

// The editor's wireframe: the edges of what's drawn (the terrain's, the track's), in one bright colour lit as a matte surface facing
// the sky, so it reads at any time of day; hazed with distance as the world is.

layout(location = 0) in vec3 vRelative;
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

void main()
{
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 sun = pc.sun.xyz;

    Surface s;
    s.albedo = vec3(0.1, 0.8, 1.0);
    s.metallic = 0.0;
    s.roughness = 1.0;
    s.normal = vec3(0.0, 1.0, 0.0);
    s.view = -view;
    s.occlusion = 1.0;
    s.specular = 0.0;
    vec3 color = shadeLight(s, normalize(vec3(sun.x, max(sun.y, 0.3), sun.z)), SunColor) + shadeSky(s, sun) + vec3(0.02, 0.15, 0.2);
    outColor = vec4(applyFog(color, view, dist, pc.camera.y, sun), 1.0);
}
