#version 450
// One frame of a tree's impostor (ImpostorBaker): its colour where it's there (cut out by its map's alpha, as plant.frag cuts it), or
// its normal (model space) and depth (-1 to 1 over the cylinder's reach along the view, towards the viewer). Unlit: impostor.frag lights it.

layout(location = 0) in vec3 vNormal;
layout(location = 1) in vec2 vUv;
layout(location = 2) in float vDepth;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;
// Its cut-out where it's a map of its own (pc.cut.y 1); else the colour map's alpha's used.
layout(set = 0, binding = 1) uniform sampler2D cutoutMap;

layout(push_constant) uniform Push
{
    vec4 right;
    vec4 up;
    vec4 view;
    vec4 centre;
    vec4 cut;
} pc;

void main()
{
    vec4 map = texture(albedoMap, vUv);
    float cutout = pc.cut.y > 0.5 ? texture(cutoutMap, vUv).r : map.a;
    float alpha = pc.cut.x > 0.5 ? cutout * (1.0 + max(textureQueryLod(albedoMap, vUv).x, 0.0) * pc.cut.z) : 1.0;
    if (alpha < 0.4)
        discard;

    if (pc.centre.w < 0.5)
        outColor = vec4(map.rgb, 1.0);
    else
        outColor = vec4(normalize(vNormal) * 0.5 + 0.5, clamp(vDepth * 0.5 + 0.5, 0.0, 1.0));
}
