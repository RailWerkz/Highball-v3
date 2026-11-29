#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"

// The track guides, as the Tiles window's Track legend draws each kind (EditorScreen.TrackSample): main and branch lines dark (near
// black, grey) with white dashes down the middle; service track a lighter grey, thinner; disused a faint dash. The road guides: asphalt
// grey with white edges, a dashed yellow middle on all but local streets and service roads (lighter, plain). Painted on the ground, lit
// as it is.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vPattern; // along (metres), across (-1 to 1), look: 0 main, 1 branch, 2 service, 3 disused; roads 4 highway,
                                       // 5 major, 6 collector, 7 local, 8 service
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
} pc;

const float Dash = 6.0; // metres of white, and of dark, down a main or branch line
const float DisusedDash = 6.0;

// sRGB to linear, the exact curve (tonemap.frag's toSrgb, the other way).
vec3 linear(vec3 srgb)
{
    return mix(srgb / 12.92, pow((srgb + 0.055) / 1.055, vec3(2.4)), step(0.04045, srgb));
}

void main()
{
    int look = int(vPattern.z + 0.5);
    float along = vPattern.x;
    float across = abs(vPattern.y);
    vec3 albedo;
    if (look <= 1)
    {
        albedo = look == 0 ? linear(vec3(0.18)) : linear(vec3(0.44));
        // (The white dash a third of the width, down the middle.)
        if (across < 0.33 && fract(along / (Dash * 2.0)) < 0.5)
            albedo = linear(vec3(1.0));
    }
    else if (look == 2)
        albedo = linear(vec3(0.667));
    else if (look >= 4)
    {
        albedo = look >= 7 ? linear(vec3(0.42)) : linear(vec3(0.26));
        if (across > 0.86)
            albedo = linear(vec3(0.95));
        else if (look <= 6 && across < 0.07 && fract(along / (Dash * 2.0)) < 0.5)
            albedo = linear(vec3(0.95, 0.78, 0.2));
    }
    else
    {
        if (fract(along / (DisusedDash * 2.0)) >= 0.5)
            discard;
        albedo = linear(vec3(0.6));
    }

    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 n = vec3(0.0, 1.0, 0.0);
    vec3 sun = pc.sun.xyz;

    Surface s;
    s.albedo = albedo;
    s.metallic = 0.0;
    s.roughness = 0.9;
    s.normal = n;
    s.view = -view;
    s.occlusion = 1.0;
    s.specular = 0.25;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, n, sun)) + shadeSky(s, sun);
    outColor = vec4(applyFog(color, view, dist, pc.camera.y, sun), 1.0);
}
