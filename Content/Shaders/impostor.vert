#version 450
// A far tree as its impostor (impostor.glsl): one quad over its bounding sphere, facing the camera, placed, sized, turned, thinned and
// faded exactly as plant.vert places the tree's own model, so the two hand over without a jump.
#include "plant_common.glsl"

layout(location = 0) in vec3 inPosition; // the quad's corner, -1 to 1 in x and y
layout(location = 3) in vec4 inPlace;
layout(location = 4) in vec4 inLook;

layout(location = 0) out vec3 vRelative;     // the quad's point, relative to the camera
layout(location = 1) flat out vec3 vCentre;  // the sphere's centre, relative to the camera
layout(location = 2) flat out float vRadius; // its radius, in metres
layout(location = 3) flat out vec3 vTint;
layout(location = 4) flat out vec2 vTurn;
layout(location = 5) flat out vec2 vFade;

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

    vTurn = turnOf(random);
    vec3 centre = standing + vec3(0.0, pc.cameraLow.w * size, 0.0);
    float radius = pc.sun.w * size;
    vec3 toward = normalize(-centre);
    vec3 right = normalize(cross(abs(toward.y) > 0.99 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0), toward));
    vec3 up = cross(toward, right);
    vec3 corner = centre + (right * inPosition.x + up * inPosition.y) * radius;

    vRelative = corner;
    vCentre = centre;
    vRadius = max(radius, 1e-4);
    vTint = inLook.rgb;
    gl_Position = pc.viewProjection * vec4(corner, 1.0);
}
