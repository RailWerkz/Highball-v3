// The waves on lakes and rivers as an FFT ocean (Water, WaterWaves), ported from KSA's (Content/Core/Shaders/Water/FFT): a JONSWAP
// spectrum for the wind (Horvath's "Empirical Directional Wave Spectra for Computer Graphics", 2015), evolved in time by the
// dispersion relation (Tessendorf), turned into heights, sideways displacements and their derivatives by inverse FFTs (Stockham, in
// shared memory), and from those each place's slopes, their squares and covariance (whose mips give the roughness at any distance:
// the Atlas talk, GDC 2019) and the Jacobian's parts for whitecaps (Dupuy and Bruneton, 2012). Three cascades, each its own size of
// tile across the world, each carrying only the waves too short for the next.

#define WaveCascades 3
const float WavePi = 3.14159265358979;

layout(push_constant) uniform WavePush
{
    int vertical;        // the FFT's pass: 0 along rows, 1 down columns
    int size;            // texels a side (a power of two, at most 256)
    float windSpeed;     // metres a second
    float windDirection; // radians (x east, y south: the way it blows)
    vec4 time;           // seconds, split in parts so each multiplies true in single precision
    float directionality; // how closely the waves follow the wind (0 every way alike, 1 the spectrum's own spreading)
    float fetch;         // how far the wind's blown over the water (metres)
    float depth;         // how deep the water is (metres)
    float gravity;
    vec4 cascades;       // xyz: each cascade's size (metres); w: how grown the waves are for the wind (0 glass to 1 the spectrum's own)
} wp;

layout(set = 0, binding = 0, rgba16f) uniform image2D spectra[WaveCascades];
layout(set = 0, binding = 1, rgba16f) uniform image2D displacements[WaveCascades];
layout(set = 0, binding = 2, rgba16f) uniform image2D derivatives[WaveCascades];
layout(set = 0, binding = 3, rgba16f) uniform image2D slopes[WaveCascades];
layout(set = 0, binding = 4, rgba16f) uniform image2D shading[WaveCascades];

float tanhSafe(float x)
{
    return x > 9.0 ? 1.0 : tanh(x);
}

// Angular frequency, with depth (Tessendorf).
float omegaOf(float k, float gravity, float depth)
{
    return sqrt(max(gravity * k * tanhSafe(k * depth), 0.0));
}

float omegaDerivative(float omega, float k, float gravity, float depth)
{
    float t = tanhSafe(k * depth);
    return gravity / (2.0 * max(omega, 1e-6)) * (t + k * depth * (1.0 - t * t));
}

// The wave vector of a texel: frequencies [-N/2, N/2 - 1].
vec2 waveVector(ivec2 coords, int size, float cascade)
{
    return 2.0 * WavePi * vec2(coords - size / 2) / cascade;
}

vec2 complexMul(vec2 a, vec2 b)
{
    return vec2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);
}

vec2 timesI(vec2 a)
{
    return vec2(-a.y, a.x);
}

// Two real signals packed in one complex number, to share one inverse FFT.
vec2 pack(vec2 a, vec2 b)
{
    return a + timesI(b);
}

// --- JONSWAP (KSA's JonswapSpectrum.glsl) ---

const float PeakGamma = 3.3;
const float SmallWaves = 0.01;

float peakOmega(float gravity, float fetch, float wind)
{
    return 2.0 * WavePi * 3.5 * pow(max(gravity * gravity / (wind * fetch), 0.0), 1.0 / 3.0);
}

float jonswapAlpha(float gravity, float fetch, float wind)
{
    return 0.076 * pow(max(wind * wind / (gravity * fetch), 0.0), 0.22);
}

float donelanBannerBeta(float omega, float peak)
{
    float r = omega / peak;
    if (r < 0.95)
        return 2.61 * pow(r, 1.3);
    if (r < 1.6)
        return 2.28 * pow(r, -1.3);
    return pow(10.0, -0.4 + 0.8393 * exp(-0.567 * log(r * r)));
}

float sech(float x)
{
    return 2.0 / (exp(x) + exp(-x));
}

float wrapAngle(float a)
{
    return a > WavePi ? a - 2.0 * WavePi : a < -WavePi ? a + 2.0 * WavePi : a;
}

// The amplitude of a wave vector's wave in a cascade whose frequencies are dk apart.
float jonswap(vec2 k, float dk)
{
    float kl = length(k);
    if (kl < 1e-6)
        return 0.0;
    float g = wp.gravity;
    float omega = omegaOf(kl, g, wp.depth);
    float peak = peakOmega(g, wp.fetch, wp.windSpeed);
    float alpha = jonswapAlpha(g, wp.fetch, wp.windSpeed);

    // (Pierson-Moskowitz, its peak enhanced, attenuated for depth (TMA).)
    float s = alpha * g * g / pow(omega, 5.0) * exp(-1.25 * pow(peak / omega, 4.0));
    float sigma = omega <= peak ? 0.07 : 0.09;
    s *= pow(PeakGamma, exp(-(omega - peak) * (omega - peak) / (2.0 * sigma * sigma * peak * peak)));
    float omegaH = omega * sqrt(wp.depth / g);
    s *= omegaH >= 2.0 ? 1.0 : omegaH <= 1.0 ? 0.5 * omegaH * omegaH : 1.0 - 0.5 * (2.0 - omegaH) * (2.0 - omegaH);

    // (Spread round the wind's way: Donelan-Banner, blended towards every way alike.)
    float theta = wrapAngle(atan(k.y, k.x) - wp.windDirection);
    float beta = donelanBannerBeta(omega, peak);
    float sh = sech(beta * theta);
    float spreading = beta / (2.0 * tanhSafe(beta * WavePi)) * sh * sh;
    s *= mix(1.0 / (2.0 * WavePi), spreading, wp.directionality);

    // (The smallest waves suppressed (Tessendorf), and KSA's fudge for longer, more natural waves.)
    s *= exp(-kl * kl * SmallWaves * SmallWaves) * 0.5;
    s *= omegaDerivative(omega, kl, g, wp.depth) / kl;
    return sqrt(max(2.0 * s, 0.0)) * dk * wp.cascades.w;
}
