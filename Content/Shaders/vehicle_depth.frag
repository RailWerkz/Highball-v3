#version 450

// Rail vehicles' depth (VehicleMeshes, vehicle.vert), drawn before their colour: their holes (alpha under a half) left out, as
// vehicle.frag leaves them. The colour pass then draws only what's nearest, so only the surface seen writes where it was last frame
// (MotionVectors), never a part behind it drawn after.

layout(location = 2) in vec2 vUv;

layout(set = 0, binding = 0) uniform sampler2D albedoMap;

void main()
{
    if (texture(albedoMap, vUv).a < 0.5)
        discard;
}
