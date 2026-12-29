// What the chain link fences' shaders share (fence.vert, fence.frag, fence_pipe.frag).

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the tile's corner relative to the camera
    vec4 camera;         // the camera's position in world metres; w: a pixel, as an angle
    vec4 sun;
    vec4 look;           // how it's turned where it hangs (a gate's leaf: the cosine and sine); z: its colour (FenceColor)
} pc;

// What a vertex is of (FenceParts, kept the same).
const int Sheet = 0;
const int Ribbon = 1;
const int Round = 2;
const int Tie = 3;
const int Barbed = 4;

// How wide a pipe is on screen, in pixels, where its ribbon takes over from it (FenceMeshes.RoundPixels, kept the same).
const float RoundPixels = 3.0;

// How far they're drawn (FenceMeshes.DrawReach, kept the same), faded out over the last quarter.
const float Reach = 2000.0;

vec3 turned(vec3 v)
{
    return vec3(v.x * pc.look.x + v.z * pc.look.y, v.y, v.z * pc.look.x - v.x * pc.look.y);
}

float pipePixels(float radius, float dist)
{
    return 2.0 * radius / max(dist * pc.camera.w, 1e-6);
}
