#version 450
// A light seen from far off (FarLights): a point where its lamp is, as wide as so many pixels whatever its distance, coming up as the
// lamp's own lens gets too small to see.

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 screen; // x, y: the picture's size in pixels; z: one over the tangent of half the view's height; w: the camera's near distance
    vec4 eye;    // x: the camera's height
} pc;

struct Point
{
    vec4 placeSize; // where it is, from the camera; w: its lens's radius (metres)
    vec4 light;     // its colour; w: how bright
};

layout(std430, set = 3, binding = 0) readonly buffer Points
{
    Point points[];
};

layout(location = 0) out vec2 vLocal;
layout(location = 1) flat out vec4 vLight;
layout(location = 2) flat out vec3 vPlace;
layout(location = 3) flat out vec3 vAt; // xy: where it is on the picture (0 to 1); z: how far ahead

const vec2 corners[6] = vec2[](vec2(-1.0, -1.0), vec2(1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, 1.0));
// How many of its widths its quad reaches out.
const float Out = 2.6;

void main()
{
    Point p = points[gl_InstanceIndex];
    vec4 clip = pc.viewProjection * vec4(p.placeSize.xyz, 1.0);
    // (A pixel of a picture 1440 high: more of them on a bigger one.)
    float unit = max(pc.screen.y / 1440.0, 1.0);
    float lens = p.placeSize.w / max(clip.w, 0.01) * pc.screen.z * pc.screen.y * 0.5 / unit;
    float strength = p.light.w * (1.0 - smoothstep(0.35, 0.8, lens));
    if (clip.w <= 1.0 || strength <= 0.001)
    {
        gl_Position = vec4(2.0, 2.0, 0.0, 1.0);
        vLocal = vec2(0.0);
        vLight = vec4(0.0);
        vPlace = vec3(0.0);
        vAt = vec3(0.0);
        return;
    }

    // (Tight, so a head's lamps stay apart: two or three pixels across by day, a little more in the dark.)
    float width = unit * (0.55 + 0.15 * clamp(strength, 0.0, 1.5));
    vec2 ndc = clip.xy / clip.w;
    vLocal = corners[gl_VertexIndex] * Out;
    vLight = vec4(p.light.rgb, strength);
    vPlace = p.placeSize.xyz;
    vAt = vec3(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5, clip.w);
    gl_Position = vec4(ndc + vLocal * width * 2.0 / pc.screen.xy, 0.0, 1.0);
}
