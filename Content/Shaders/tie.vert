#version 450
#extension GL_GOOGLE_include_directive : require
#include "ties.glsl"

// The track's ties (TrackMeshes.DrawTies): one tie (with its plates, near), timber or plate drawn for each TieInstance, turned to the
// way it lies and stretched across as it's to be (a timber's length, a wide plate's width), its grain stretched with it; shaded by
// track.frag as the rest of the track is.

layout(location = 0) in vec3 inPosition; // the model's: across x, up y (its top at 0), along z
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv;
layout(location = 3) in vec2 inMaterial;
layout(location = 4) in vec4 inTopSeed;  // the instance's: where its top's middle is, and the number that picks its variant
layout(location = 5) in vec2 inDirection; // the way it's turned to (x east, z south)
layout(location = 6) in vec2 inStretch;   // how much it's stretched across, and how far it's rolled (the sine; plus: its right end up)
layout(location = 9) in float inShape;    // which worn wood tie it is, below zero a timber; 0 for anything else (TieInstance.Shape)
layout(location = 10) in float inAnchored; // 1 where its rails have anchors against it (TieInstance.Anchored)
layout(location = 7) in vec2 inLooks;     // its tie's look and its plates' (MaterialLibrary), 0 for their own

layout(location = 0) out vec3 vRelative;
layout(location = 1) out vec3 vNormal;
layout(location = 2) out vec2 vUv;
layout(location = 3) flat out vec2 vMaterial;
layout(location = 4) out float vToe; // (track.frag's: a tie's, its inShape)

layout(push_constant) uniform Push
{
    mat4 viewProjection;
    vec4 offset; // the tile's corner relative to the camera; w how far from it the fastenings are drawn in full
    vec4 camera;
    vec4 sun;
    vec4 texOrigin;
} pc;

void main()
{
    // (Across, up and along, turned without mirroring, so its triangles keep their winding.)
    // (Rolled with canted track: across tipped, its left end down as its right comes up, and up tipped with it.)
    vec3 along = vec3(inDirection.x, 0.0, inDirection.y);
    float rollSin = inStretch.y, rollCos = sqrt(max(1.0 - rollSin * rollSin, 0.0));
    vec3 flatAcross = vec3(inDirection.y, 0.0, -inDirection.x);
    vec3 across = flatAcross * rollCos - vec3(0.0, rollSin, 0.0);
    vec3 up = vec3(0.0, rollCos, 0.0) + flatAcross * rollSin;
    int code = int(inMaterial.x + 0.5);
    int piece = code == 2 ? pieceOf(inMaterial.x) : 0;
    vec3 at = code == 1 ? tieLies(inPosition, inShape, inTopSeed.w) : pieceLies(inPosition, piece, inShape, inTopSeed.w, inAnchored, length(pc.offset.xyz + inTopSeed.xyz), pc.offset.w);
    vec3 relative = pc.offset.xyz + inTopSeed.xyz + across * (at.x * inStretch.x) + up * at.y + along * at.z;
    vRelative = relative;
    vNormal = across * inNormal.x + up * inNormal.y + along * inNormal.z;
    // (Its texture in metres along its length (TrackMesh.BoxUv: u is across on every face but its ends), stretched as it is.)
    vUv = abs(inNormal.x) < 0.5 ? vec2(inUv.x * inStretch.x, inUv.y) : inUv;
    // (A tie's and a plate's look the instance's, where the model's part has none of its own: track.frag's Sleepers and BasePlate.)
    float look = code == 1 ? inLooks.x : code == 2 ? inLooks.y : 0.0;
    vMaterial = vec2(inMaterial.x + 32.0 * look, inMaterial.y > 0.0 ? inMaterial.y : inTopSeed.w);
    vToe = code == 1 ? inShape : code == 2 ? float(piece % SimplePieces) : 1.0;
    gl_Position = pc.viewProjection * vec4(relative, 1.0);
}
