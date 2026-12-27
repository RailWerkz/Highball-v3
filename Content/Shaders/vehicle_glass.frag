#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// Rail vehicles' glass (VehicleMeshes, vehicle.vert, drawn after the rest, over it): its colour (its map's times its material's) seen
// through as much as its material's alpha lets it, and the sky (smooth: glassSky) and sun mirrored off it, more at a glancing look (Fresnel), lit as the
// world is, in the haze. Written premultiplied (its colour times how much of it there is, and how much of what's behind shows: the
// blend's over), so what's behind it shows through. Its pixels marked as ones whose history can't be trusted (MotionVectors.Reactive):
// what's seen through it and in it doesn't move with it.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D normalMap;
layout(set = 0, binding = 2) uniform sampler2D aoRoughMetalMap;
layout(set = 4, binding = 1, r32f) uniform writeonly image2D reactiveOut;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 turn;
} pc;

// Glass's reflectance looking square on to it.
const float GlassF0 = 0.04;

// The sky and ground mirrored off it: the sky's light by the way the mirror looks, the ground's below the horizon, smooth (not the
// skybox's picture: glass is so sharp a mirror its low horizon smears into a dark band across a window and its cross's seams show).
vec3 glassSky(Surface s)
{
    float nv = max(dot(s.normal, s.view), 0.0);
    vec3 f0 = surfaceF0(s);
    vec2 brdf = environmentBrdf(s.roughness, nv);
    vec3 mirror = reflect(-s.view, s.normal);
    IndoorLit lit;
    float indoors = indoorLight(vRelative, s.normal, lit);
    vec3 seen = skyIrradiance(mirror) * (1.0 - clamp(sky.groundLit.w * 9000.0, 0.0, 1.0) * 0.5);
    vec3 round_ = skyIrradiance(s.normal);
    if (indoors > 0.0)
    {
        seen = mix(seen, indoorIrradiance(lit, mirror), indoors);
        round_ = mix(round_, indoorIrradiance(lit, s.normal), indoors);
    }
    vec3 specular = seen * (f0 * brdf.x + brdf.y) * s.specular;
    vec3 diffuse = round_ * s.albedo * (1.0 - (f0 * brdf.x + brdf.y));
    return (diffuse + specular) * s.occlusion;
}

void main()
{
    vec4 texel = texture(albedoMap, vUv);
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 n = normalize(vNormal);
    if (dot(n, view) > 0.0)
        n = -n;

    Surface s;
    s.albedo = texel.rgb;
    s.metallic = 0.0;
    s.roughness = 0.05;
    s.normal = n;
    s.view = -view;
    s.occlusion = 1.0;
    s.specular = 1.0;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, VehicleKind, s.normal);

    vec3 sun = pc.sun.xyz;
    float facing = clamp(dot(n, -view), 0.0, 1.0);
    float fresnel = GlassF0 + (1.0 - GlassF0) * pow(1.0 - facing, 5.0);
    float opacity = clamp(mix(texel.a, 1.0, fresnel), 0.0, 1.0);
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + glassSky(s) + shadeLocalLights(s, vRelative);
    outColor = vec4(applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative) * opacity, 1.0 - opacity);
    imageStore(reactiveOut, ivec2(gl_FragCoord.xy), vec4(1.0));
}
