// What every world shader shares (from v2's atmosphere.glsl and lighting.glsl): the sky and the light it gives (set 0, SkyLight),
// physically based shading of metal-roughness surfaces under the sun and the sky, the air between the eye and what it sees, and
// the picture fitted to the screen (v2's tonemap pass: exposure, the ACES curve, sRGB), there being no passes after the world.
//
// Light colours follow the game's convention: a light of colour C on a white surface facing it gives C, with no divide by pi. So
// the diffuse term is the albedo itself, and the specular term is multiplied by pi to match.

layout(set = 0, binding = 0) uniform SkyUniforms
{
    vec4 sunDirection;
    vec4 sunColor;
    vec4 zenith;
    vec4 horizon;
    vec4 ground;
    vec4 horizonTowardsSun;
    vec4 groundLit; // the light coming up off the ground round the camera
    vec4 look;      // x: exposure; y: how far the land's seen, metres (0: no limit)
} sky;

#define SunColor (sky.sunColor.rgb)
#define Zenith (sky.zenith.rgb)
#define Horizon (sky.horizon.rgb)
#define Ground (sky.ground.rgb)

const float Pi = 3.14159265;

vec3 analyticSky(vec3 dir, vec3 sun)
{
    float up = max(dir.y, 0.0);
    // The horizon's colour goes round the compass: at sunset, orange under the sun and dusky blue behind you.
    float flat2 = dot(dir.xz, dir.xz) * dot(sun.xz, sun.xz);
    float round = flat2 > 1e-6 ? dot(dir.xz, sun.xz) / sqrt(flat2) * 0.5 + 0.5 : 0.5;
    vec3 horizon = mix(Horizon, sky.horizonTowardsSun.rgb, round * round * round);

    vec3 color = mix(horizon, Zenith, 1.0 - pow(1.0 - up, 5.0));
    if (dir.y < 0.0)
        color = mix(horizon, Ground, clamp(-dir.y * 4.0, 0.0, 1.0));

    // Forward scattering round the sun, stronger low down where the light crosses more air.
    float mu = max(dot(dir, sun), 0.0);
    color += SunColor * (0.02 * pow(mu, 6.0) + 0.12 * pow(mu, 64.0)) * (0.5 + 0.5 * (1.0 - up));
    return color;
}

// How much air lies along a ray, as metres of it at sea level, for air that thins with this falloff.
float airAlong(vec3 dir, float dist, float eyeHeight, float falloff)
{
    float rise = dir.y * dist * falloff;
    float integral = abs(rise) > 1e-4 ? (1.0 - exp(-rise)) / rise : 1.0;
    return dist * exp(-falloff * max(eyeHeight, 0.0)) * integral;
}

// The colour of far air seen in a direction.
vec3 airHaze(vec3 dir, vec3 sun)
{
    return analyticSky(normalize(vec3(dir.x, max(dir.y, 0.0) * 0.5 + 0.02, dir.z)), sun);
}

// The air between the eye and a surface: blue is lost first and scattered in first, so distant land goes blue, then fades into the
// horizon's colour, and low in the valleys there's more.
vec3 applyFog(vec3 color, vec3 dir, float dist, float eyeHeight, vec3 sun)
{
    const vec3 Rayleigh = vec3(5.8e-6, 11.0e-6, 20.0e-6);
    const float Mie = 12e-6;
    const float Dust = 1.2;
    vec3 optical = Rayleigh * airAlong(dir, dist, eyeHeight, 1.0 / 8000.0) + vec3(Mie * airAlong(dir, dist, eyeHeight, 1.0 / 1200.0));
    vec3 through = exp(-optical * Dust);
    // Everything's gone into the haze by the view's limit, so nothing's seen to stop.
    if (sky.look.y > 0.0)
        through *= 1.0 - smoothstep(sky.look.y * 0.7, sky.look.y, dist);
    return mix(airHaze(dir, sun), color, through);
}

struct Surface
{
    vec3 albedo;
    float metallic;
    float roughness; // perceptual, 0..1
    vec3 normal;
    vec3 view;       // unit vector from the surface towards the camera
    float occlusion; // how much of the sky reaches it, from 0 in a crevice to 1 in the open
    float specular;  // how much of its highlights show: 1, or less on ground whose bumps hide them from the light
};

// Below this the highlight is smaller than a pixel can show and only sparkles.
const float MinRoughness = 0.045;

vec3 surfaceF0(Surface s)
{
    return mix(vec3(0.04), s.albedo, s.metallic);
}

vec3 fresnelSchlick(float cosine, vec3 f0)
{
    float k = 1.0 - cosine;
    float k2 = k * k;
    return f0 + (1.0 - f0) * k2 * k2 * k;
}

// One direct light: its unit direction from the surface and its colour there.
vec3 shadeLight(Surface s, vec3 light, vec3 color)
{
    float nl = dot(s.normal, light);
    if (nl <= 0.0)
        return vec3(0.0);

    vec3 h = normalize(light + s.view);
    float nv = max(dot(s.normal, s.view), 1e-3);
    float nh = max(dot(s.normal, h), 0.0);
    float vh = max(dot(s.view, h), 0.0);

    float a = max(s.roughness, MinRoughness);
    a *= a;
    float a2 = a * a;

    // GGX distribution, and the visibility term of Smith's height-correlated masking.
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float distribution = a2 / (Pi * d * d);
    float visibility = 0.5 / (nl * sqrt(nv * nv * (1.0 - a2) + a2) + nv * sqrt(nl * nl * (1.0 - a2) + a2));

    vec3 f = fresnelSchlick(vh, surfaceF0(s));
    vec3 specular = f * distribution * visibility * Pi * s.specular;
    vec3 diffuse = s.albedo * (1.0 - s.metallic) * (1.0 - f);
    return (diffuse + specular) * color * nl;
}

// Light arriving from the whole sky on a surface facing n, and up off the real ground beneath it.
vec3 skyIrradiance(vec3 n)
{
    return mix(sky.groundLit.rgb, Zenith * 0.9 + Horizon * 0.45, n.y * 0.5 + 0.5);
}

// The sky in a mirror direction, or the ground below the horizon, blurring as the surface gets rougher.
vec3 skyReflection(vec3 dir, float roughness, vec3 sun)
{
    vec3 sharp = analyticSky(dir, sun);
    sharp = mix(sharp, sky.groundLit.rgb, smoothstep(0.0, 0.06, -dir.y));
    return mix(sharp, skyIrradiance(dir), roughness * roughness);
}

// Karis's fit of the split-sum lookup: how much of the reflected sky a surface returns. x scales f0, y is added.
vec2 environmentBrdf(float roughness, float nv)
{
    vec4 r = roughness * vec4(-1.0, -0.0275, -0.572, 0.022) + vec4(1.0, 0.0425, 1.04, -0.04);
    float a = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
    return vec2(-1.04, 1.04) * a + r.zw;
}

// All the light from the sky: diffuse, and the reflection that metals get nearly all their look from.
vec3 shadeSky(Surface s, vec3 sun)
{
    float nv = max(dot(s.normal, s.view), 0.0);
    vec3 f0 = surfaceF0(s);
    vec2 brdf = environmentBrdf(s.roughness, nv);

    vec3 mirror = reflect(-s.view, s.normal);
    // Rough surfaces lean the reflection towards the normal, and it can't come from behind the surface.
    mirror = normalize(mix(mirror, s.normal, s.roughness * s.roughness));
    float horizon = clamp(1.0 + dot(mirror, s.normal), 0.0, 1.0);

    vec3 specular = skyReflection(mirror, s.roughness, sun) * (f0 * brdf.x + brdf.y) * horizon * horizon * s.specular;
    vec3 diffuse = skyIrradiance(s.normal) * s.albedo * (1.0 - s.metallic) * (1.0 - (f0 * brdf.x + brdf.y));
    return (diffuse + specular) * s.occlusion;
}

// The finished colour for the screen: exposed, through the ACES curve (Narkowicz's fit), sRGB-encoded.
vec4 display(vec3 color)
{
    color *= sky.look.x;
    color = clamp((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14), 0.0, 1.0);
    return vec4(mix(color * 12.92, 1.055 * pow(color, vec3(1.0 / 2.4)) - 0.055, step(0.0031308, color)), 1.0);
}
