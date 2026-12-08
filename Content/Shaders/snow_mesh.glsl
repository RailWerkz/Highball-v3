// Deep snow's surface (SnowField), as its vertices are placed: a grid of MeshQuads x MeshQuads quads drawn once for each of four
// levels (the instance), each twice as coarse and twice as wide as the one inside it (0.25 m to 2 m between vertices), each kept on its
// own grid's even lines as the camera moves (its corner given, relative to the camera), so nothing swims. Towards a level's edge its odd
// vertices slide onto their even neighbours (as the next level out has them), so where two levels meet they're the same line and leave
// no crack; the finer one's square is cut out of the coarser where it's drawn (snow_surface.frag). Each vertex stands at the snow
// field's top; out past where the surface is drawn the snow's depth fades to nothing, the ground raised to meet it from there
// (terrain.vert). Include after shadows.glsl.
#ifndef SNOW_MESH_GLSL
#define SNOW_MESH_GLSL

const float MeshQuads = 256.0;
const float FinestSpacing = 0.25;
const float SurfaceFade = 40.0;

// A level's metres between vertices.
float levelSpacing(int level)
{
    return FinestSpacing * exp2(float(level));
}

// A level's north-west corner relative to the camera, from the four packed two to a vector.
vec2 levelCorner(int level, vec4 corners01, vec4 corners23)
{
    return level == 0 ? corners01.xy : level == 1 ? corners01.zw : level == 2 ? corners23.xy : corners23.zw;
}

// Where a vertex of the grid (grid: its column and row) stands for a level (relative to the camera), the snow field (where area says)
// there, faded with distance (its g how deep the snow is drawn, its r its top over the level), with the field's level (relative to the
// camera) and how far out the surface is drawn.
vec3 snowVertex(vec2 grid, int level, vec4 corners01, vec4 corners23, vec4 area, float fieldLevel, float reach, out vec4 field)
{
    float s = levelSpacing(level);
    vec2 corner = levelCorner(level, corners01, corners23);
    vec2 p = corner + grid * s;
    float halfWidth = MeshQuads * 0.5 * s;
    vec2 d = abs(p - (corner + halfWidth)) / halfWidth;
    float morph = level < 3 ? smoothstep(0.7, 0.95, max(d.x, d.y)) : 0.0;
    p -= mod(grid, 2.0) * s * morph;
    field = snowFieldRead(p, area);
    float fade = 1.0 - smoothstep(reach - SurfaceFade, reach, length(p));
    float ground = field.r - field.g;
    field.g *= fade;
    return vec3(p.x, ground + field.g + fieldLevel, p.y);
}

#endif
