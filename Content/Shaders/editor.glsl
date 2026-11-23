// What every editor draw is given: the camera at the origin, the piece's origin relative to it, the sun, the haze.
layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // xyz: the piece's origin relative to the camera; w: how much nearer it's drawn (lines over ground)
    vec4 sun;            // xyz: towards the sun
    vec4 haze;           // rgb: the haze's colour; w: how thick (per metre)
} pc;
