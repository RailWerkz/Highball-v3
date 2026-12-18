#version 450
#include "plant_common.glsl"
#include "plant_maps.glsl"

// A plant into the sun's shadows (plant.vert placing it, as it's seen): its depth alone, where it's not cut out and its level shows
// (half and half as one gives way to the next: which of them each spot of the plant shows in is the spot's own, the same every frame, so
// its shadow doesn't sparkle: nothing smooths the shadow map from frame to frame, as the temporal pass does the picture).

layout(location = 2) in vec2 vUv;
layout(location = 5) flat in vec2 vFade;
layout(location = 7) flat in vec2 vLeaves;


void main()
{
    vec4 colour = texture(albedoMap, vUv);
    float cutout = texture(cutoutMap, vUv).r;
    float alpha = holdCoverage(pc.sun.w > 0.5 ? cutout : colour.a, vUv);
    float h = pixelRandom(floor(vUv * 32.0), 0.0);
    if (h >= vFade.x || h < vFade.y || alpha < PlantCutoff || leafFallen(vUv, vLeaves.x))
        discard;
}
