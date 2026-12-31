#version 450
// A bright lamp facing the camera (Flare): its glare round it (a halo, wider the more fog and dust it shines through) and, with Lens
// flare on, a starburst and the lens's ghosts along the line from it through the middle of the picture. Each is a quad: instance 0 the
// glare, the rest ghosts. How much of the lamp shows (not behind something) is flare_shows.comp's.

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 place;  // the lamp, from the camera (xyz); w: the camera's near distance
    vec4 light;  // its light reaching the eye (rgb, as the sun's light's measured); w: 1 with lens flare on
    vec4 screen; // x: the picture's width over its height; y, z: one over its size in pixels; w: the lamp's place in the list of how much of each shows
} pc;

layout(std430, set = 0, binding = 0) readonly buffer Shows
{
    float shows[];
};

layout(location = 0) out vec2 vLocal;
layout(location = 1) flat out float vKind;
layout(location = 2) flat out float vShows;
layout(location = 3) flat out vec2 vLampUv;
layout(location = 4) flat out float vDistance;
// (How big the lamp itself looks, in the glare's quad's measure (1 its edge); and the glare's usual size over its quad's.)
layout(location = 5) flat out vec2 vApparent;

// A lamp's radius (metres): about a signal lens's or a headlight's.
const float LampRadius = 0.1;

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
    vec2 uv = vec2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    vLampUv = uv;
    float distance = length(pc.place.xyz);
    vDistance = distance;

    // (What's mostly behind something glares less than as much of it as shows: next to nothing through thick leaves, a little through thin.
    // And eased in from the nearest the camera sees, not put on there.)
    vShows = smoothstep(0.15, 1.0, shows[int(pc.screen.w)]) * smoothstep(1.0, 1.6, clip.w / pc.place.w);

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

    // (The lamp's own size on the picture: its radius projected, across and up, whichever's the larger (as it's seen from below or the
    // side), over the glare's.)
    vec4 across = pc.viewProjection * vec4(pc.place.xyz + vec3(LampRadius, 0.0, 0.0), 1.0);
    vec4 upward = pc.viewProjection * vec4(pc.place.xyz + vec3(0.0, LampRadius, 0.0), 1.0);
    vec4 along = pc.viewProjection * vec4(pc.place.xyz + vec3(0.0, 0.0, LampRadius), 1.0);
    vec2 a = (across.xy / across.w - ndc) * vec2(pc.screen.x, 1.0), b = (upward.xy / upward.w - ndc) * vec2(pc.screen.x, 1.0);
    vec2 c = (along.xy / along.w - ndc) * vec2(pc.screen.x, 1.0);
    float apparent = max(length(a), max(length(b), length(c)));
    // (The glare's quad takes in the lamp itself as well, near.)
    if (gl_InstanceIndex == 0)
        size += apparent * 2.0;
    vApparent = vec2(apparent / size, gl_InstanceIndex == 0 ? 0.35 / size : 1.0);

    gl_Position = vec4(middle + corner * vec2(size / pc.screen.x, size), 0.0, 1.0);
}
