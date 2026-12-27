#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"
#include "normal_maps.glsl"
#include "vehicle_number.glsl"

// Rail vehicles' parts (VehicleMeshes, vehicle.vert): each material's maps (set 0: its colour, its normal map, its occlusion, roughness
// and metalness), its holes (alpha under a half) left out, lit as the world is (the sun, shadowed, the sky and the lamps), both sides
// of a face alike, in the haze. Its normal map's green is up its texture (GL), and a glTF model's texture runs down its image, so it's
// laid on with its green turned over. A lamp's lens glows as its lamp's lit, as a signal's lens does (atmosphere.glsl's SignalGlow):
// pushed in the camera's and the sun's spare w (VehicleMeshes.Glow) for a lens, nothing for anything else: its front headlight's,
// and its rear's plus 2 where its left ditch light's lit and 4 where its right's is (apart while they flash); which a lens is, by where it is on its model (its front's +z; low at the front,
// a ditch light). A number face shows only its locomotive's road number's digits (vehicle_number.glsl). A cab display's screen
// (pushed its number's z, 1) lit from within, as bright as ScreenGlow over its colour (and glowing round it: ScreenBloom), its glass dark and matt over it. Drawn over their depth
// (vehicle_depth.frag), its tests made before it runs, so it runs only for what's seen there and only that writes the motion.

layout(early_fragment_tests) in;

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) in vec2 vMaterial;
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
    vec4 snow;   // the snow on its vehicle (VehicleMeshes.SnowOf): xyz the way it's been plowing (world), as long as how packed its front is; w how deep it lies on its roof (metres)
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
// A screen's bloom: its picture blurred (its image's smaller levels, so many below the one it's seen at) spread round what's bright on
// it, each so strong.
const vec3 ScreenBloomLevels = vec3(2.0, 3.5, 5.0);
const vec3 ScreenBloom = vec3(0.05, 0.03, 0.02);
// A screen's picture read sharper than its size on screen asks (its gradients so scaled: 0.5 is a level finer), so its text reads from the seat.
const float ScreenSharpen = 0.5;
const vec3 ScreenGlass = vec3(0.02);
const float ScreenReflect = 0.25, ScreenRough = 0.6;

void main()
{
    // (The maps read before anything's discarded, so their mips are taken in uniform control flow.)
    vec2 strip, dx, dy;
    bool digit = numberUv(vUv, pc.number, strip, dx, dy);
    float sharpen = pc.number.z > 0.5 ? ScreenSharpen : 1.0;
    vec4 texel = textureGrad(albedoMap, strip, dx * sharpen, dy * sharpen);
    float seenLevel = textureQueryLod(albedoMap, strip).y;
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
    // (The frame's sign, as model.frag's: Vulkan's screen runs down, which turns it about; left out, every bump would read as a dent.)
    float turned = dot(cross(dFdx(vRelative), dFdy(vRelative)), mesh) < 0.0 ? -1.0 : 1.0;
    vec3 n = normalize(cotangentFrame(mesh, vRelative, vUv) * vec3(turned * bump.x, -turned * bump.y, bump.z));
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
    // (Where its shade's already worked out, a cab's inside, what's on the screen only adds the small touches.)
    float live = screenOcclusion(vRelative, vBack);
    s.occlusion = arm.r * (1.0 - vMaterial.x) * (vMaterial.x > 0.0 ? mix(1.0, live, 0.5) : live);
    s.specular = screen ? ScreenReflect : 1.0;

    weatherSurface(s, vRelative, vRelative + pc.camera.xyz, VehicleKind, s.normal);

    // (Its own snow, the ground's snow's look: packed on the faces that met it as it plowed, in clods, thick on the pilot and plow and
    // patchier up the nose, little on the cab's front (its windows and lamps show) till it's plowed long and hard, when it climbs up the
    // nose to the cab's windows; flung over its trucks and steps low down; and lying on
    // its roof. Its grain laid on the model, so it rides with it.)
    // (Read across every way its faces can turn, so its maps' mips are taken where every pixel runs; then the one its face is turned
    // to taken.)
    float packed = length(pc.snow.xyz);
    if (!screen && (packed > 0.001 || pc.snow.w > 0.001))
    {
        vec3 ahead = packed > 0.001 ? pc.snow.xyz / packed : vec3(0.0);
        float height = (vRelative - pc.offset.xyz).y;
        float facing = dot(mesh, ahead);
        float climbs = smoothstep(0.2, 0.8, packed);
        float front = packed * smoothstep(0.2, 0.7, facing) * (1.0 - mix(0.85, 0.55, climbs) * smoothstep(0.9 + 1.4 * climbs, 3.2 + 1.0 * climbs, height));
        float low = packed * 0.6 * (1.0 - smoothstep(0.4, 1.4, height)) * (1.0 - smoothstep(0.3, 0.8, -facing));
        float roof = clamp(pc.snow.w / 0.03, 0.0, 1.0) * smoothstep(0.55, 0.85, mesh.y);
        vec3 model = vModel * 1.6;
        vec3 mdx = dFdx(model), mdy = dFdy(model);
        int way = abs(mesh.y) > 0.6 ? 0 : abs(facing) > 0.5 ? 1 : 2;
        vec2 place = way == 0 ? model.xz : way == 1 ? model.xy : model.zy;
        vec2 pdx = way == 0 ? mdx.xz : way == 1 ? mdx.xy : mdx.zy;
        vec2 pdy = way == 0 ? mdy.xz : way == 1 ? mdy.xy : mdy.zy;
        float grainHeight = snowGrainHeight(place, pdx, pdy);
        vec2 grain = snowGrain(place, dist, pdx, pdy);
        // (What's packed on lands in clods: as much of the face covered as it's packed there, where the clods' noise stands highest.)
        float caked = max(front, low);
        float clods = weatherNoise(place * 0.8) * 0.6 + weatherNoise(place * 2.9 + 5.0) * 0.4 + (grainHeight - 0.5) * 0.15;
        float cover = max(smoothstep(1.0 - caked, 1.12 - caked, clods), snowEdge(roof, grainHeight, weatherNoise(place * 1.6)));
        if (cover > 0.0)
        {
            vec3 across = normalize(cross(mesh, abs(mesh.y) < 0.9 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
            vec3 face = normalize(mesh + (across * grain.x + cross(mesh, across) * grain.y) * 0.35);
            snowLook(s, cover, face, grainHeight, 0.0, 0.0, 0.0);
        }
    }

    vec3 sun = pc.sun.xyz;
    vec3 color = shadeLight(s, sun, SunColor * sunShadow(vRelative, mesh, sun)) * mix(1.0, arm.r, 0.5) + shadeAmbient(s, sun, vRelative) + shadeLocalLights(s, vRelative);
    float right = step(3.5, pc.sun.w);
    float left = step(1.5, pc.sun.w - 4.0 * right);
    float lit = vModel.z > 0.0 ? (vModel.y < DitchHeight ? (vModel.x < 0.0 ? left : right) : pc.camera.w) : pc.sun.w - 4.0 * right - 2.0 * left;
    color += texel.rgb * SignalGlow * LensBright * lit;
    float exposure = texelFetch(measured, ivec2(0), 0).a;
    vec3 picture = texel.rgb;
    if (pc.number.z > 0.5)
        for (int i = 0; i < 3; i++)
            picture += textureLod(albedoMap, strip, seenLevel + ScreenBloomLevels[i]).rgb * ScreenBloom[i];
    color += picture * ScreenGlow / (exposure > 1e-3 ? exposure : 1.0) * pc.number.z;
    outColor = vec4(applyAir(applyFog(color, view, dist, pc.camera.y, sun), vRelative), 1.0);
}
