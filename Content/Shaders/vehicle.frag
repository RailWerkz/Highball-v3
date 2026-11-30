#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "normal_maps.glsl"

// Rail vehicles' parts (VehicleMeshes, vehicle.vert): each material's maps (set 0: its colour, its normal map, its occlusion, roughness
// and metalness), its holes (alpha under a half) left out, lit as the world is (the sun, shadowed, the sky and the lamps), both sides
// of a face alike, in the haze. Its normal map's green is up its texture (GL), and a glTF model's texture runs down its image, so it's
// laid on with its green turned over.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D normalMap;
layout(set = 0, binding = 2) uniform sampler2D aoRoughMetalMap;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 turn;
} pc;

void main()
{
    // (The maps read before anything's discarded, so their mips are taken in uniform control flow.)
    vec4 texel = texture(albedoMap, vUv);
    vec3 bump = texture(normalMap, vUv).xyz * 2.0 - 1.0;
    vec3 arm = texture(aoRoughMetalMap, vUv).rgb;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (Lit on the side seen: the normal turned toward the eye, whichever way the face's corners wind.)
    vec3 mesh = normalize(vNormal);
    if (dot(mesh, view) > 0.0)
        mesh = -mesh;
    vec3 n = normalize(cotangentFrame(mesh, vRelative, vUv) * vec3(bump.x, -bump.y, bump.z));
    if (texel.a < 0.5)
        discard;

    Surface s;
    s.albedo = texel.rgb;
    s.metallic = arm.b;
    s.roughness = arm.g;
    s.normal = n;
    s.view = -view;
    s.occlusion = arm.r;
    s.specular = 1.0;

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun)) * mix(1.0, arm.r, 0.5) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyFog(color, view, dist, pc.camera.y, sun), 1.0);
}
