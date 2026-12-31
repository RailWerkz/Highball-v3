// A yard's worked ground (a building's Ground| look: the coal yard's floor and its piles, one surface): six materials laid by its ground
// map, each where it stands tallest as they meet, as the terrain's are (terrain_ground.glsl's settle), hex tiled so no repeat shows, each
// at a second, broader scale too. Its materials are its look's, in this order: coal in lumps, fine coal, coal packed down, cinder, ash,
// ground machines run over (Content/Materials/Library/Yard: red how high each stands, green its roughness). The map (set 0): its colour's
// red how light it is there (a half: as its materials are), green how much of it there is (its edge, broken up into what's round it),
// blue how wet; its normals the ground's own shape finer than its mesh (ruts, furrows); its surface's red coal (dust to a half, packed,
// then loose), green ash, blue how much machines have run over it.
// Include after model.frag's sets.

#include "noise.glsl"
#include "hex.glsl"

const int YardLayers = 6;
const float YardSecond = 5.3;
const mat2 YardTurn = mat2(0.8, 0.6, -0.6, 0.8);

struct YardGround
{
    vec3 albedo;
    vec2 tilt;       // its normal's x and y, in its map's frame (y up the map)
    float roughness;
    float occlusion;
    float there;     // under a half: none of it here
};

float yardWorth(float tile, float pixel)
{
    return 1.0 - smoothstep(tile / 32.0, tile / 12.0, pixel);
}

vec4 yardHex(int map, Hex h)
{
    vec4 sum = vec4(0.0);
    float total = 0.0;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            sum += textureGrad(maps[nonuniformEXT(map)], h.uv[i], turned(h.turn[i], h.dx), turned(h.turn[i], h.dy)) * h.w[i];
            total += h.w[i];
        }
    return sum / total;
}

// A normal map's tilt, each read turned back into the map's frame (y up the map, against the way the place's y runs).
vec2 yardHexTilt(int map, Hex h)
{
    vec2 sum = vec2(0.0);
    float total = 0.0;
    for (int i = 0; i < 3; i++)
        if (h.w[i] > HexSkip)
        {
            vec2 n = textureGrad(maps[nonuniformEXT(map)], h.uv[i], turned(h.turn[i], h.dx), turned(h.turn[i], h.dy)).rg * 2.0 - 1.0;
            n.y = -n.y;
            vec2 cs = h.turn[i];
            sum += vec2(cs.x * n.x + cs.y * n.y, cs.y * n.x - cs.x * n.y) * h.w[i];
            total += h.w[i];
        }
    return sum / total;
}

// Its materials laid by how much of each there's to be (share), at a place: what they come to, before the map's own light and damp.
struct YardLaid
{
    vec3 albedo;
    vec2 tilt;
    float roughness;
    float high;
};

YardLaid yardLaid(vec2 place, vec2 dx, vec2 dy, float pixel, int first, float share[YardLayers])
{
    float height[YardLayers];
    float score[YardLayers];
    float rough[YardLayers];
    Hex hexes[YardLayers];
    float best = -10.0;
    for (int k = 0; k < YardLayers; k++)
    {
        score[k] = -10.0;
        height[k] = 0.5;
        rough[k] = 0.85;
        if (share[k] < 0.04)
            continue;
        int material = int(lists[first + k]);
        float tile = infos[material].metresMetal.x;
        float near = yardWorth(tile, pixel);
        hexes[k] = near > 0.0 ? hexAt(place / tile, vec2(0.0), dx / tile, dy / tile) : hexPlain(place / tile, dx / tile, dy / tile);
        if (infos[material].tintLoaded.w > 0.5)
        {
            vec2 surface = yardHex(material * 3 + 2, hexes[k]).rg;
            height[k] = mix(0.5, surface.r, near);
            rough[k] = surface.g;
        }
        score[k] = share[k] + (height[k] - 0.5) * 0.7;
        best = max(best, score[k]);
    }

    // (Hard-edged close up, where the lumps that make the edge are seen; softer as they shrink into a pixel.)
    float edge = mix(0.32, 0.6, smoothstep(0.01, 0.25, pixel));
    vec3 albedo = vec3(0.0);
    vec2 tilt = vec2(0.0);
    float roughness = 0.0, high = 0.0, total = 0.0;
    for (int k = 0; k < YardLayers; k++)
    {
        float w = max(score[k] - best + edge, 0.0);
        if (w <= 0.0)
            continue;
        int material = int(lists[first + k]);
        float tile = infos[material].metresMetal.x;
        vec3 average = vec3(0.1);
        vec3 c = average;
        bool loaded = infos[material].tintLoaded.w > 0.5;
        vec2 bump = vec2(0.0);
        if (loaded)
        {
            average = max(textureLod(maps[nonuniformEXT(material * 3)], vec2(0.5), 16.0).rgb, vec3(0.002));
            float near = yardWorth(tile, pixel);
            c = average;
            if (near > 0.0)
            {
                c = mix(average, yardHex(material * 3, hexes[k]).rgb, near);
                bump = yardHexTilt(material * 3 + 1, hexes[k]) * near;
            }
            float broad = tile * YardSecond;
            float far = yardWorth(broad, pixel);
            if (far > 0.0)
            {
                vec2 at = YardTurn * place / broad, ax = YardTurn * dx / broad, ay = YardTurn * dy / broad;
                c *= mix(vec3(1.0), textureGrad(maps[nonuniformEXT(material * 3)], at, ax, ay).rgb / average, 0.45 * far);
                vec2 n = textureGrad(maps[nonuniformEXT(material * 3 + 1)], at, ax, ay).rg * 2.0 - 1.0;
                n = vec2(n.x, -n.y) * YardTurn;
                bump += vec2(n.x, -n.y) * 0.35 * far;
            }
        }
        albedo += c * w;
        tilt += bump * w;
        roughness += rough[k] * w;
        high += height[k] * w;
        total += w;
    }
    return YardLaid(albedo / total, tilt / total, roughness / total, high / total);
}

// place: metres across the map; dx, dy: how it changes across the pixel; first: where its look's materials start in the list; colour,
// shape, mix_: the map read there.
YardGround yardGround(vec2 place, vec2 dx, vec2 dy, int first, vec3 colour, vec2 shape, vec3 mix_)
{
    float pixel = max(length(dx), length(dy));
    // (What the map says, wandering a little: its own texels are tens of centimetres.)
    float wander = fbm(place * 0.9, pixel * 0.9) - 0.5;
    float coal = clamp(mix_.r + wander * 0.22, 0.0, 1.0), ash = clamp(mix_.g - wander * 0.25, 0.0, 1.0), driven = mix_.b, wet = colour.b;

    float loose = smoothstep(0.66, 0.86, coal);
    float dust = smoothstep(0.25, 0.60, coal);
    float share[YardLayers];
    share[0] = loose * (1.0 - 0.8 * driven);
    share[1] = (1.0 - smoothstep(0.0, 0.24, abs(coal - 0.66))) * (1.0 - driven);
    share[2] = dust * (1.0 - loose) * (0.75 + 0.25 * driven);
    share[3] = (1.0 - dust) * (1.0 - ash) * (1.0 - 0.6 * driven);
    share[4] = (1.0 - dust) * ash * (1.0 - 0.5 * driven);
    share[5] = driven * (1.0 - 0.8 * dust);

    YardLaid laid = yardLaid(place, dx, dy, pixel, first, share);
    float high = laid.high;
    YardGround g;
    // (Coal dust over whatever lies there; how light the map has it; the wet dark and smooth, its hollows filling first.)
    vec3 albedo = laid.albedo * mix(1.0, 0.5, smoothstep(0.0, 0.45, coal) * (1.0 - dust)) * colour.r / 0.2140;
    float damp = smoothstep(0.08, 0.5, wet);
    float pool = smoothstep(0.62, 0.72, wet + (0.5 - high) * 0.12 + wander * 0.1);
    g.albedo = albedo * mix(1.0, 0.55, damp) * mix(1.0, 0.45, pool);
    g.tilt = (laid.tilt * 0.85 + shape) * (1.0 - pool);
    g.roughness = mix(laid.roughness * mix(1.0, 0.72, damp), 0.04, pool);
    g.occlusion = mix(mix(0.5, 1.0, smoothstep(0.05, 0.6, high)), 1.0, max(pool, smoothstep(0.05, 0.4, pixel)));
    g.there = colour.g + wander * 0.5 + (high - 0.5) * 0.25;
    return g;
}

// --- Pavement: the intermodal yard's (Tools/Buildings/intermodal_yard_ground.py), laid the same way by maps that hold other things. Its materials,
// in order: worn asphalt, dark asphalt (laid since), cracked asphalt, concrete slab, broken concrete, gravel. The map: its colour's red how light
// it is there, green how much of it there is, blue how rusty; its normals' red and green how far to the nearest joint or crack across it and along
// it (a quarter of a metre either way, the ground either side of one of the other sign, so a line's sharp however big the map's texels are); its surface's
// red concrete or asphalt, green how worn (new, worn, cracked, gravel), blue what's been left on it (rubber, oil, grease). It's flat.

// How much of a line this wide (metres, half of it) covers a pixel, d from its middle.
float yardLine(float d, float wide, float pixel)
{
    float soft = max(pixel * 0.75, 0.002);
    return (1.0 - smoothstep(wide - soft, wide + soft, abs(d))) * min(1.0, wide / soft);
}

YardGround pavedGround(vec2 place, vec2 dx, vec2 dy, int first, vec3 colour, vec2 lines, vec3 mix_)
{
    float pixel = max(length(dx), length(dy));
    float wander = fbm(place * 0.9, pixel * 0.9) - 0.5, fine = fbm(place * 7.0, pixel * 7.0) - 0.5;
    float concrete = smoothstep(0.4, 0.6, mix_.r), worn = clamp(mix_.g + wander * 0.16, 0.0, 1.0), left = mix_.b;
    float gravel = smoothstep(0.76, 0.90, worn);
    float cracked = smoothstep(0.42, 0.60, worn) * (1.0 - gravel);
    float dark = 1.0 - smoothstep(0.14, 0.30, worn);
    float share[YardLayers];
    share[0] = (1.0 - concrete) * (1.0 - gravel) * (1.0 - cracked) * (1.0 - dark);
    share[1] = (1.0 - concrete) * dark;
    share[2] = (1.0 - concrete) * cracked;
    share[3] = concrete * (1.0 - cracked) * (1.0 - gravel);
    share[4] = concrete * cracked;
    share[5] = gravel;
    YardLaid laid = yardLaid(place, dx, dy, pixel, first, share);
    // (Asphalt's grey: its texture's blocks, so near one shade, come out a little pink or green.)
    float grey = dot(laid.albedo, vec3(0.2126, 0.7152, 0.0722));
    vec3 albedo = mix(laid.albedo, grey * vec3(1.01, 1.0, 0.985), (1.0 - concrete) * (1.0 - gravel)) * colour.r / 0.2140;
    float rough = laid.roughness;

    // (Joints and cracks: concrete's straight and all there, asphalt's here and gone there, dirt in them and by them.)
    vec2 d = lines * 0.25;
    float some = mix(smoothstep(-0.10, 0.16, fbm(place * 0.13 + 7.0, pixel * 0.13) - 0.5), 1.0, concrete) * (1.0 - gravel);
    d += (1.0 - concrete) * fine * 0.05;
    float wide = mix(0.011 + 0.012 * wander, 0.008, concrete);
    float line = max(yardLine(d.x, wide, pixel), yardLine(d.y, wide, pixel)) * some;
    float beside = exp(-min(abs(d.x), abs(d.y)) * 22.0) * some * mix(0.22, 0.30, concrete) * (0.7 + fine);
    albedo *= (1.0 - 0.72 * line) * (1.0 - max(beside, 0.0));

    // (Rust in the grain; then the black: thin, a film over it, thick, it hides it, smoother, its edge broken by the grain.)
    float rust = clamp(colour.b * (1.0 + fine * 1.2), 0.0, 1.0);
    albedo = mix(albedo, dot(albedo, vec3(0.3333)) * vec3(1.05, 0.50, 0.24), rust * 0.8);
    float grain = fine * 0.55 + (0.5 - laid.high) * 0.25;
    float film = clamp(left * (1.0 + grain), 0.0, 1.0);
    float thick = smoothstep(0.52, 0.80, left + grain * 0.35);
    albedo = mix(albedo * (1.0 - 0.80 * film), vec3(0.016, 0.015, 0.014), thick * 0.88);
    rough = mix(rough * (1.0 - 0.14 * film), 0.42, thick * 0.8);

    YardGround g;
    g.albedo = albedo;
    g.tilt = laid.tilt * 0.8 * (1.0 - 0.5 * thick);
    g.roughness = rough;
    g.occlusion = mix(mix(0.6, 1.0, smoothstep(0.05, 0.6, laid.high)) * (1.0 - 0.5 * line), 1.0, smoothstep(0.05, 0.4, pixel));
    g.there = colour.g + wander * 0.3 + (laid.high - 0.5) * 0.25;
    return g;
}
