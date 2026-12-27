#version 450
// The glare and flare of a bright lamp facing the camera (flare.vert): a hot core, a halo spread by the fog and dust between (what of its
// light gets through scattered round it rather than lost), and with lens flare on a six-pointed starburst and soft ghosts.

#include "shadows.glsl"

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 place;
    vec4 light;
    vec4 screen;
} pc;

layout(location = 0) in vec2 vLocal;
layout(location = 1) flat in float vKind;
layout(location = 2) flat in float vShows;
layout(location = 3) flat in vec2 vLampUv;
layout(location = 4) flat in float vDistance;
layout(location = 5) flat in vec2 vApparent;

layout(location = 0) out vec4 outColor;

// How much of the lamp's light gets through the air to the eye (the light in the air: 1 with none).
float throughAir()
{
    if (shadow.air.w < 0.5)
        return 1.0;
    float t = log(max(vDistance, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
    float through = textureLod(airVolume, vec3(vLampUv, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0).a;
    return mix(1.0, through, clamp(vDistance / shadow.air.x, 0.0, 1.0));
}

void main()
{
    if (vShows <= 0.0)
        discard;
    float through = throughAir();
    float hazed = 1.0 - through;
    float r = length(vLocal);
    vec3 light = pc.light.rgb * vShows;
    vec3 colour;
    if (vKind < 0.5)
    {
        // (Its core and the halo the air spreads it into: the thicker the air, the less in the core and the wider and brighter the halo.)
        // (Never smaller than the lamp itself looks: near, its core's spread over the lens, as much light over more of the picture (no
        // pin-point twinkle in the middle of a lens seen close); its halo round it the same way.)
        // (Widths in the quad's measure; its usual size, scale, over what it's grown to.)
        float scale = vApparent.y;
        float width = max(scale / 30.0, vApparent.x);
        float spread = scale * scale / (900.0 * width * width);
        // (Its edge harder the bigger the lamp looks: near, it's the lens that's bright, not a soft ball round it.)
        float edge = mix(2.0, 6.0, smoothstep(1.0, 3.0, vApparent.x * 30.0 / scale));
        float core = exp(-pow(r / width, edge)) * spread * through;
        float usual = scale / sqrt(mix(60.0, 9.0, hazed));
        float haloWide = length(vec2(usual, vApparent.x));
        float halo = exp(-r * r / (haloWide * haloWide)) * (0.04 + 0.5 * hazed) * usual * usual / (haloWide * haloWide);
        float star = 0.0;
        if (pc.light.w > 0.5)
        {
            for (int k = 0; k < 3; k++)
            {
                float a = float(k) * 1.0471976 + 0.3;
                vec2 d = vec2(cos(a), sin(a));
                float along = abs(dot(vLocal, d)) / vApparent.y;
                float across = abs(dot(vLocal, vec2(-d.y, d.x))) / vApparent.y;
                star += exp(-across * 140.0) * exp(-along * 5.0);
            }
            star *= 0.08 * through;
        }
        // (All of it gone before the quad's edge.)
        colour = light * (core * 3.0 + halo + star) * (1.0 - smoothstep(0.5, 1.0, r));
    }
    else
    {
        // (A ghost: a soft disc with a brighter rim, a little tinted, faint.)
        float disc = smoothstep(1.0, 0.85, r) * (0.4 + 0.6 * smoothstep(0.6, 0.95, r));
        vec3 tint = vKind < 1.5 ? vec3(0.6, 0.8, 1.0) : vKind < 2.5 ? vec3(1.0, 0.75, 0.5) : vec3(0.7, 1.0, 0.7);
        colour = light * tint * disc * 0.004 * through;
    }

    outColor = vec4(colour, 1.0);
}
