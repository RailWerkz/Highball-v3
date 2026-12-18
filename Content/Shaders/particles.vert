#version 450
#include "hash.glsl"
// What drifts in the air round the camera (Particles): dust motes, snowflakes, raindrops. Each is placed by its number alone in a box
// round the camera, carried by the wind and falling, and wrapped round the box as the camera moves, so none is ever made or kept: the
// same number's the same particle wherever the camera goes. Each is drawn as a soft capsule (particles.frag): a sphere, drawn out along
// the way it moves past the eye for as long as a frame shows it (a raindrop's streak, snow streaming by at speed). And the chunks of snow
// the plows fling (kind 3) and the leaves trains lift (kind 4), each where Exhaust and TrainLeaves have it, copied up each frame; and the
// sparks (kind 5) and sand grains (kind 6) at locomotives' wheels (RailEffects), two vectors each from look.w on (where it is, where it
// was a frame ago), streaked between the two.

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 origin;  // the camera's place wrapped to the box (xyz); w: the box's size
    vec4 motion;  // how they're carried (m/s: wind and fall, xyz); w: seconds, wrapped
    vec4 look;    // x: kind (0 dust, 1 snow, 2 rain, 3 thrown chunks); y: radius (metres); z: how long a streak shows (seconds); w: flutter (metres)
    vec4 eye;     // the camera's velocity (m/s, xyz); w: the near distance
    vec4 forward; // the camera's forward
    vec4 smoke;   // the patch of the picture the exhaust's over (Smoke.OverRect): x, y, width, height; none where all zero
    vec4 cabCentre; // inside the cab ridden in (cab.glsl): none where w's 0
    vec4 cabTurn;
    vec4 cabHalf;
} pc;

// The chunks of thrown snow: each's middle relative to the camera (xyz), and its number (w's whole part: its shape and tumble) and radius
// (w's fraction).
layout(std430, set = 0, binding = 1) readonly buffer Chunks { vec4 chunks[]; };

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vFrom;
layout(location = 2) out vec3 vTo;
layout(location = 3) out float vFade;
layout(location = 4) flat out uint vSeed;
layout(location = 5) out float vRadius;

vec3 randoms(uint i)
{
    uint a = lowbias32(i * 3u + 1u), b = lowbias32(i * 3u + 2u), c = lowbias32(i * 3u + 3u);
    return vec3(a, b, c) / 4294967296.0;
}

void main()
{
    uint index = uint(gl_InstanceIndex);
    vec3 r = randoms(index);
    float box = pc.origin.w;
    float t = pc.motion.w;
    // (Each a little faster or slower than the rest, and fluttering on its own.)
    float pace = 0.75 + lowbias32(index * 7u) / 4294967296.0 * 0.5;
    vec3 moved = pc.motion.xyz * pace * t;
    float phase = r.x * 40.0;
    vec3 flutter = pc.look.w * vec3(sin(t * 1.3 + phase), 0.0, cos(t * 1.1 + phase * 1.7));
    vec3 p = mod(r * box + moved + flutter - pc.origin.xyz, box) - box * 0.5;

    // (Its streak: how it moves past the eye in the time a frame shows it.)
    vec3 past = (pc.motion.xyz * pace - pc.eye.xyz) * pc.look.z;
    float radius = pc.look.y * (0.6 + r.y * 0.8);
    bool pair = pc.look.x > 4.5;
    bool chunk = pc.look.x > 2.5;
    uint slot = pair ? uint(pc.look.w + 0.5) + index * 2u : index;
    if (chunk)
    {
        p = chunks[slot].xyz;
        radius = fract(chunks[slot].w);
        past = pair ? p - chunks[slot + 1u].xyz : -pc.eye.xyz * pc.look.z;
    }
    // (A chunk or a mote too small to cover a pixel or so (the fine spindrift far off; a mote's a speck), drawn that big but as much
    // fainter, so it glints rather than flickering in and out.)
    bool mote = pc.look.x < 0.5;
    float least = chunk || mote ? length(p) * 0.0008 : 0.0;
    float faint = radius < least ? (radius / least) * (radius / least) : 1.0;
    radius = max(radius, least);
    vec3 from = p - past * 0.5, to = p + past * 0.5;

    // (A quad round the capsule, turned to the eye.)
    vec3 view = normalize(p);
    vec3 along = past - view * dot(past, view);
    float length_ = length(along);
    vec3 axis = length_ > radius * 0.25 ? along / length_ : normalize(cross(view, abs(view.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
    vec3 side = normalize(cross(view, axis));
    int corner = gl_VertexIndex % 6;
    vec2 c = corner == 0 ? vec2(-1, -1) : corner == 1 ? vec2(1, -1) : corner == 2 ? vec2(1, 1) : corner == 3 ? vec2(-1, -1) : corner == 4 ? vec2(1, 1) : vec2(-1, 1);
    vec3 at = p + axis * c.x * (length_ * 0.5 + radius * 1.5) + side * c.y * radius * 1.5;

    vRelative = at;
    vFrom = from;
    vTo = to;
    // (Faded out towards the box's edge and very near the eye.)
    vFade = (chunk ? faint : smoothstep(box * 0.5, box * 0.35, length(p)) * (mote ? faint : 1.0)) * smoothstep(0.15, 0.6, length(p));
    // (A chunk's number carries how faded it is too (Particles.FadeStep): sixteenths gone, in 4096s over its own number.)
    uint whole = chunk ? uint(chunks[slot].w) : index;
    if (chunk)
        vFade *= 1.0 - float(whole >> 12u) / 16.0;
    vSeed = chunk ? whole & 4095u : index;
    vRadius = radius;
    gl_Position = pc.viewProjection * vec4(at, 1.0);
}
