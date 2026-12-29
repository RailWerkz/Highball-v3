#version 450

// The vehicles and props drawn as copies (PlacedParts) into the sun's shadows: as tie.vert puts them.

layout(location = 0) in vec3 inPosition;
layout(location = 4) in vec4 inTopSeed;   // where the copy is, from its tile's corner
layout(location = 5) in vec2 inDirection; // the way it's turned to (x east, z south)

layout(push_constant) uniform Push
{
    mat4 light;
    vec4 offset; // the tile's corner relative to the camera
} pc;

void main()
{
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    vec3 across = vec3(inDirection.y, 0.0, -inDirection.x);
    vec3 at = inTopSeed.xyz + across * inPosition.x + vec3(0.0, inPosition.y, 0.0) + along * inPosition.z;
    gl_Position = pc.light * vec4(at + pc.offset.xyz, 1.0);
}
