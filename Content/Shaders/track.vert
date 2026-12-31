#version 450

// The track (TrackMesh): ballast, ties, plates and rails, a tile at a time; and the models built whole (model.frag). (Deep snow buries
// it under a surface of its own: snow_surface.)

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;
// Where a ground bed's ballast is across from its nearer toe (TrackMesh.ToeCode: on its code, under half), 0 its spill's outer edge to 1
// ToeReach up its side; track.frag reads it only there.
layout(location = 4) out float vToe;

layout(push_constant) uniform Push
{
    mat4 viewProjection; // camera at the origin
    vec4 offset;         // the tile's corner relative to the camera
    vec4 camera;         // camera position in world metres; w: a pixel, as an angle (cable.vert)
    vec4 sun;
    vec4 texOrigin;
} pc;

// A road's line (track.frag's Line): how wide it is (RoadSection.LineWidth: kept the same), and how many times that it's widened at most,
// so it's a pixel thick as it's seen till it's a few hundred metres off, and thins away from there.
const int Line = 9;
const float LineWidth = 0.12;
const float LineWidest = 4.0;

void main()
{
    vec3 relative = inPosition + pc.offset.xyz;
    if (int(inMaterial.x + 0.5) == Line)
    {
        // (Which way its left edge is: RoadSection.Across. Lifted as it's widened, clear of the road's fall to its edges.)
        float turn = fract(inMaterial.y * 16.0);
        if (turn < 0.48)
        {
            float angle = (turn - 0.05) / 0.4 * 6.2831853;
            vec3 across = vec3(cos(angle), 0.0, sin(angle));
            // (As wide as it's seen: flattened by the angle it's looked at from.)
            vec3 square = cross(relative, vec3(-across.z, 0.0, across.x));
            float seen = abs(dot(across, square)) / max(length(square), 1e-4);
            float wider = 0.5 * (clamp(length(relative) * pc.camera.w / max(seen, 0.05), LineWidth, LineWidth * LineWidest) - LineWidth);
            relative += across * wider * (1.0 - 2.0 * inUv.y);
            relative.y += wider * 0.05;
        }
    }
    vRelative = relative;
    vNormal = inNormal;
    vUv = inUv;
    vMaterial = inMaterial;
    // (A wood tie's built into a model: which worn one it is, as tie.vert's inShape, on its code as (it + 10) / 50.)
    float past = fract(inMaterial.x);
    vToe = int(inMaterial.x + 0.5) % 32 == 1 && past > 0.01 && past < 0.45 ? past * 50.0 - 10.0 : clamp(past / 0.45, 0.0, 1.0);
    // (Asphalt near its edge (Crossings.ByEdge): how near, below zero, -1 right on it.)
    if (int(inMaterial.x + 0.5) % 32 == 6 && past > 0.5)
        vToe = (past - 1.0) / 0.45;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
