#version 450
#include "shadows.glsl"
#include "snow_mesh.glsl"

// Deep snow's surface (SnowField, snow_mesh.glsl), a level of it each instance.

layout(location = 0) in vec2 inGrid;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vSnow;       // how deep the snow's drawn here, how much was thrown, how much is packed
layout(location = 2) flat out vec4 vInner; // the next level in's square (its north-west and south-east corners, relative to the camera)
layout(location = 3) flat out float vLevel;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 corners01;      // each level's north-west corner relative to the camera, two to a vector
    vec4 corners23;
    vec4 camera;         // camera position in world metres; w: its z wrapped (snow_surface.frag's crystals)
    vec4 sun;            // w: the camera's x wrapped
} pc;

void main()
{
    int level = gl_InstanceIndex;
    vec4 field;
    vec3 relative = snowVertex(inGrid, level, pc.corners01, pc.corners23, shadow.snowArea, shadow.snowLevel.x, shadow.snowLevel.y, field);
    vRelative = relative;
    vSnow = field.gba;
    vec2 inner = level > 0 ? levelCorner(level - 1, pc.corners01, pc.corners23) : vec2(0.0);
    float width = level > 0 ? MeshQuads * levelSpacing(level - 1) : 0.0;
    vInner = vec4(inner, inner + width);
    vLevel = float(level);
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
