#version 450
// A bright lamp facing the camera (Flare): its glare round it (a halo, wider the more fog and dust it shines through) and, with Lens
// flare on, a starburst and the lens's ghosts along the line from it through the middle of the picture. Each is a quad: instance 0 the
// glare, the rest ghosts. How much of the lamp shows (not behind something) is read from the world's depth round where it is.

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 place;  // the lamp, from the camera (xyz); w: the camera's near distance
    vec4 light;  // its light reaching the eye (rgb, as the sun's light's measured); w: 1 with lens flare on
    vec4 screen; // x: the picture's width over its height; y, z: one over its size in pixels
} pc;

layout(set = 0, binding = 0) uniform sampler2D worldDepth;

layout(location = 0) out vec2 vLocal;
layout(location = 1) flat out float vKind;
layout(location = 2) flat out float vShows;
layout(location = 3) flat out vec2 vLampUv;
layout(location = 4) flat out float vDistance;

const vec2 corners[6] = vec2[](vec2(-1.0, -1.0), vec2(1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, -1.0), vec2(1.0, 1.0), vec2(-1.0, 1.0));
// (Each ghost: how far along the line through the middle (1 at the lamp, -1 mirrored), and how big.)
const vec2 ghosts[4] = vec2[](vec2(-0.35, 0.05), vec2(-0.7, 0.09), vec2(0.4, 0.03), vec2(-1.2, 0.14));

void main()
{
    vec4 clip = pc.viewProjection * vec4(pc.place.xyz, 1.0);
    vec2 corner = corners[gl_VertexIndex];
    vLocal = corner;
    vKind = float(gl_InstanceIndex);
    if (clip.w <= pc.place.w)
    {
        gl_Position = vec4(2.0, 2.0, 0.0, 1.0);
        vShows = 0.0;
        return;
    }

    vec2 ndc = clip.xy / clip.w;
    vec2 uv = ndc * 0.5 + 0.5;
    vLampUv = uv;
    float distance = length(pc.place.xyz);
    vDistance = distance;

    // (How much of it shows: the world's depth round it against the lamp's, a little way short of it so its own lens doesn't hide it.)
    float shows = 0.0;
    for (int i = 0; i < 9; i++)
    {
        vec2 o = vec2(float(i % 3) - 1.0, float(i / 3) - 1.0) * 2.0 * pc.screen.yz;
        vec2 at = uv + o;
        if (any(lessThan(at, vec2(0.0))) || any(greaterThan(at, vec2(1.0))))
            continue;
        float depth = textureLod(worldDepth, at, 0.0).r;
        float seen = depth <= 0.0 ? 1e9 : pc.place.w / depth;
        shows += seen > clip.w - 0.6 ? 1.0 / 9.0 : 0.0;
    }
    vShows = shows;

    vec2 middle = ndc;
    float size;
    if (gl_InstanceIndex == 0)
        size = 0.35;
    else
    {
        vec2 ghost = ghosts[gl_InstanceIndex - 1];
        middle = ndc * ghost.x;
        size = ghost.y;
    }

    gl_Position = vec4(middle + corner * vec2(size / pc.screen.x, size), 0.0, 1.0);
}
