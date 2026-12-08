#version 450
#include "shadows.glsl"
#include "snow_mesh.glsl"

// Deep snow's surface into a shadow layer (SnowField.DrawCasters), as snow_surface.vert places it. Drawn before the frame's uniforms are
// written, so where the field lies is pushed.

layout(location = 0) in vec2 inGrid;

layout(push_constant) uniform Push
{
    mat4 light;     // relative to the camera to the layer's clip space
    vec4 corners01; // each level's north-west corner relative to the camera, two to a vector
    vec4 corners23;
    vec4 area;      // the snow field (shadow.snowArea's form)
    vec4 level;     // x: the field's level relative to the camera; y: how far out its surface is drawn
} pc;

void main()
{
    vec4 field;
    vec3 relative = snowVertex(inGrid, gl_InstanceIndex, pc.corners01, pc.corners23, pc.area, pc.level.x, pc.level.y, field);
    gl_Position = pc.light * vec4(relative, 1.0);
}
