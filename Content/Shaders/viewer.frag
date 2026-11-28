#version 450
#include "paints.glsl"

// The model viewer (ModelView): each part in its paint (or, the track's own kinds, a colour near its texture's; or, Textured, its own
// texture, its holes left out), lit by a sun and a sky over a grey ground, both sides of a face alike (a model's faces needn't all wind
// one way); a lit lens glowing. The ground (category Ground) a grid of metres.

layout(location = 0) in vec3 vRelative;
layout(location = 1) in vec3 vNormal;
layout(location = 2) flat in vec2 vMaterial;
layout(location = 3) in vec2 vUv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 camera;
    vec4 sun;
} pc;

const int Painted = 5;
const int Ground = 6;
const int Textured = 7;
const int TexturedLit = 8;

// The track's own kinds, as their textures look: ballast, ties, plates, the rail's foot and its head.
const vec3 TrackColour[5] = vec3[](vec3(0.20, 0.18, 0.16), vec3(0.16, 0.10, 0.06), vec3(0.08, 0.07, 0.06), vec3(0.12, 0.09, 0.07), vec3(0.45, 0.45, 0.46));

void main()
{
    int category = int(vMaterial.x + 0.5);
    vec3 n = normalize(vNormal);
    vec3 view = normalize(-vRelative);
    if (dot(n, view) < 0.0)
        n = -n;

    vec3 albedo;
    float glow = 0.0;
    vec3 glowColour = vec3(0.0);
    if (category == Ground)
    {
        vec3 at = vRelative + pc.camera.xyz;
        vec2 cell = abs(fract(at.xz) - 0.5);
        float line = 1.0 - smoothstep(0.47, 0.49, max(cell.x, cell.y));
        albedo = mix(vec3(0.16), vec3(0.09), line);
    }
    else if (category == Painted)
    {
        int paint = paintOf(vMaterial.y);
        albedo = PaintColour[paint];
        if (paint >= SignalLens)
        {
            glow = 1.0;
            glowColour = SignalColour[paint - SignalLens];
        }
    }
    else if (category == Textured || category == TexturedLit)
    {
        vec4 texel = texture(albedoMap, vUv);
        if (texel.a < 0.5)
            discard;
        albedo = texel.rgb;
        if (category == TexturedLit)
        {
            glow = 1.0;
            glowColour = texel.rgb * 2.5;
        }
    }
    else
        albedo = TrackColour[clamp(category, 0, 4)];

    vec3 sun = normalize(pc.sun.xyz);
    float direct = max(dot(n, sun), 0.0);
    float sky = 0.5 + 0.5 * n.y;
    vec3 light = vec3(1.0, 0.96, 0.9) * direct * 2.2 + mix(vec3(0.10, 0.09, 0.08), vec3(0.32, 0.38, 0.48), sky);
    vec3 colour = albedo * light + glowColour * glow * 3.0;
    outColor = vec4(colour, 1.0);
}
