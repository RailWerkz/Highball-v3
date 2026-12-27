#version 450
#include "shadows.glsl"
#include "cover.glsl"

// A bridge's deck drawn as ground (DeckTops), as terrain.vert draws that, its paint in its corners. Deep snow near the camera is a surface of its own over it (snow_surface); out past where that's
// drawn, the ground's raised by the snow lying on it instead (from where the surface fades out, so the two meet), but not where it's
// sheltered, too steep to hold it, or water (a lake's bed stays under its surface). With no snow field yet, everywhere.

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec4 inPaint[4]; // how much of each material (DeckShares)

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec4 vPaint[4];

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the patch's origin relative to the camera
    vec4 camera;         // camera position in world metres
    vec4 sun;
} pc;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    float depth = shadow.weather.x;
    if (depth > 0.001)
    {
        float reach = shadow.snowArea.w > 0.0 ? shadow.snowLevel.y : 0.0;
        float beyond = reach > 0.0 ? smoothstep(reach - 40.0, reach, length(relative.xz)) : 1.0;
        if (beyond > 0.0)
        {
            vec3 world = relative + pc.camera.xyz;
            vec4 cover, materials;
            groundAt(world.xz, cover, materials);
            float held = smoothstep(0.45, 0.8, inNormal.y);
            relative.y += depth * beyond * held * skyOpen(relative) * (1.0 - smoothstep(0.2, 0.6, materials.z));
        }
    }
    vRelative = relative;
    vNormal = inNormal;
    vPaint = inPaint;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
