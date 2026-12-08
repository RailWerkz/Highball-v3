#version 450
// The beams of the few lamps that matter most (LampBeams.cs: a train's own headlights first, then the nearest other spotlights) in the
// air, worked out for each pixel instead of in Atmospherics' froxels: near its lamp a beam's centimetres across, far finer than a
// froxel, so there it broke into blocks that flickered as the froxels' jitter went round. Along each pixel's ray, only where it's inside
// a lamp's cone (and within its reach, and nearer than what's drawn there), samples taken where the light's strongest (equiangular: as
// many for each angle the stretch turns through seen from the lamp, so most near it), jittered each pixel and frame for the temporal
// pass to settle. Each sample as froxel_inject.comp takes a lamp's light (lights.glsl's airLamps: its fall, its beam, its shadow, the
// phase) times the air's scattering there (the same fog, haze, dust and falling weather), dimmed by the air between it and the eye
// (Atmospherics' Volume). Added over the picture, after the clouds (in front of them all).

layout(location = 0) in vec2 vNdc;
layout(location = 1) in vec2 vUv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D sceneDepth;

#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#define LIGHT_SET 3
#define AIR_ONLY
#include "lights.glsl"

layout(push_constant) uniform Push
{
    vec4 right;   // the camera's right, as far as the screen's edge at a metre ahead
    vec4 up;      // its up, the same
    vec4 forward; // its forward; w: the near plane
    vec4 fog;     // as froxel_inject.comp's: fog's extinction, its top (over the camera), the haze's, falling weather's
    vec4 dust;    // x: dust's extinction low down; y: the phase's anisotropy
    uvec4 lamps0; // the lamps' places in the lamps' list (lights.glsl), the first four
    uvec4 lamps1; // the next four
    vec4 counts;  // x: how many lamps; y: the frame (for the jitter)
} pc;

const int Samples = 16;

uint lampAt(int k)
{
    return k < 4 ? pc.lamps0[k] : pc.lamps1[k - 4];
}

// How much the air scatters at a place (relative to the camera): froxel_inject.comp's.
float scatteringAt(vec3 p)
{
    float fog = pc.fog.x * exp(-max(p.y - pc.fog.y, 0.0) / 20.0);
    float dust = pc.dust.x * exp(-max(p.y + 2.0, 0.0) / 12.0);
    return (fog + pc.fog.z + dust + pc.fog.w) * 0.92;
}

// How much of the light from a place gets through the air to the eye (the Volume's, at its depth).
float throughTo(vec3 p, vec2 uv)
{
    float depth = dot(p, shadow.forward.xyz);
    float t = log(max(depth, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
    float through = textureLod(airVolume, vec3(uv, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0).a;
    return mix(1.0, through, clamp(depth / shadow.air.x, 0.0, 1.0));
}

// A lamp's light at a place in the air, towards the eye along view, per unit of scattering: airLamps' for one lamp.
vec3 beamAt(LocalLight light, vec3 p, vec3 view, float g)
{
    vec3 to = light.placeRange.xyz - p;
    float d2 = dot(to, to);
    float range = light.placeRange.w;
    if (d2 >= range * range)
        return vec3(0.0);
    vec3 l = to * inversesqrt(max(d2, 1e-6));
    float fade = d2 / (range * range);
    fade = clamp(1.0 - fade * fade, 0.0, 1.0);
    float strength = fade * fade / max(d2, 0.25);
    vec3 facing = light.facingInner.xyz;
    float along = dot(-l, facing);
    vec3 sideways = -l - facing * along;
    float across = length(sideways);
    float toPole = across > 1e-4 ? clamp(dot(sideways.xz, light.sides.xy) / across, 0.0, 1.0) : 0.0;
    float edge = mix(light.sides.z, light.sides.w, toPole);
    strength *= smoothstep(edge, max(light.facingInner.w, edge + 1e-3), along);
    if (light.shadowed.x > 0.5 && strength > 0.0)
        strength *= lampShadow(int(light.shadowed.x) - 1, p, vec3(0.0));
    return light.colorOuter.rgb * strength * Pi * phaseHG(dot(-l, -view), g);
}

// Whether a place (relative to the lamp) is inside a cone (its axis, the cosine of its edge).
bool insideCone(vec3 q, vec3 axis, float c)
{
    return dot(q, axis) >= c * length(q);
}

// The stretch of a ray from the eye (view: unit) inside a lamp's cone and reach, and nearer than far: false if none.
bool coneStretch(LocalLight light, vec3 view, float far, out float from, out float to)
{
    vec3 v = -light.placeRange.xyz;
    float range = light.placeRange.w;
    float dv = dot(view, v), vv = dot(v, v);
    // (Within its reach: a sphere round it.)
    float disc = dv * dv - (vv - range * range);
    if (disc <= 0.0)
        return false;
    float root = sqrt(disc);
    float lo = max(-dv - root, 0.0), hi = min(-dv + root, far);
    if (hi <= lo)
        return false;

    // (Its cone, one nappe: convex, so the ray's inside it over one stretch, between where it meets the cone's surface. The roots
    // of (q.axis)^2 = c^2 |q|^2 along the ray, and the ends, cut the stretch into pieces; those whose middles are inside are it.)
    vec3 axis = light.facingInner.xyz;
    float c = light.colorOuter.w;
    float dd = dot(view, axis), vd = dot(v, axis), c2 = c * c;
    float qa = dd * dd - c2, qb = 2.0 * (dd * vd - c2 * dv), qc = vd * vd - c2 * vv;
    float cuts[4] = float[4](lo, hi, hi, hi);
    int n = 1;
    if (abs(qa) < 1e-7)
    {
        if (abs(qb) > 1e-7)
        {
            float r = -qc / qb;
            if (r > lo && r < hi)
                cuts[n++] = r;
        }
    }
    else
    {
        float d = qb * qb - 4.0 * qa * qc;
        if (d > 0.0)
        {
            float s = sqrt(d);
            float r1 = (-qb - s) / (2.0 * qa), r2 = (-qb + s) / (2.0 * qa);
            float a = min(r1, r2), b = max(r1, r2);
            if (a > lo && a < hi)
                cuts[n++] = a;
            if (b > lo && b < hi)
                cuts[n++] = b;
        }
    }
    cuts[n++] = hi;

    from = 1e30;
    to = -1e30;
    for (int k = 0; k + 1 < n; k++)
    {
        float m = 0.5 * (cuts[k] + cuts[k + 1]);
        if (insideCone(v + view * m, axis, c))
        {
            from = min(from, cuts[k]);
            to = max(to, cuts[k + 1]);
        }
    }

    return to > from;
}

void main()
{
    vec2 size = vec2(textureSize(sceneDepth, 0));
    vec2 uv = gl_FragCoord.xy / size;
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    vec3 through = pc.forward.xyz + pc.right.xyz * ndc.x + pc.up.xyz * ndc.y;
    vec3 view = normalize(through);
    float depth = texture(sceneDepth, uv).r;
    float far = depth > 0.0 ? pc.forward.w / depth / max(dot(view, pc.forward.xyz), 1e-4) : 1e9;

    // (A steady number for each pixel, moved on each frame: interleaved gradient noise.)
    vec2 jitterAt = gl_FragCoord.xy + 5.588238 * mod(pc.counts.y, 64.0);
    float jitter = fract(52.9829189 * fract(dot(jitterAt, vec2(0.06711056, 0.00583715))));

    float g = pc.dust.y;
    vec3 sum = vec3(0.0);
    int count = int(pc.counts.x);
    for (int k = 0; k < count; k++)
    {
        LocalLight light = localLights[lampAt(k)];
        float from, to;
        if (!coneStretch(light, view, far, from, to))
            continue;

        // (Equiangular: the angles the stretch turns through seen from the lamp, a sample at each step of them.)
        float closest = dot(light.placeRange.xyz, view);
        float h = max(length(light.placeRange.xyz - view * closest), 0.01);
        float a0 = atan((from - closest) / h), a1 = atan((to - closest) / h);
        float turn = a1 - a0;
        if (turn <= 1e-6)
            continue;
        vec3 gathered = vec3(0.0);
        for (int i = 0; i < Samples; i++)
        {
            float angle = a0 + turn * (float(i) + jitter) / float(Samples);
            float off = h * tan(angle);
            float t = closest + off;
            vec3 p = view * t;
            float scattering = scatteringAt(p);
            if (scattering <= 0.0)
                continue;
            // (A sample's weight: one over how likely it was to be taken there.)
            float weight = turn * (h * h + off * off) / h;
            gathered += beamAt(light, p, view, g) * scattering * throughTo(p, uv) * weight;
        }

        sum += gathered / float(Samples);
    }

    outColor = vec4(sum, 1.0);
}
