// What the weather does to every surface, and the light in the air in front of it (Weather, Atmospherics): include after
// shadows.glsl, whose set carries all of it. Snow lies where it's open to the sky (the map looking down: none under a bridge, a tree,
// a canopy or a train), on faces turned up enough to hold it, as deep as snow.glsl says; deep snow's own surface, burying what's under
// it, is snow_surface's, and this whitens what stands out of it. On track, trains running over it have swept it off the rails' heads
// and the ties' tops (the swept map). Wet darkens what soaks it up and makes everything glossier, with puddles on flat ground and rain's
// rings in them, and streaks running down the sides of trains.

#include "snow.glsl"

// Kinds of surface, for how snow and wet take to them (the ballast: the track's bed).
const float GroundKind = 0.0, TrackKind = 1.0, ModelKind = 2.0, VehicleKind = 3.0, PlantKind = 4.0, BallastKind = 5.0, RoadKind = 6.0;

// How many metres the snow's maps (KSA's snow) repeat over, finer and broader (the broader turned off the finer's grid).
const float SnowTile = 2.2, SnowTileBroad = 9.0;

// The snow's grain at a place (world metres), as a slope off the face it lies on (x east, y south): its normal map at two scales, the
// finer faded out where a pixel's too big to show it, the broader turned back from the way it was read. (Its maps' green points up
// their images, against the way z runs here.) dx, dy: how the place changes across the pixel (taken where every pixel runs, so the
// maps' mips are right inside the branches that read them).
vec2 snowGrain(vec2 world, float dist, vec2 dx, vec2 dy)
{
    vec2 fine = textureGrad(snowNormalMap, world / SnowTile, dx / SnowTile, dy / SnowTile).rg * 2.0 - 1.0;
    vec2 broad = textureGrad(snowNormalMap, DriftTurn * world / SnowTileBroad, DriftTurn * dx / SnowTileBroad, DriftTurn * dy / SnowTileBroad).rg * 2.0 - 1.0;
    return vec2(fine.x, -fine.y) * (1.0 - smoothstep(60.0, 250.0, dist)) * 0.8 + transpose(DriftTurn) * vec2(broad.x, -broad.y) * 0.6;
}

// How high the snow's grain stands at a place (0 its hollows to 1 its crests), at both scales; dx, dy as snowGrain's.
float snowGrainHeight(vec2 world, vec2 dx, vec2 dy)
{
    return textureGrad(snowHeightMap, world / SnowTile, dx / SnowTile, dy / SnowTile).r * 0.55
        + textureGrad(snowHeightMap, DriftTurn * world / SnowTileBroad, DriftTurn * dx / SnowTileBroad, DriftTurn * dy / SnowTileBroad).r * 0.45;
}

// Where snow thins out (amount: how much of it a surface takes, 0 to 1), how much of it covers it: left last in the snow's hollows
// (grainHeight), broken up (noise, about 0 to 1), no even fade.
float snowEdge(float amount, float grainHeight, float noise)
{
    return smoothstep(0.0, 0.2, amount * 1.5 - 0.5 + (grainHeight - 0.5) * 0.6 + (noise - 0.5) * 0.3);
}

// Snow over a surface, as much as covers it: snow's own face (face: the face it lies on with snow's grain and shape on it) for the
// surface's own bumps, gone under it; near white, a touch darker in its grain's hollows, sparkling where a crystal catches the light
// (sparkle, 0 or 1), packed where it's been plowed (packed: smoother, a little greyer), in shade in the cracks between its chunks (crack);
// the surface's own crevices filled.
void snowLook(inout Surface s, float cover, vec3 face, float grainHeight, float sparkle, float packed, float crack)
{
    s.normal = normalize(mix(s.normal, face, cover));
    vec3 snow = vec3(0.9, 0.92, 0.95) * mix(0.88, 1.0, grainHeight) * (1.0 - packed * 0.08) + sparkle * 0.6;
    s.albedo = mix(s.albedo, snow, cover);
    s.metallic = mix(s.metallic, 0.0, cover);
    s.roughness = mix(s.roughness, mix(0.75, 0.2, sparkle), cover);
    s.specular = mix(s.specular, 1.0, cover);
    s.occlusion = mix(s.occlusion, max(s.occlusion, 0.8) * mix(0.9, 1.0, grainHeight) * (1.0 - 0.45 * crack), cover);
}

// The snow on a surface and the surface made snowy and wet. relative: from the camera; world: its place in the world (for its noise,
// steady as the camera moves); kind: what it is; base: its own face's normal, without its texture's bumps (where snow covers it, its
// own texture's lost under the snow's). A rail vehicle's snow is its own (vehicle.frag: what it's packed with plowing, and on its roof),
// so here it's only wetted.
void weatherSurface(inout Surface s, vec3 relative, vec3 world, float kind, vec3 base)
{
    float depth = shadow.weather.x;
    float wetness = shadow.weather.y;
    if (depth <= 0.001 && wetness <= 0.01)
        return;
    float open = skyOpen(relative);
    float dist = length(relative);
    vec2 dx = dFdx(world.xz), dy = dFdy(world.xz);

    float cover = 0.0;
    if (depth > 0.001)
    {
        // (How much of it snow takes: up-facing faces hold it, steep ones shed it; a few centimetres whitens it.)
        // (A tree's boughs hold it in clumps on every twig turned even a little up, and on the lower boughs as well as the top, under
        // the boughs over them: the map looking down sees only the tree's top.)
        bool plant = kind == PlantKind;
        float held = plant ? smoothstep(0.15, 0.6, base.y) : smoothstep(0.5, 0.85, base.y);
        float amount = clamp(snowLying(world.xz) / 0.04, 0.0, 1.0) * held * (plant ? mix(0.55, 1.0, open) : open);
        bool lies = kind == GroundKind || kind == BallastKind;
        float swept = 0.0;
        if (lies || kind == TrackKind)
        {
            // (Swept by trains: the rails' heads bright and the ties' tops cleared; the snow round them is the snow surface's own, cut
            // by the plows.)
            swept = sweptAt(relative);
            if (kind == TrackKind)
                amount *= 1.0 - swept * (s.metallic > 0.5 ? 1.0 : 0.8);
        }
        if (kind == VehicleKind)
            amount = 0.0;
        // (A road's kept plowed (SnowField: its surface scraped clear), but never to the asphalt: a packed film's left on it, patchy, as the
        // blades ride over it; more where the snow field leaves more near the camera.)
        if (kind == RoadKind)
        {
            float film = 0.55 + 0.35 * weatherNoise(world.xz * 0.35);
            amount = max(clamp(snowFieldRead(relative.xz, shadow.snowArea).g / 0.04, 0.0, 1.0), film) * held * open;
        }

        float grainHeight = snowGrainHeight(world.xz, dx, dy);
        cover = snowEdge(amount, grainHeight, plant ? weatherNoise(world.xz * 2.2 + world.y * 1.3) : weatherNoise(world.xz * 0.7));
        if (cover > 0.0)
        {
            // (Its grain on the face it lies on; packed smoother where it's been plowed.)
            float packed = kind == RoadKind ? 1.0 : lies ? swept : 0.0;
            vec2 grain = snowGrain(world.xz, dist, dx, dy) * (1.0 - packed * 0.6);
            vec3 face = normalize(base + vec3(grain.x, 0.0, grain.y) * 0.35);
            snowLook(s, cover, face, grainHeight, 0.0, packed, 0.0);
        }
    }

    // (Wet: under cover it stays dry; snow over it hides it.)
    float wet = wetness * mix(open, 1.0, 0.15) * (1.0 - cover);
    if (wet <= 0.01)
        return;
    float porous = kind == GroundKind || kind == TrackKind ? 1.0 : kind == ModelKind ? 0.7 : kind == PlantKind ? 0.5 : 0.3;
    s.albedo *= mix(1.0, 0.55, wet * porous * (1.0 - s.metallic));
    s.roughness = mix(s.roughness, s.roughness * 0.3 + 0.04, wet);
    if ((kind == GroundKind || kind == TrackKind) && s.normal.y > 0.96)
    {
        // (Puddles in the flats, filling as it's wetter; rain's rings in them while it falls.)
        float pool = smoothstep(0.62, 0.72, weatherNoise(world.xz * 0.18) * 0.7 + weatherNoise(world.xz * 0.9) * 0.3 + wet * 0.3 - 0.25);
        if (pool > 0.0)
        {
            s.albedo *= mix(1.0, 0.5, pool);
            s.roughness = mix(s.roughness, 0.02, pool);
            vec3 n = vec3(0.0, 1.0, 0.0);
            float rain = shadow.weather.z;
            if (rain > 0.0)
            {
                vec2 c = floor(world.xz * 3.0);
                vec2 f = fract(world.xz * 3.0) - 0.5;
                float born = weatherHash(c) + shadow.weather.w * (0.6 + rain);
                float age = fract(born);
                float ring = sin((length(f) - age * 0.5) * 60.0) * (1.0 - age) * smoothstep(0.5, 0.0, abs(length(f) - age * 0.5) * 6.0);
                n = normalize(vec3(f.x * ring * 0.6 * rain, 1.0, f.y * ring * 0.6 * rain));
            }
            s.normal = normalize(mix(s.normal, n, pool));
        }
    }
    else if (kind == VehicleKind && abs(s.normal.y) < 0.45)
    {
        // (Streaks running down a train's sides: glossier where the water runs.)
        float streak = weatherNoise(vec2((world.x + world.z) * 9.0, world.y * 0.7 + shadow.weather.w * 0.25 * shadow.weather.z));
        s.roughness = mix(s.roughness, 0.03, smoothstep(0.55, 0.75, streak) * wet);
    }
}

// The light in the air between the eye and a point (relative to the camera) put over its colour: what scatters in, and what of it gets
// through (Atmospherics). Nothing where there's none.
vec3 applyAir(vec3 color, vec3 relative)
{
    if (shadow.air.w < 0.5)
        return color;
    float depth = dot(relative, shadow.forward.xyz);
    vec2 uv = gl_FragCoord.xy * shadow.screen.zw;
    float t = log(max(depth, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
    vec4 air = textureLod(airVolume, vec3(uv, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0);
    air = mix(vec4(0.0, 0.0, 0.0, 1.0), air, clamp(depth / shadow.air.x, 0.0, 1.0));
    return color * air.a + air.rgb;
}

// How much of what's at a point (relative to the camera) gets through the air to the eye (Atmospherics; 1 with it off).
float airThrough(vec3 relative)
{
    if (shadow.air.w < 0.5)
        return 1.0;
    float depth = dot(relative, shadow.forward.xyz);
    vec2 uv = gl_FragCoord.xy * shadow.screen.zw;
    float t = log(max(depth, shadow.air.x) / shadow.air.x) / log(shadow.air.y / shadow.air.x);
    float through = textureLod(airVolume, vec3(uv, clamp(t - 0.5 / shadow.air.z, 0.0, 1.0)), 0.0).a;
    return mix(1.0, through, clamp(depth / shadow.air.x, 0.0, 1.0));
}
