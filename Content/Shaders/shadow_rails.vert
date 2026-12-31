#version 450

// The track's rails drawn into the sun's shadows (SunShadows): its ballast and everything else in the track's mesh left out (collapsed
// to nothing).

layout(location = 0) in vec3 inPosition;
layout(location = 3) in vec2 inMaterial;

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the tile's corner relative to the camera
} pc;

// track.frag's RailBase and RailHead, and how many parts a material code's look counts in (MaterialLibrary.Code).
const int RailBase = 3;
const int RailHead = 4;
const int Parts = 32;

void main()
{
    int category = int(inMaterial.x + 0.5) % Parts;
    gl_Position = category == RailBase || category == RailHead ? pc.light * vec4(inPosition + pc.offset.xyz, 1.0) : vec4(0.0, 0.0, -2.0, 1.0);
}
