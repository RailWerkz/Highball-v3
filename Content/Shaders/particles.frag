#version 450
// A particle as a soft capsule (particles.vert): where the eye's ray passes nearest its middle line, how much of it the ray goes
// through, as a smooth density; hidden behind what's in front of it, softly where it meets a surface (the world's depth). Lit by the sun
// through its shadows and the clouds', the sky, and every lamp that reaches it, through the phase: a mote's nearly invisible until it
// drifts into a headlight's beam, then it glitters. Snow and rain don't fall under bridges, canopies and trains (the map looking down).
// A plow's thrown chunk (kind 3) is a solid lump of snow: squashed and stretched its own way, tumbling as it flies, lumpy all over and
// broken at its edge, lit as a surface: grey-white, darker underneath.
// A leaf a train's lifted (kind 4, TrainLeaves) is a flat broadleaf's outline, tumbling as it flies or lying flat where it's landed
// (numbered from 2048), lit on the side seen with the sun showing through it; coloured by the season (look.y: in autumn yellow, orange,
// red and brown; otherwise mostly the year's dead ones, tan and brown, with a few green).
// A spark (kind 5, RailEffects) glows, white-hot to dull red as it cools (how much of it's left to show: its heat), lit by nothing; a sand
// grain (kind 6) is a speck of sand, lit as the snow is.
// Put over the picture as the light it adds and what of what's behind it lets through.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vFrom;
layout(location = 2) in vec3 vTo;
layout(location = 3) in float vFade;
layout(location = 4) flat in uint vSeed;
layout(location = 5) in float vRadius;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D sceneDepth;
// The exhaust over the picture (Smoke.Over): r how much of what's behind it gets through, g how far off it starts.
layout(set = 0, binding = 2) uniform sampler2D smokeOver;

#include "atmosphere.glsl"
#include "lighting.glsl"
#define HARD_SHADOWS
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 origin;
    vec4 motion;
    vec4 look;    // x: kind (0 dust, 1 snow, 2 rain, 3 thrown chunks); y: radius; z: streak seconds; w: flutter
    vec4 eye;     // w: the near distance
    vec4 forward;
    vec4 smoke;   // the patch of the picture the exhaust's over (Smoke.OverRect): x, y, width, height; none where all zero
    vec4 cabCentre; // inside the cab ridden in (cab.glsl): none where w's 0
    vec4 cabTurn;
    vec4 cabHalf;
} pc;

#include "cab.glsl"

// A turn of angle (radians) about an axis.
mat3 turned(vec3 axis, float angle)
{
    float c = cos(angle), s = sin(angle), k = 1.0 - c;
    return mat3(c + axis.x * axis.x * k, axis.y * axis.x * k + axis.z * s, axis.z * axis.x * k - axis.y * s,
                axis.x * axis.y * k - axis.z * s, c + axis.y * axis.y * k, axis.z * axis.y * k + axis.x * s,
                axis.x * axis.z * k + axis.y * s, axis.y * axis.z * k - axis.x * s, c + axis.z * axis.z * k);
}

float lumpHash(vec3 p)
{
    return fract(sin(dot(p, vec3(127.1, 311.7, 74.7))) * 43758.5453);
}

// Smooth noise over a chunk's face (0 to 1).
float lumpNoise(vec3 p)
{
    vec3 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(lumpHash(i), lumpHash(i + vec3(1, 0, 0)), f.x), mix(lumpHash(i + vec3(0, 1, 0)), lumpHash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(lumpHash(i + vec3(0, 0, 1)), lumpHash(i + vec3(1, 0, 1)), f.x), mix(lumpHash(i + vec3(0, 1, 1)), lumpHash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

// How much of what's this far off (metres) shows through the exhaust laid over the picture before this: all of it nearer than the smoke,
// as much as the smoke lets through beyond it, eased over a metre or two where it meets the smoke's front.
float throughSmoke(float distance)
{
    ivec2 at = ivec2(gl_FragCoord.xy);
    if (pc.smoke.z <= 0.0 || at.x < int(pc.smoke.x) || at.y < int(pc.smoke.y) || at.x >= int(pc.smoke.x + pc.smoke.z) || at.y >= int(pc.smoke.y + pc.smoke.w))
        return 1.0;
    vec2 over = texelFetch(smokeOver, at, 0).rg;
    return mix(1.0, over.r, smoothstep(over.g - 0.5, over.g + 1.5, distance));
}

void main()
{
    vec3 dir = normalize(vRelative);
    float inside = cabExit(dir, pc.cabCentre, pc.cabTurn, pc.cabHalf);
    int kind = int(pc.look.x + 0.5);
    if (kind == 4)
    {
        vec3 centre = 0.5 * (vFrom + vTo);
        bool lying = vSeed >= 2048u;
        float seed = float(vSeed & 2047u);
        vec3 h = fract(sin(vec3(seed * 12.9898, seed * 78.233, seed * 37.719)) * 43758.5453);
        vec3 spinAxis = normalize(h * 2.0 - 1.0 + vec3(0.0, 0.01, 0.0));
        mat3 turn = lying ? turned(vec3(0.0, 1.0, 0.0), h.z * 6.2832)
                  : turned(spinAxis, pc.motion.w * (3.0 + 6.0 * h.z) + seed);
        // (The eye's ray met with its plane; its outline there: along its length (z, -1 its stalk end to 1 its tip) as wide as a leaf is,
        // widest a little below its middle, coming to a point.)
        vec3 face = turn * vec3(0.0, 1.0, 0.0);
        float facing = dot(dir, face);
        if (abs(facing) < 1e-4)
            discard;
        float t = dot(centre, face) / facing;
        if (t <= inside)
            discard;
        vec3 q = transpose(turn) * (dir * t - centre) / vRadius;
        float along = q.z;
        float half_ = 0.42 * sqrt(max(1.0 - along * along, 0.0)) * (1.0 - 0.3 * along);
        if (abs(along) > 1.0 || abs(q.x) > half_)
            discard;

        vec3 front = dir * t;
        float sceneDepth_ = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
        float scene = sceneDepth_ > 0.0 ? pc.eye.w / sceneDepth_ : 1e9;
        float soft = clamp((scene - t * dot(dir, pc.forward.xyz)) / 0.03, 0.0, 1.0);
        if (soft <= 0.0)
            discard;

        const vec3 Autumn[4] = vec3[](vec3(0.55, 0.36, 0.03), vec3(0.50, 0.16, 0.02), vec3(0.30, 0.04, 0.02), vec3(0.20, 0.10, 0.04));
        const vec3 Dead[4] = vec3[](vec3(0.30, 0.22, 0.12), vec3(0.20, 0.13, 0.06), vec3(0.24, 0.18, 0.09), vec3(0.09, 0.19, 0.03));
        int pick = int(h.x * 3.999);
        vec3 albedo = h.y < 0.15 + 0.85 * pc.look.y ? Autumn[pick] : Dead[pick];
        // (Its midrib a little darker, and its edge.)
        albedo *= (0.85 + 0.15 * smoothstep(0.0, 0.08, abs(q.x))) * (0.9 + 0.1 * smoothstep(0.0, 0.15, half_ - abs(q.x)));

        Surface leaf;
        leaf.albedo = albedo;
        leaf.metallic = 0.0;
        leaf.roughness = 0.6;
        leaf.normal = facing < 0.0 ? face : -face;
        leaf.view = -dir;
        leaf.occlusion = lying ? 0.8 : 1.0;
        leaf.specular = 0.5;
        vec3 sunNow = sky.sunDirection.xyz;
        vec3 sunLight = SunColor * sunShadow(front + vec3(0.0, 0.05, 0.0), leaf.normal, sunNow);
        vec3 lit = shadeLight(leaf, sunNow, sunLight) + shadeSky(leaf, sunNow) + shadeLocalLights(leaf, front);
        // (The sun showing through it from behind.)
        lit += albedo * sunLight * 0.35 * max(dot(-leaf.normal, sunNow), 0.0);
        float solid = vFade * soft * throughSmoke(t);
        outColor = vec4(lit * airThrough(front) * solid, 1.0 - solid);
        return;
    }
    if (kind == 3)
    {
        // (Its own shape from its number: a slab of broken crust, flat and uneven, turned its own way and tumbling at its own rate, so
        // edge on it's a sliver; the eye's ray met with it. A lump of the heap a plow pushes (numbered from 1024, Exhaust.HeapSeeds) lies
        // still, broad and low, half sunk in the snow.)
        vec3 centre = 0.5 * (vFrom + vTo);
        bool heap = vSeed >= 1024u && vSeed < 2048u;
        float seed = float(heap ? vSeed : vSeed & 1023u);
        vec3 h = fract(sin(vec3(seed * 12.9898, seed * 78.233, seed * 37.719)) * 43758.5453);
        vec3 axes = heap ? vec3(0.9 + 0.1 * h.x, 0.55 + 0.15 * h.y, 0.75 + 0.2 * h.z) * vRadius
                         : vec3(1.0, 0.22 + 0.2 * h.x, 0.65 + 0.3 * h.y) * vRadius;
        vec3 spinAxis = normalize(h * 2.0 - 1.0 + vec3(0.0, 0.01, 0.0));
        mat3 turn = heap ? turned(vec3(0.0, 1.0, 0.0), h.z * 6.2832)
                  : turned(spinAxis, pc.motion.w * (2.0 + 7.0 * h.z) + seed);
        vec3 o = (transpose(turn) * -centre) / axes;
        vec3 d = (transpose(turn) * dir) / axes;
        float qa = dot(d, d), qb = dot(o, d), qc = dot(o, o) - 1.0;
        float disc = qb * qb - qa * qc;
        if (disc <= 0.0)
            discard;
        float t = (-qb - sqrt(disc)) / qa;
        if (t <= inside)
            discard;
        vec3 q = o + d * t;
        vec3 n = normalize(turn * (q / axes));
        // (Lumpy all over, and broken near its outline as the eye sees it (measured on the round shape it's squashed from, so a flat
        // slab's broad face seen low isn't holed): bits missing out of its edge.)
        vec3 at = q * 2.3 + h * 17.0;
        float lump = lumpNoise(at);
        const float e = 0.15;
        vec3 slope = vec3(lumpNoise(at + vec3(e, 0, 0)), lumpNoise(at + vec3(0, e, 0)), lumpNoise(at + vec3(0, 0, e))) - lump;
        if (dot(normalize(q), -normalize(d)) < (heap ? 0.3 : 0.5) * (1.0 - lump))
            discard;
        n = normalize(n - turn * slope / e * (heap ? 0.18 : 0.4));

        vec3 front = dir * t;
        float sceneDepth_ = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
        float scene = sceneDepth_ > 0.0 ? pc.eye.w / sceneDepth_ : 1e9;
        float soft = clamp((scene - t * dot(dir, pc.forward.xyz)) / (vRadius * (heap ? 0.6 : 4.0) + 0.05), 0.0, 1.0);
        if (soft <= 0.0)
            discard;
        Surface chunk;
        chunk.albedo = vec3(0.8, 0.83, 0.88) * mix(0.82, 1.0, lump);
        chunk.metallic = 0.0;
        chunk.roughness = 0.85;
        chunk.normal = n;
        chunk.view = -dir;
        // (Shaded beneath: the sky's light comes from above, and a slab's underside sees mostly the snow's shadow.)
        chunk.occlusion = mix(0.3, 1.0, smoothstep(-0.6, 0.6, n.y));
        chunk.specular = 1.0;
        vec3 sunNow = sky.sunDirection.xyz;
        vec3 shadowAt = front + (heap ? vec3(0.0, vRadius + 0.15, 0.0) : vec3(0.0));
        vec3 lit = shadeLight(chunk, sunNow, SunColor * sunShadow(shadowAt, n, sunNow)) + shadeSky(chunk, sunNow) + shadeLocalLights(chunk, front);
        float solid = vFade * soft * throughSmoke(t);
        outColor = vec4(lit * airThrough(front) * solid, 1.0 - solid);
        return;
    }

    // (Nearest approach of the ray from the eye to the capsule's middle line.)
    vec3 seg = vTo - vFrom;
    float segLength2 = max(dot(seg, seg), 1e-8);
    float b = dot(dir, seg);
    float c = dot(dir, vFrom);
    float e = dot(seg, vFrom);
    float denom = segLength2 - b * b;
    float s = denom > 1e-8 ? clamp((b * c - e) / denom, 0.0, 1.0) : 0.0;
    vec3 nearest = vFrom + seg * s;
    float along = max(dot(dir, nearest), 0.0);
    float miss = length(dir * along - nearest);
    float radius = vRadius;
    if (miss >= radius || along <= inside)
        discard;

    // (Behind what's drawn there: hidden, softly where it's close.)
    float sceneDepth_ = texelFetch(sceneDepth, ivec2(gl_FragCoord.xy), 0).r;
    float scene = sceneDepth_ > 0.0 ? pc.eye.w / sceneDepth_ : 1e9;
    float depth = along * dot(dir, pc.forward.xyz);
    float soft = clamp((scene - depth) / (radius * 4.0 + 0.05), 0.0, 1.0);
    if (soft <= 0.0)
        discard;
    vec3 relative = dir * along;

    if ((kind == 1 || kind == 2) && skyOpen(relative) < 0.5)
        discard;

    float chord = 2.0 * sqrt(1.0 - (miss * miss) / (radius * radius));
    // (Denser for a flake than a drop's streak, which is thin and spread along it; motes faint.)
    float opacity = kind == 1 ? 0.85 : kind == 2 ? 0.35 : kind >= 5 ? 0.9 : 0.2;
    float alpha = (1.0 - exp(-opacity * chord * 1.5)) * vFade * soft * throughSmoke(along);
    if (kind == 1)
    {
        // (A flake's a loose clump of crystals, not a disc: densest at its middle, thinning out to an uneven edge, its own way round.)
        vec3 off = dir * along - nearest;
        vec3 sideA = normalize(cross(dir, abs(dir.y) < 0.99 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0)));
        float turn = atan(dot(off, cross(dir, sideA)), dot(off, sideA));
        float seedTurn = float(vSeed & 255u) * 0.7;
        float edge = 1.0 + 0.22 * sin(turn * 6.0 + seedTurn) + 0.12 * sin(turn * 11.0 - seedTurn * 1.7);
        float r = miss / (radius * 0.85 * edge);
        alpha = 0.75 * exp(-3.0 * r * r) * vFade * soft * throughSmoke(along);
    }
    if (kind == 2)
        alpha *= clamp(radius * 6.0 / max(length(seg), radius * 6.0), 0.15, 1.0);

    if (kind == 5)
    {
        // (Its heat its fade: its glow from it alone, so it's not dimmed twice.)
        float heat = vFade;
        vec3 glow = mix(vec3(1.0, 0.12, 0.02), mix(vec3(1.0, 0.55, 0.12), vec3(1.0, 0.92, 0.75), smoothstep(0.6, 1.0, heat)), smoothstep(0.1, 0.6, heat));
        float cover = (1.0 - exp(-opacity * chord * 1.5)) * soft * throughSmoke(along);
        outColor = vec4(glow * (60.0 * heat * heat + 2.0) * cover * airThrough(relative), 1.0 - cover * heat);
        return;
    }
    vec3 sun = sky.sunDirection.xyz;
    float g = kind == 0 ? 0.75 : kind == 1 ? 0.35 : 0.6;
    vec3 albedo = kind == 1 ? vec3(0.92, 0.95, 1.0) : kind == 2 ? vec3(0.55, 0.6, 0.65) : kind == 6 ? vec3(0.55, 0.42, 0.26) : vec3(0.8, 0.75, 0.65);
    // (A mote's seen only in a lamp's beam: against the daylight all round, a speck lit by the sun's no brighter than the air it's in,
    // so it's lit by the lamps alone (dimmed by daylight as they are, LocalLights.InDaylight), and takes nothing from the sky.)
    vec3 lamps = airLamps(relative, dir, g, gl_FragCoord.xy, true);
    vec3 direct = kind == 0 ? lamps : SunColor * sunShadow(relative, sun, sun) * Pi * phaseHG(dot(sun, dir), g) + lamps;
    // (A flake catching the light glints, now and then.)
    if (kind == 1)
        direct *= 1.0 + 6.0 * step(0.93, fract(float(vSeed) * 0.618034 + shadow.weather.w * 3.0));
    vec3 ambient = (Zenith * 0.6 + sky.groundLit.rgb * 0.4) * (kind == 0 ? 0.0 : 0.6);
    vec3 light = albedo * (direct + ambient);
    float through = airThrough(relative);
    // (A mote's too small to hide what's behind it: it only adds the light it catches, so out of a beam it's not there at all.)
    outColor = vec4(light * alpha * through, kind == 0 ? 1.0 : 1.0 - alpha);
}
