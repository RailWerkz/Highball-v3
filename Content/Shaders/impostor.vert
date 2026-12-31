#version 450
// A far tree as its impostor (impostor.glsl): one quad facing the camera, as wide and tall as the cylinder round the tree is seen, placed,
// sized, turned, thinned and faded exactly as plant.vert places the tree's own model, so the two hand over without a jump; its three
// frames picked here, once for the whole tree; leant by the wind as the tree's main bend leans it (plant_wind.glsl).
//
// pc.cameraLow.w: the cylinder's centre's height, pc.sun.w its radius, pc.band.w half its height, less than nothing for a
// detailed tree's (framesOf) (all at a size of 1).
#include "plant_common.glsl"
#include "plant_wind.glsl"
#include "impostor.glsl"

layout(location = 0) in vec3 inPosition; // the quad's corner, -1 to 1 in x and y
layout(location = 3) in vec4 inPlace;
layout(location = 4) in vec4 inLook;

layout(location = 0) out vec3 vRelative;     // the quad's point, relative to the camera
layout(location = 1) out vec3 vShift;        // how far the wind's moved it there
layout(location = 2) flat out vec3 vCentre;  // the cylinder's centre, relative to the camera
layout(location = 3) flat out float vSize;   // the instance's size
layout(location = 4) flat out vec3 vTint;
layout(location = 5) flat out vec4 vTurnFade; // its turn (cos, sin), its fade (levelFade)
layout(location = 6) flat out vec4 vFrames01; // its first two frames
layout(location = 7) flat out vec4 vFrame2;   // its third, and the first two's weights
layout(location = 8) flat out vec4 vSeason;   // its leaves' season (plant_wind.glsl's seasonOf), as plant.vert's
layout(location = 9) flat out vec2 vLeaves;
layout(location = 10) out vec3 vBack;        // the motion pass's (plant_motion.frag): from this corner to where the wind had it last frame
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
    vec2 fade = levelFade(away, from, to);
    if (!levelShown(away, from, to))
        size = 0.0;

    vec2 turn = turnOf(random);
    vec3 centre = standing + vec3(0.0, pc.cameraLow.w * size, 0.0);
    vec3 toward = normalize(-centre);

    vec2 f0, f1, f2;
    vec3 weights;
    impostorFrames(intoModel(toward, turn), framesOf(pc.band.w), f0, f1, f2, weights);

    // (Facing the camera, as wide and tall as the cylinder's seen, a little more for the perspective.)
    vec3 right = normalize(cross(abs(toward.y) > 0.99 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0), toward));
    vec3 up = cross(toward, right);
    float r = pc.sun.w, h = abs(pc.band.w);
    vec2 half_ = vec2(cylinderReach(right, r, h), cylinderReach(up, r, h)) * size * 1.06;
    vec3 corner = centre + right * inPosition.x * half_.x + up * inPosition.y * half_.y;

    // (The wind's main bend at the corner's height: the picture's read back by it, so it leans as the tree does.)
    float modelY = max((corner.y - standing.y) / max(size, 1e-4), 0.0);
    vec2 place = placeNear(inPlace.xyz, pc.camera.xz).xz;
    vec3 shift = size > 0.0 ? windOffset(vec3(0.0, modelY, 0.0), vec3(0.0, 1.0, 0.0), windSpecies(inLook.w), size, random, place, false, standing) : vec3(0.0);
    corner += shift;
    vBack = size > 0.0 && pc.sun.y > MotionPass
        ? windOffset(vec3(0.0, modelY, 0.0), vec3(0.0, 1.0, 0.0), windSpecies(inLook.w), size, random, place, false, standing, true) - shift
        : vec3(0.0);

    vRelative = corner;
    vShift = shift;
    vCentre = centre;
    vSize = max(size, 1e-4);
    vTint = inLook.rgb;
    vec2 leaves = vec2(0.0);
    vSeason = seasonOf(windSpecies(inLook.w), random, leaves);
    vLeaves = leaves;
    vTurnFade = vec4(turn, fade);
    vFrames01 = vec4(f0, f1);
    vFrame2 = vec4(f2, weights.xy);
    gl_Position = pc.viewProjection * vec4(corner, 1.0);
}
