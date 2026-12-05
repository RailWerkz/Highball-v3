#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "normal_maps.glsl"
#include "vehicle_number.glsl"

// Rail vehicles' parts (VehicleMeshes, vehicle.vert): each material's maps (set 0: its colour, its normal map, its occlusion, roughness
// and metalness), its holes (alpha under a half) left out, lit as the world is (the sun, shadowed, the sky and the lamps), both sides
// of a face alike, in the haze. Its normal map's green is up its texture (GL), and a glTF model's texture runs down its image, so it's
// laid on with its green turned over. A lamp's lens glows as its lamp's lit, as a signal's lens does (atmosphere.glsl's SignalGlow):
// pushed in the camera's and the sun's spare w (VehicleMeshes.Glow) for a lens, nothing for anything else: its front headlight's,
// and its rear's plus 2 where its ditch lights are lit; which a lens is, by where it is on its model (its front's +z; low at the front,
// a ditch light). A number face shows only its locomotive's road number's digits (vehicle_number.glsl). A cab display's screen
// (pushed its number's z, 1) lit from within, as bright as ScreenGlow over its colour, its glass dark and matt over it. Drawn over their depth
// (vehicle_depth.frag), its tests made before it runs, so it runs only for what's seen there and only that writes the motion.

layout(early_fragment_tests) in;

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 4) in vec3 vModel;
layout(location = 5) in vec3 vBack;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
layout(set = 0, binding = 1) uniform sampler2D normalMap;
layout(set = 0, binding = 2) uniform sampler2D aoRoughMetalMap;

// MotionVectors' image: where each point of the vehicle was last frame (from where it is now), for the temporal pass; w minus this
// depth, so it's used only where the vehicle's still what's seen there (as v2's plants wrote theirs).
layout(set = 4, binding = 0, rgba16f) uniform writeonly image2D motionOut;
// What the picture measured last frame (Post/Measure.comp): its alpha the exposure it gave (none yet, nought).
layout(set = 5, binding = 0) uniform sampler2D measured;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 turn;
    vec4 moved;
    vec4 before;
    vec4 number; // xy: its road number's digits' count and the digits (a number face's; none, nought); z: 1, a cab display's screen; w: a gauge's digit's glyph plus one
} pc;

// How high (metres, on its model) a lens at the front can be and still be a ditch light (the headlights are well above it), and how
// bright a lit lens glows over its colour.
const float DitchHeight = 2.6;
const float LensBright = 2.5;
// How bright a cab display's screen glows over its colour, once exposed (it keeps its brightness whatever the exposure, as eyes settle
// on a screen looked at: in a dark cab the picture's opened right up, and a screen glowing as bright as it is would wash out white);
// what its glass gives back of the light on it (dark, matt: the cab's light
// and the sky's don't wash its picture out), how much it reflects, and how rough it is.
const float ScreenGlow = 1.0;
const vec3 ScreenGlass = vec3(0.02);
const float ScreenReflect = 0.25, ScreenRough = 0.6;

void main()
{
    // (The maps read before anything's discarded, so their mips are taken in uniform control flow.)
    vec2 strip, dx, dy;
    bool digit = numberUv(vUv, pc.number, strip, dx, dy);
    vec4 texel = textureGrad(albedoMap, strip, dx, dy);
    // (Its normal map's x and y; z made up from them, as a compressed one keeps only those.)
    vec2 tilt = textureGrad(normalMap, strip, dx, dy).xy * 2.0 - 1.0;
    vec3 bump = vec3(tilt, sqrt(max(1.0 - dot(tilt, tilt), 0.0)));
    vec3 arm = textureGrad(aoRoughMetalMap, strip, dx, dy).rgb;
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    // (Lit on the side seen: the normal turned toward the eye, whichever way the face's corners wind.)
    vec3 mesh = normalize(vNormal);
    if (dot(mesh, view) > 0.0)
        mesh = -mesh;
    vec3 n = normalize(cotangentFrame(mesh, vRelative, vUv) * vec3(bump.x, -bump.y, bump.z));
    if (glyphAlpha(texel.a, pc.number, vec2(textureSize(albedoMap, 0)), dx, dy) < 0.5 || !digit)
        discard;
    imageStore(motionOut, ivec2(gl_FragCoord.xy), vec4(vBack, -gl_FragCoord.z));

    Surface s;
    // (A screen's picture lit from behind its glass, not by the light on it: the glass alone shaded.)
    bool screen = pc.number.z > 0.5;
    s.albedo = screen ? ScreenGlass : texel.rgb;
    s.metallic = screen ? 0.0 : arm.b;
    s.roughness = screen ? ScreenRough : arm.g;
    s.normal = n;
    s.view = -view;
    s.occlusion = arm.r * screenOcclusion(vRelative, vBack);
    s.specular = screen ? ScreenReflect : 1.0;

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun)) * mix(1.0, arm.r, 0.5) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
    float ditch = step(1.5, pc.sun.w);
    float lit = vModel.z > 0.0 ? (vModel.y < DitchHeight ? ditch : pc.camera.w) : pc.sun.w - 2.0 * ditch;
    color += texel.rgb * SignalGlow * LensBright * lit;
    float exposure = texelFetch(measured, ivec2(0), 0).a;
    color += texel.rgb * ScreenGlow / (exposure > 1e-3 ? exposure : 1.0) * pc.number.z;
    outColor = vec4(applyFog(color, view, dist, pc.camera.y, sun), 1.0);
}
