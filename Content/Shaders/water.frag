#version 450
#include "atmosphere.glsl"
#include "lighting.glsl"
#include "shadows.glsl"
#include "weather.glsl"
#define LIGHT_SET 3
#include "lights.glsl"

// Lakes and rivers (Water), drawn over the world's picture, much of it KSA's ocean (Content/Core/Shaders/Water):
//  - the waves: on Medium and High the FFT's three cascades (water_waves.glsl), combined into the slopes' first and second moments
//    and covariance at each place (KSA's GetOceanMoments), so a pixel's roughness is that of all the waves under it, near or far; on
//    Low a few Gerstner waves, their moments taken from their slopes;
//  - the sun's glitter as KSA's: a filtered anisotropic Beckmann distribution over those moments, Smith masking, and Bruneton's
//    Fresnel fit for a sea of slopes (KSA's OceanPBR.glsl);
//  - what it reflects: the world, found by marching the reflected ray against its depth (Medium, High), else the sky;
//  - what's under it: the picture copied before the water (Water.Prepare) read through the refracted ray, found by KSA's Newton search
//    (its seabed taken as a plane facing between up and the eye) and falling back to a plain bend near the screen's edges or where it
//    would pick up something in front of the water; lost colour by colour along its path through the water (red first, then green),
//    murky water's own colour scattered up in its place;
//  - rain's rings, lamps' glints;
//  - ice, with snow on it, once it's frozen.
// Hidden behind what's in front of it by the world's depth; its skirt fades into the picture.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in float vEdge;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D worldDepth;
layout(set = 0, binding = 1) uniform sampler2D picture;
layout(set = 0, binding = 2) uniform sampler2D waveSlopes[3];
layout(set = 0, binding = 3) uniform sampler2D waveShading[3];
layout(set = 0, binding = 4) uniform WaterUniforms
{
    vec4 right;    // xyz: the camera's right, times the view's tangent across
    vec4 up;       // xyz: its up, times the view's tangent up
    vec4 waves;    // x: 1 with the FFT's waves (else Gerstner); y: their texels a side; z: unused; w: reflection march steps (0: none)
    vec4 cascades; // xyz: each cascade's size (metres)
} water;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset;
    vec4 camera;
    vec4 sun;
    vec4 look;
} pc;

const float Gravity = 9.81;
const float GoldenFraction = 0.61803398875;
const float WaterShadowLift = 1.0;
const float Reflectance = 0.02; // air to water, straight on
const float RefractionIndex = 1.33;

float saturate1(float x)
{
    return clamp(x, 0.0, 1.0);
}

// --- The screen ---

// Where a place (relative to the camera) lands on the picture (0 to 1, y down).
vec2 uvOf(vec3 relative)
{
    vec4 clip = pc.viewProjection * vec4(relative, 1.0);
    return vec2(clip.x / clip.w * 0.5 + 0.5, 0.5 - clip.y / clip.w * 0.5);
}

// How far ahead along the view the world's drawn at a place on the picture (very far where it's sky).
float aheadAt(vec2 uv)
{
    float depth = textureLod(worldDepth, uv, 0.0).r;
    return depth <= 0.0 ? 1e9 : pc.sun.w / depth;
}

// What's drawn at a place on the picture, relative to the camera.
vec3 placeAt(vec2 uv)
{
    vec2 ndc = vec2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    vec3 ray = shadow.forward.xyz + water.right.xyz * ndc.x + water.up.xyz * ndc.y;
    return ray * min(aheadAt(uv), 1e5);
}

bool onScreen(vec2 uv)
{
    return all(greaterThanEqual(uv, vec2(0.0))) && all(lessThanEqual(uv, vec2(1.0)));
}

// --- KSA's refraction (OceanRefraction.glsl: "Ultra-fast Screen-Space Refractions and Caustics via Newton's Method", stabilised) ---

float rayPlane(vec3 origin, vec3 dir, vec3 point, vec3 normal)
{
    float facing = dot(dir, normal);
    return abs(facing) < 1e-5 ? 0.0 : dot(point - origin, normal) / facing;
}

vec2 refractionSearch(vec2 uv, vec3 origin, vec3 dir)
{
    for (int i = 0; i < 4; i++)
    {
        vec3 p = placeAt(uv);
        vec3 normal = normalize(normalize(-p) + vec3(0.0, 1.0, 0.0));
        vec3 hit = origin + dir * max(rayPlane(origin, dir, p, normal), 0.0);
        uv = uvOf(hit);
    }

    return uv;
}

// Where on the picture what's under the water at this pixel is seen, bent as it leaves the water.
vec2 refractionUV(vec2 screen, vec3 view, vec3 n, float ownDepth)
{
    vec3 bent = refract(view, n, 1.0 / RefractionIndex);
    vec2 uv = refractionSearch(screen, vRelative, bent);
    // (Near the screen's edge, eased to a plain bend.)
    float edge = length(uv - vec2(0.5)) * 2.0;
    uv = mix(uv, screen + 0.02 * n.xz, saturate1((edge - 0.8) / 0.2));
    // (What it found in front of the water: a small plain bend, or none.)
    if (!onScreen(uv) || textureLod(worldDepth, uv, 0.0).r > ownDepth)
    {
        vec2 plain = screen + 0.03 * n.xz;
        uv = textureLod(worldDepth, plain, 0.0).r > ownDepth ? screen : plain;
    }

    return uv;
}

// --- Reflections of the world ---

// The world along a reflected ray from the water (relative to the camera), marched against the world's depth: what it meets (rgb) and
// how sure (a: 0 none, faded near the screen's edges and its far end).
vec4 reflectionOf(vec3 origin, vec3 dir, int steps)
{
    if (steps <= 0 || dir.y <= 0.0)
        return vec4(0.0);
    float stride = 0.4 + length(origin) * 0.01;
    vec3 before = origin, p = origin;
    for (int i = 0; i < steps; i++)
    {
        before = p;
        p += dir * stride;
        stride *= 1.3;
        vec2 uv = uvOf(p);
        float along = dot(p, shadow.forward.xyz);
        if (!onScreen(uv) || along <= pc.sun.w)
            return vec4(0.0);
        float behind = along - aheadAt(uv);
        if (behind > 0.0 && behind < stride * 2.0 + 0.5)
        {
            // (Found between the last two steps: narrowed down.)
            vec3 a = before, b = p;
            for (int k = 0; k < 5; k++)
            {
                vec3 m = (a + b) * 0.5;
                vec2 mu = uvOf(m);
                if (dot(m, shadow.forward.xyz) > aheadAt(mu))
                    b = m;
                else
                    a = m;
            }
            vec2 hit = uvOf(b);
            vec2 border = min(hit, 1.0 - hit);
            float sure = smoothstep(0.0, 0.08, min(border.x, border.y)) * (1.0 - float(i) / float(steps));
            return vec4(textureLod(picture, hit, 0.0).rgb, sure);
        }
    }

    return vec4(0.0);
}

// --- The waves ---

// One Gerstner wave's slopes at a place (KSA's GetGerstnerWave, its slopes only: the surface is drawn flat).
vec2 gerstnerSlope(vec2 way, float amplitude, float wavelength, vec2 place, float time)
{
    float k = 2.0 * Pi / wavelength;
    float speed = sqrt(Gravity / k);
    float phase = k * (dot(way, place) - speed * time);
    return way * amplitude * cos(phase);
}

// The slopes' moments at a place from the FFT's cascades (KSA's GetOceanMoments; the Atlas talk, GDC 2019): first (the mean slope,
// as a normal's x and z over its y), second, covariance. dx, dy: the place's derivatives across the screen.
void waveMoments(vec2 place, vec2 dx, vec2 dy, out vec2 first, out vec2 second, out float covariance)
{
    first = vec2(0.0);
    second = vec2(0.0);
    covariance = 0.0;
    float texels = water.waves.y;
    for (int i = 0; i < 3; i++)
    {
        float size = water.cascades[i];
        vec2 uv = place / size, udx = dx / size, udy = dy / size;
        vec4 s = textureGrad(waveSlopes[i], uv, udx, udy);
        vec3 h = textureGrad(waveShading[i], uv, udx, udy).xyz;
        // (Past where a pixel takes in a couple of its texels, its roughness taken from the whole tile, so its repeats don't show.)
        float lod = max(0.0, 0.5 * log2(max(max(dot(udx, udx), dot(udy, udy)) * texels * texels, 1e-8)));
        float fade = saturate1((lod - 1.0) / 1.5);
        s.zw = mix(s.zw, textureLod(waveSlopes[i], uv, 99.0).zw, fade);
        h.x = mix(h.x, textureLod(waveShading[i], uv, 99.0).x, fade);

        vec2 f = -s.xy;
        covariance += h.x + first.x * f.y + first.y * f.x;
        second += s.zw + 2.0 * first * f;
        first += f;
    }
}

// --- KSA's ocean BRDF (OceanPBR.glsl), in the surface's own frame: x east, y south, z up ---

float slopeVariance(vec3 direction, vec2 second)
{
    vec2 squared = direction.xy * direction.xy / max(1.0 - direction.z * direction.z, 1e-5);
    return sqrt(dot(squared, second));
}

float smithMasking(vec3 direction, vec3 normal, vec2 second)
{
    float c = max(dot(direction, normal), 1e-3);
    float t = sqrt(max(1.0 - c * c, 0.0)) / c;
    float a = 1.0 / max(slopeVariance(direction, second) * t, 1e-5);
    return a < 1.6 ? (1.0 - 1.259 * a + 0.396 * a * a) / (3.535 * a + 2.181 * a * a) : 0.0;
}

float oceanFresnel(vec3 view, vec3 normal, vec2 second)
{
    float variance = slopeVariance(view, second);
    float c = dot(view, normal);
    return saturate1(Reflectance + (1.0 - Reflectance) * pow(1.0 - max(c, 0.0), 5.0 * exp(-2.69 * variance)) / (1.0 + 22.7 * pow(variance, 1.5)));
}

float beckmann(vec3 h, vec2 first, vec2 second, float covariance)
{
    vec2 slope = h.xy / h.z - first;
    vec2 variance = second - first * first;
    float cov = covariance - first.x * first.y;
    float det = variance.x * variance.y - cov * cov;
    if (det <= 0.0)
        return 0.0;
    float e = -0.5 / det * (slope.x * slope.x * variance.y + slope.y * slope.y * variance.x - 2.0 * slope.x * slope.y * cov);
    float z2 = h.z * h.z;
    return exp(e) / max(2.0 * Pi * sqrt(det), 1e-5) / max(z2 * z2, 1e-5);
}

float oceanSpecular(vec3 view, vec3 light, vec3 normal, vec2 first, vec2 second, float covariance)
{
    vec3 h = normalize(view + light);
    if (dot(normal, h) <= 0.0 || light.z <= 0.0)
        return 0.0;
    float f = oceanFresnel(view, normal, second);
    float d = beckmann(h, first, second, covariance);
    float g = 1.0 / (1.0 + smithMasking(view, normal, second) + smithMasking(light, vec3(0.0, 0.0, 1.0), second));
    return f * d * g / (4.0 * max(dot(view, normal), 1e-3));
}

// A world direction in the surface's frame.
vec3 planar(vec3 v)
{
    return vec3(v.x, v.z, v.y);
}

void main()
{
    float dist = length(vRelative);
    vec3 view = vRelative / max(dist, 1e-3);
    vec3 world = vRelative + pc.camera.xyz;
    float time = pc.camera.w;
    vec2 screen = gl_FragCoord.xy * shadow.screen.zw;
    // (Its derivatives across the screen, before anything's left out.)
    vec2 pdx = dFdx(world.xz), pdy = dFdy(world.xz);

    // (Hidden behind what's in front of it; how deep it is to what's under it, along the ray.)
    float sceneDepth = texelFetch(worldDepth, ivec2(gl_FragCoord.xy), 0).r;
    float ahead = dot(vRelative, shadow.forward.xyz);
    float sceneAhead = sceneDepth <= 0.0 ? 1e9 : pc.sun.w / sceneDepth;
    // (Within its cells, not its skirt, the ground a little over it is its own bed, covered: by more the further off it is, where the
    // ground's drawn coarser than its heights and would come and go through it. At its shore and near, as close as it's drawn.)
    float sceneOver = view.y * (sceneAhead / max(dot(view, shadow.forward.xyz), 0.05)) - vRelative.y;
    float bed = vEdge > 0.99 ? clamp(dist * 0.002, 0.0, 3.0) : 0.0;
    if (sceneAhead < ahead - 0.05 && sceneOver > bed)
        discard;
    // (How much of it's there: the skirt round it fading out, its edge broken up so it isn't the cells' lines.)
    float edge = smoothstep(0.3, 0.7, vEdge + (weatherNoise(world.xz * 0.15) - 0.5) * 0.5);
    if (edge <= 0.0)
        discard;
    vec3 here = textureLod(picture, screen, 0.0).rgb;
    float cosine = max(dot(view, shadow.forward.xyz), 0.05);
    float under = max(sceneAhead - ahead, 0.0) / cosine;

    vec2 wind = pc.look.xz;
    float windSpeed = length(wind);
    float frozen = pc.look.w;
    vec3 sun = pc.sun.xyz;
    // (Its shadow looked up a metre over it: the ground under it lies just below its level, and as the shadow maps draw it (coarser
    // further out) it can reach up to it, shadowing the water in blocks of their texels; nothing that truly shades it stands that low.)
    vec3 sunLight = SunColor * sunShadow(vRelative + vec3(0.0, WaterShadowLift, 0.0), vec3(0.0, 1.0, 0.0), sun);

    Surface s;
    s.metallic = 0.0;
    s.view = -view;
    s.occlusion = 1.0;
    s.specular = 1.0;
    if (frozen > 0.5)
    {
        // (Ice: a dull, bluish white sheet, snow on it as on the ground.)
        s.albedo = vec3(0.55, 0.65, 0.72);
        s.roughness = 0.35;
        s.normal = vec3(0.0, 1.0, 0.0);
        weatherSurface(s, vRelative, world, GroundKind, vec3(0.0, 1.0, 0.0));
        vec3 lit = shadeLight(s, sun, sunLight) + shadeSky(s, sun) + shadeLocalLights(s, vRelative);
        outColor = vec4(mix(here, applyAir(applyFog(lit, view, dist, pc.camera.y, sun), vRelative), edge), 0.0);
        return;
    }

    // (The waves' moments: the FFT's, or a few Gerstner waves' slopes, their roughness what's finer than them.)
    vec2 first, second;
    float covariance;
    if (water.waves.x > 0.5)
        waveMoments(world.xz, pdx, pdy, first, second, covariance);
    else
    {
        vec2 slope = vec2(0.0);
        int waves = int(pc.look.y + 0.5);
        // (No wind, glass: the waves grow with it, most of the way by a fresh breeze.)
        float amplitude = 0.23 * smoothstep(0.0, 12.0, windSpeed);
        float wavelength = 3.0 + windSpeed * 1.2;
        float pixel = dist * 0.0015;
        float windAngle = windSpeed > 0.1 ? atan(wind.y, wind.x) : 0.0;
        for (int i = 0; i < waves; i++)
        {
            float angle = windAngle + (float(i) * GoldenFraction - floor(float(i) * GoldenFraction) - 0.5) * 2.4;
            float fade = 1.0 - clamp(1.5 * pixel / wavelength, 0.0, 1.0);
            if (fade <= 0.0)
                break;
            slope += gerstnerSlope(vec2(cos(angle), sin(angle)), fade * amplitude, wavelength, world.xz, time);
            amplitude *= 0.82;
            wavelength *= 0.78;
        }

        first = -slope;
        second = first * first + vec2(0.002 + 0.003 * windSpeed);
        covariance = first.x * first.y;
    }

    // (Even calm water has a little roughness: the ripples finer than anything drawn.)
    second += vec2(0.0004);

    // (Rain's rings on it while it falls.)
    float rain = shadow.weather.z;
    if (rain > 0.0)
    {
        vec2 c = floor(world.xz * 3.0);
        vec2 f = fract(world.xz * 3.0) - 0.5;
        float age = fract(weatherHash(c) + shadow.weather.w * (0.6 + rain));
        float ring = sin((length(f) - age * 0.5) * 60.0) * (1.0 - age) * smoothstep(0.5, 0.0, abs(length(f) - age * 0.5) * 6.0);
        first += f * ring * 0.6 * rain;
    }

    vec3 tangentNormal = normalize(vec3(first, 1.0));
    vec3 n = normalize(vec3(first.x, 1.0, first.y));
    vec3 toEye = -view;
    vec3 pv = planar(toEye), pl = planar(sun);
    float fresnel = oceanFresnel(pv, tangentNormal, second);
    vec2 variance = max(second - first * first, vec2(0.0));
    s.normal = n;
    s.roughness = clamp(sqrt(0.5 * (variance.x + variance.y)) * 1.5, 0.03, 0.6);
    s.albedo = vec3(0.0);

    // (What it reflects: the world where the reflected ray finds it, else the sky; the sun's glitter; the lamps' glints.)
    vec3 mirror = reflect(view, n);
    mirror.y = abs(mirror.y);
    vec3 sky = skyReflection(mirror, s.roughness, sun);
    vec4 world_ = reflectionOf(vRelative, mirror, int(water.waves.w + 0.5));
    vec3 reflected = mix(sky, world_.rgb, world_.a) * fresnel;
    float glitter = oceanSpecular(pv, pl, tangentNormal, first, second, covariance);
    reflected += sunLight * glitter + shadeLocalLights(s, vRelative);

    // (What's under it, bent as it leaves the water, through clear shallows, lost colour by colour along its way through it; murky
    // water's own green-brown colour scattered up in its place, lit by the sun and sky.)
    vec2 bentUV = refractionUV(screen, view, n, gl_FragCoord.z);
    vec3 bottom = textureLod(picture, bentUV, 0.0).rgb;
    float path = max(length(placeAt(bentUV) - vRelative), 0.0);
    path = bentUV == screen ? under : min(path, under * 3.0 + 1.0);
    vec3 absorb = vec3(0.45, 0.22, 0.18);
    vec3 through = exp(-absorb * path);
    float clarity = (through.r + through.g + through.b) / 3.0;
    vec3 ambient = sunLight * max(sun.y, 0.0) + skyIrradiance(vec3(0.0, 1.0, 0.0));
    vec3 murk = vec3(0.025, 0.045, 0.04) * ambient * (1.0 - clarity);

    vec3 own = reflected + murk * (1.0 - fresnel);
    vec3 seen = bottom * through * (1.0 - fresnel);

    // (Its own light fogged for its distance; what's seen through it was fogged for its own already.)
    vec3 color = applyAir(applyFog(own, view, dist, pc.camera.y, sun), vRelative) + seen;
    outColor = vec4(mix(here, color, edge), 0.0);
}
