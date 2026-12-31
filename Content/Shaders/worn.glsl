// Weathering grown over a painted part (model.frag: the drawbridges and turntables). How much there is at each corner is worked out as the
// model's made (Tools/Buildings/bascule.py: ledges, corners, under the deck); here it's broken up into rust, drips down the way water runs, and
// grime. Laid on the part's own texture, so it goes with it as it moves.

const float WornMetres[4] = float[4](3.0, 3.0, 3.0, 3.0);
// How far apart its rivets are (bridge_sets.py's RIVETS), metres.
const float WornRivets = 0.125;

// Noise that goes to its middle as it gets finer than the pixel.
float wornNoise(vec2 p, float footprint)
{
    float fade = 1.0 - smoothstep(0.3, 0.9, footprint);
    return fade <= 0.0 ? 0.5 : mix(0.5, noise(p), fade);
}

// much: how much, 0 to 1. code: its kind (0 steel, 1 riveted steel, 2 concrete, 3 timber and gratings; 4 more: level, so nothing runs down it),
// and over that which way's down on its texture, a share of a turn.
void wear(inout Surface s, vec2 uv, vec2 dx, vec2 dy, float much, float code)
{
    much = clamp(much, 0.0, 1.0);
    int kind = int(code);
    float turn = fract(code) * 6.2831853;
    bool level = kind > 3;
    kind &= 3;
    float metres = WornMetres[kind];
    vec2 place = uv * metres;
    float pixel = max(length(dx), length(dy)) * metres;
    vec2 down = vec2(cos(turn), sin(turn));
    float along = dot(place, down);
    float across = dot(place, vec2(-down.y, down.x));

    // (Turned off the texture's own way, and pushed about, so no lattice shows.)
    vec2 askew = mat2(0.80, 0.60, -0.60, 0.80) * place;
    float ragged = wornNoise(askew * 9.0, pixel * 9.0);
    askew += vec2(ragged - 0.5, 0.5 - ragged) * 0.16;
    float patches = 0.55 * wornNoise(askew * 2.6 + 31.0, pixel * 2.6) + 0.27 * wornNoise(mat2(0.6, 0.8, -0.8, 0.6) * askew * 5.7 + 17.0, pixel * 5.7) + 0.18 * ragged;
    float fine = wornNoise(askew * 41.0, pixel * 41.0);
    across += (ragged - 0.5) * 0.02;
    // (Drips: long down, narrow across, wide ones and thin ones.)
    float drips = level ? 0.5 : 0.45 * wornNoise(vec2(across * 9.0, along * 0.7), pixel * 9.0) + 0.55 * wornNoise(vec2(across * 34.0, along * 1.3 + 7.0), pixel * 34.0);

    if (kind < 2)
    {
        float rough = (patches - 0.5) * 1.5 + (drips - 0.5) * 0.7 + (fine - 0.5) * 0.3;
        // (Under some of the rivets, a short run.)
        if (kind == 1 && !level && pixel < 0.02)
        {
            float runs = 0.0;
            for (int k = 1; k <= 3; k++)
            {
                vec2 q = (place - down * (float(k) * 0.024)) / WornRivets;
                vec2 near = floor(q + 0.5);
                float wide = 1.0 - smoothstep(0.004, 0.012, length((q - near) * WornRivets));
                runs = max(runs, wide * (1.0 - float(k) * 0.24) * step(0.45, hash(ivec2(near))));
            }
            rough += runs * 0.5 * (1.0 - smoothstep(0.006, 0.02, pixel)) * smoothstep(0.1, 0.5, much);
        }

        float rust = smoothstep(0.52, 0.74, much + rough);
        // (Stained round it, before it's through the paint.)
        float stain = smoothstep(0.22, 0.62, much + rough * 0.9) * (1.0 - rust);
        vec3 metal = vec3(0.105, 0.040, 0.018);
        int material = int(lists[looks[int(-vMaterial.x + 0.5) - 1].x]);
        if (infos[material].tintLoaded.w > 0.5)
            metal = textureGrad(maps[nonuniformEXT(material * 3)], place * 0.7, dx * metres * 0.7, dy * metres * 0.7).rgb;
        // (Fresh and orange at its edges, dark and thick within.)
        metal *= mix(vec3(2.5, 1.9, 1.4), vec3(0.95), smoothstep(0.55, 0.95, much + rough)) * mix(0.7, 1.3, fine);
        s.albedo = mix(s.albedo, s.albedo * vec3(0.62, 0.45, 0.36), stain * 0.75);
        s.albedo = mix(s.albedo, metal, rust * 0.92);
        s.roughness = mix(s.roughness, 0.92, max(rust, stain * 0.5));
        s.metallic *= 1.0 - rust;
        // (Brake dust and soot, softer, everywhere it's sheltered.)
        float grime = clamp(much * 1.15 - 0.12 + (patches - 0.5) * 0.5, 0.0, 1.0);
        s.albedo *= mix(vec3(1.0), vec3(0.55, 0.50, 0.46), grime * 0.6);
        return;
    }

    // Concrete: dark runs where water comes down it, and dirt; timber and gratings the dirt alone.
    float grime = clamp(much * 0.9 - 0.12 + (patches - 0.5) * 0.7 + (drips - 0.5) * (kind == 2 ? 1.3 : 0.4) * smoothstep(0.05, 0.4, much), 0.0, 1.0);
    vec3 dirt = kind == 2 ? vec3(0.42, 0.38, 0.34) : vec3(0.36, 0.31, 0.27);
    s.albedo *= mix(vec3(1.0), dirt, grime * 0.85);
    if (kind == 2)
        s.albedo = mix(s.albedo, s.albedo * vec3(1.25, 0.78, 0.5), smoothstep(0.66, 0.86, much * 0.6 + drips * 0.5 + (patches - 0.5) * 0.4) * (level ? 0.0 : 0.45));
    s.roughness = mix(s.roughness, 0.95, grime * 0.6);
}
