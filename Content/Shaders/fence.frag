#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "indoor.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// The chain link fences' mesh, their barbed wire, and their far posts and rails (FenceMeshes.DrawThin, fence.vert), over the world as much as their metal
// covers each pixel: worked out from where the wires are, never read from a picture, so near by each wire's round and sharp and far off,
// where they're thinner than a pixel, they thin to the even veil they really are, with nothing to shimmer or break up. Written
// premultiplied (its colour times how much of it there is, and how much of what's behind shows).

layout(early_fragment_tests) in;

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) in vec2 vUv;
layout(location = 3) flat in vec2 vMaterial;
layout(location = 0) out vec4 outColor;

// How little each pixel's history is to be trusted (MotionVectors.Reactive).
layout(set = 4, binding = 1, r32f) uniform writeonly image2D reactiveOut;

#include "fence.glsl"
#include "fence_lit.glsl"

// The mesh: 9 gauge wire, 2 in between wires; a diamond from corner to corner (FenceLine.Diamond, kept the same).
const float WireRadius = 0.0254 * 0.148 * 0.5;
const float Pitch = 0.0508;
const float Diamond = 0.0508 * 1.41421356;

// Each wire runs up the mesh in a flat coil, to and fro half a diamond wide, hooked round its neighbours' at each corner: how far past the
// diamond's own corner its middle goes there, how tightly it turns, and from those its line's shape.
const float Hook = WireRadius;
const float Turn = 0.0015;
const float CornerIn = sqrt(Diamond * Diamond / 16.0 + Turn * Turn);
const float Steep = (Diamond * 0.25 + Hook) / (CornerIn - Turn);

// Barbed wire: two 12 1/2 gauge wires (their radius) twisted, once round every so often, and every 5 in (FenceLine.Barbs, kept the same) a barb:
// 14 gauge wire wrapped round them, its four points out.
const float StrandRadius = 0.0254 * 0.099 * 0.5;
const float Twist = 0.095;
const float Barbs = 0.127;
const float BarbRadius = 0.0254 * 0.080 * 0.5;

// How much of a pixel this wide a band covers: its middle this far off, this far to each side of its middle.
float covered(float off, float half_, float pixel)
{
    return clamp((min(off + pixel * 0.5, half_) - max(off - pixel * 0.5, -half_)) / pixel, 0.0, 1.0);
}

// The normal of a round wire where it's seen: the way it runs, the way across it that's counted, and how far across (-1 to 1).
vec3 roundNormal(vec3 run, vec3 across, float s, vec3 toEye)
{
    vec3 facing = toEye - run * dot(toEye, run);
    facing /= max(length(facing), 1e-4);
    vec3 side = cross(run, facing);
    side *= dot(side, across) < 0.0 ? -1.0 : 1.0;
    s = clamp(s, -0.98, 0.98);
    return side * s + facing * sqrt(1.0 - s * s);
}

void main()
{
    float dist = length(vRelative);
    vec3 toEye = -vRelative / max(dist, 1e-3);
    float fade = 1.0 - smoothstep(Reach * 0.75, Reach, dist);
    float cover, rough, untrusted;
    vec3 n;
    if (int(vMaterial.x + 0.5) == Ribbon)
    {
        float radius = vMaterial.y;
        if (pipePixels(radius, dist) >= RoundPixels)
            discard;
        cover = covered(vUv.y, radius, dist * pc.camera.w);
        vec3 run = normalize(vNormal);
        n = roundNormal(run, cross(run, toEye), vUv.y / radius, toEye);
        rough = ZincRough;
        untrusted = 0.0;
    }
    else if (int(vMaterial.x + 0.5) == Barbed)
    {
        float pixel = dist * pc.camera.w;
        float along = max(fwidth(vUv.x), pixel);
        vec3 run = normalize(vNormal);
        vec3 across = cross(run, toEye);
        across /= max(length(across), 1e-4);

        // The two wires, either side of the middle as they go round one another; seen from too far to tell, as wide as they are between them.
        float turn = 6.2831853 * vUv.x / Twist;
        float off = cos(turn) * StrandRadius;
        float one = covered(vUv.y - off, StrandRadius, pixel), two = covered(vUv.y + off, StrandRadius, pixel);
        bool front = sin(turn) > 0.0;
        float far = smoothstep(0.15, 0.4, along / Twist);
        cover = mix(max(one, two), covered(vUv.y, StrandRadius * 1.64, pixel), far);
        float s = (front ? one > 0.0 : two <= 0.0) ? vUv.y - off : vUv.y + off;
        n = roundNormal(run, across, mix(s / StrandRadius, 0.0, far), toEye);

        // The barb: its coils, and its points, two one way and two the other.
        vec2 from = vec2(vUv.x - floor(vUv.x / Barbs + 0.5) * Barbs, vUv.y);
        float barbs = 1.0 - smoothstep(0.1, 0.3, along / Barbs);
        float coil = covered(from.x, 0.0045, along) * covered(from.y, StrandRadius * 2.0 + BarbRadius, pixel);
        float points = 0.0;
        for (int k = -1; k <= 1; k += 2)
        {
            vec2 way = normalize(vec2(float(k) * 0.55, 1.0));
            float out_ = dot(from, way);
            points = max(points, covered(dot(from, vec2(way.y, -way.x)), BarbRadius * clamp((vMaterial.y - abs(out_)) / 0.004, 0.0, 1.0) + 1e-6, max(along, pixel)) * step(abs(out_), vMaterial.y));
        }

        float barb = max(coil, points) * barbs;
        if (barb > cover)
        {
            cover = barb;
            n = normalize(toEye + across * clamp(from.y / vMaterial.y, -0.7, 0.7));
        }

        rough = ZincRough;
        untrusted = 1.0 - far;
    }
    else
    {
        // (The sheet's own way along and up, and its normal.)
        vec3 out_ = normalize(vNormal);
        vec3 along = cross(out_, vec3(0.0, 1.0, 0.0));
        float square = max(abs(dot(toEye, out_)), 0.02);
        vec2 dx = dFdx(vUv), dy = dFdy(vUv);

        // Each family of wires: those running up along the sheet and those running back; their covers and how far across is seen.
        vec2 near = vec2(0.0), at = vec2(0.0), pixels;
        // (A round wire seen aslant is as wide as ever while the gaps beside it close up: wider, on the sheet.)
        vec2 lean = vec2(dot(toEye, along) - toEye.y, dot(toEye, along) + toEye.y) * 0.70710678 / square;
        vec2 half_ = min(WireRadius * sqrt(1.0 + lean * lean), vec2(Pitch * 0.5));
        pixels.x = length(vec2(dx.x - dx.y, dy.x - dy.y)) * 0.70710678;
        pixels.y = length(vec2(dx.x + dx.y, dy.x + dy.y)) * 0.70710678;
        pixels = max(pixels, vec2(1e-6));

        float column = floor(vUv.x / (Diamond * 0.5));
        for (int k = -1; k <= 1; k++)
        {
            float wire = column + float(k);
            float odd = mod(wire, 2.0);
            float w = mod(vUv.y + odd * Diamond * 0.5, Diamond);
            // (Below the half it runs up along the sheet; from its nearest corner, which way it bows.)
            bool rising = w < Diamond * 0.5;
            float h = rising ? w : w - Diamond * 0.5;
            bool last = h > Diamond * 0.25;
            float c = last ? Diamond * 0.5 - h : h;
            float bow = sqrt(c * c + Turn * Turn);
            float x = Steep * (CornerIn - bow) * (last == rising ? 1.0 : -1.0);
            float slope = Steep * c / bow;
            float off = (vUv.x - (wire + 0.5) * Diamond * 0.5 - x) / sqrt(1.0 + slope * slope);
            int family = rising ? 0 : 1;
            float got = covered(off, half_[family], pixels[family]);
            if (got > near[family])
            {
                near[family] = got;
                at[family] = off / half_[family];
            }
        }

        // Where a pixel takes in much of a diamond: the family's share of the sheet.
        vec2 far = smoothstep(vec2(0.3), vec2(0.65), pixels / Pitch);
        vec2 covers = mix(near, min(half_ * 2.0 / Pitch, vec2(1.0)), far);

        // The rising wires are in front from the side the mesh hangs out to, the others from the other.
        bool front = dot(toEye, out_) > 0.0;
        float first = front ? covers.x : covers.y, second = (front ? covers.y : covers.x) * (1.0 - first);
        cover = first + second;
        if (cover * fade < 0.002)
            discard;

        vec3 up = vec3(0.0, 1.0, 0.0);
        // (A wire much thinner than a pixel shows all round its near side at once: its middle's normal, rougher.)
        vec2 blurred = smoothstep(vec2(0.5), vec2(2.5), pixels / half_);
        at *= 1.0 - blurred;
        vec3 rising = roundNormal((along + up) * 0.70710678, (along - up) * 0.70710678, at.x, toEye);
        vec3 falling = roundNormal((along - up) * 0.70710678, (along + up) * 0.70710678, at.y, toEye);
        n = normalize(front ? rising * first + falling * second : falling * first + rising * second);
        rough = mix(ZincRough, 0.8, max(blurred.x, blurred.y));
        untrusted = 1.0 - max(far.x, far.y);
    }

    cover *= fade;
    if (cover < 0.002)
        discard;
    outColor = vec4(litMetal(vRelative, n, rough, vec3(1.0)) * cover, 1.0 - cover);
    if (untrusted > 0.0)
        imageStore(reactiveOut, ivec2(gl_FragCoord.xy), vec4(untrusted));
}
