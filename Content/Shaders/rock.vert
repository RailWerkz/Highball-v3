#version 450
// A rock or a piece of dead wood (Vegetation.Rocks.cs, Vegetation.DeadWood.cs; one level of its detail), drawn for each of its instances: leaned with the ground it
// lies on, sized and turned, shrunk away toward its reach, and collapsed away outside its level's distances. For its shadow too.
#include "plant_common.glsl"

layout(location = 0) in vec3 inPosition; // the model's, the ground's line at y 0
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec4 inPlace;    // where it lies (metres from the origin tile), its size
layout(location = 4) in vec4 inLook;     // x: the ground's colour there (square-rooted, a byte each); yz: the ground's normal's x and z; w: its number

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec3 vGround;
layout(location = 4) out float vAbove;       // how far over the ground's line (metres)
layout(location = 5) flat out vec2 vFade;
layout(location = 6) flat out float vRandom;
layout(location = 7) flat out vec2 vLeaves;  // (shadow_plant.frag's: none fall)

void main()
{
    float random = fract(inLook.w);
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
    vec3 ground = vec3(inLook.y, sqrt(max(1.0 - dot(inLook.yz, inLook.yz), 0.01)), inLook.z);
    vec3 up = normalize(mix(vec3(0.0, 1.0, 0.0), ground, pc.band.w)); // (how far it leans with its ground, 1: square to it)
    vec3 along = normalize(vec3(up.y, -up.x, 0.0));
    vec3 across = cross(along, up);
    vec3 model = vec3(inPosition.x * t.x - inPosition.z * t.y, inPosition.y, inPosition.x * t.y + inPosition.z * t.x) * size;
    vec3 normal = vec3(inNormal.x * t.x - inNormal.z * t.y, inNormal.y, inNormal.x * t.y + inNormal.z * t.x);
    vec3 turned = along * model.x + up * model.y + across * model.z;

    vRelative = standing + turned;
    vNormal = along * normal.x + up * normal.y + across * normal.z;
    vUv = inUv;
    uint packed_ = uint(inLook.x + 0.5);
    vec3 root = vec3(packed_ & 255u, (packed_ >> 8) & 255u, (packed_ >> 16) & 255u) / 255.0;
    vGround = root * root;
    vAbove = dot(turned, ground);
    vRandom = random;
    vLeaves = vec2(0.0);
    gl_Position = pc.viewProjection * vec4(vRelative, 1.0);
}
