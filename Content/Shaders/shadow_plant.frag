#version 450
#include "plant_common.glsl"
#include "plant_maps.glsl"

// A plant into the sun's shadows (plant.vert placing it, as it's seen): its depth alone, where it's not cut out and its level shows
// (each pixel answered by one level only, as plant.frag's are).

layout(location = 2) in vec2 vUv;
layout(location = 5) flat in vec2 vFade;

void main()
{
    vec4 colour = texture(albedoMap, vUv);
    float cutout = texture(cutoutMap, vUv).r;
    float alpha = holdCoverage(pc.sun.w > 0.5 ? cutout : colour.a, vUv);
    if (fadedOut(vFade, gl_FragCoord.xy) || alpha < PlantCutoff)
        discard;
}
