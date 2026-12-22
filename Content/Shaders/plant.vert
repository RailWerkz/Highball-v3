#version 450
// A plant (Vegetation: a grass, a bush or a tree, one level of its detail), one model drawn for each of its instances: stood where
// the instance is, sized and turned by it, moved by the wind (plant_wind.glsl), thinned with distance, and collapsed away outside its level's distances.
#include "plant_common.glsl"
#include "plant_wind.glsl"

layout(location = 0) in vec3 inPosition; // the model's, its foot at 0
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec4 inPlace;    // the instance's: where it stands (metres from the origin tile), its size
layout(location = 4) in vec4 inLook;     // its tint, its random number

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec3 vTint;
layout(location = 4) out float vHeight;
layout(location = 5) flat out vec2 vFade;
layout(location = 6) flat out vec4 vSeason;  // a leaf's (plant_wind.glsl's seasonOf): the colour it turns, how far it has
layout(location = 7) flat out vec2 vLeaves;  // how many of its leaves have fallen, how fresh they are
layout(location = 10) out vec3 vBack;        // the motion pass's (plant_motion.frag): from this point to where the wind had it last frame
// (Drawn again for the motion pass, where only what's seen of it is written: its place worked out the same way in both.)
invariant gl_Position;

void main()
{
    float random = fract(inLook.w); // (its whole part its species and ring: Vegetation)
    vec3 standing = standingAt(inPlace.xyz);
    float away = length(standing);
    float size = thinned(inPlace.w, away, random);

    float stagger = staggerOf(random);
    float from = pc.band.x * stagger;
    float to = pc.band.y < 1e8 ? pc.band.y * stagger : 1e9;
    vFade = levelFade(away, from, to);
    if (!levelShown(away, from, to))
        size = 0.0;

    vec2 t = turnOf(random);
    vec3 model = inPosition * size;
    vec3 turned = vec3(model.x * t.x - model.z * t.y, model.y, model.x * t.y + model.z * t.x);
    vec3 normal = vec3(inNormal.x * t.x - inNormal.z * t.y, inNormal.y, inNormal.x * t.y + inNormal.z * t.x);

    // (Moved by the wind, but not into the far shadow cascades, kept for frames at a time: DrawShadows says so by a sun.y of 2. In
    // the motion pass, where the wind had it last frame too.)
    vec3 relative = standing + turned;
    vBack = vec3(0.0);
    if ((pc.sun.y < 1.5 || pc.sun.y > MotionPass) && size > 0.0)
    {
        vec2 place = placeNear(inPlace.xyz, pc.camera.xz).xz;
        bool leaf = pc.band.w > 0.1;
        vec3 now = windOffset(inPosition, normal, windSpecies(inLook.w), size, random, place, leaf, standing);
        relative += now;
        if (pc.sun.y > MotionPass)
            vBack = windOffset(inPosition, normal, windSpecies(inLook.w), size, random, place, leaf, standing, true) - now;
    }
    vRelative = relative;
    // (Nudged up, so a normal pointing straight down, leaned halfway up, doesn't come to nothing.)
    vNormal = normalize(mix(normal, vec3(0.0, 1.0, 0.0), pc.band.w) + vec3(0.0, 1e-3, 0.0));
    vUv = inUv;
    vTint = inLook.rgb;
    vec2 leaves = vec2(0.0);
    vSeason = pc.band.w > 0.1 ? seasonOf(windSpecies(inLook.w), random, leaves) : vec4(0.0);
    vLeaves = leaves;
    vHeight = inPosition.y;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
