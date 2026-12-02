#version 450

// The glow round the selected vehicle's silhouette (VehicleOutline), over the finished picture: where the mask (half the picture's size,
// read filtered) changes within a couple of pixels, a bright line; within a few, a softer one; a little further, a faint halo. It
// breathes slowly. A ghost's (a train being placed) is filled inside too, see-through.

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D mask;

layout(push_constant) uniform Push
{
    vec4 colour; // its colour (linear), and how strong
    vec4 params; // x: how bright it is now (the breathing), y: pixels per interface unit, zw: the picture's top-left corner (pixels)
    vec4 size;   // xy: one over the picture's size (pixels), z: how much of the colour fills the silhouette (a ghost's; else none)
} pc;

const int Around = 10;

// Whether the mask differs from here anywhere on a ring this many pixels out.
float ring(vec2 p, float here, float radius)
{
    float differs = 0.0;
    for (int i = 0; i < Around; i++)
    {
        float a = (float(i) + 0.5) * (6.2831853 / float(Around));
        differs = max(differs, abs(texture(mask, (p + vec2(cos(a), sin(a)) * radius) * pc.size.xy).r - here));
    }
    return differs;
}

void main()
{
    vec2 p = gl_FragCoord.xy - pc.params.zw;
    float here = texture(mask, p * pc.size.xy).r;
    float s = pc.params.y;

    float line = max(ring(p, here, max(0.8 * s, 1.0)), ring(p, here, max(1.6 * s, 1.5)));
    float soft = max(line, max(ring(p, here, 2.4 * s), ring(p, here, 3.2 * s)));
    float halo = max(soft, max(ring(p, here, 4.4 * s), ring(p, here, 5.6 * s)));
    float a = min((0.85 * line + 0.18 * soft + 0.07 * halo) * pc.params.x + here * pc.size.z, 1.0) * pc.colour.a;
    if (a <= 0.002)
        discard;
    // (Premultiplied over what's there: the blend is src + dst * srcAlpha, so alpha here is how much shows through.)
    outColor = vec4(pc.colour.rgb * a, 1.0 - a);
}
