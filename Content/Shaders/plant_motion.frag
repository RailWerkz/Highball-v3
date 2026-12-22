#version 450
// A plant's motion (Vegetation.Draw's motion pass: its models and impostors drawn again after their colour, writing no depth and no
// colour, only where they're what's seen): where the wind had this point of it last frame, from plant.vert or impostor.vert, written
// to MotionVectors' image for the temporal pass and frame generation; w minus its depth, so where a card's cut-out part let what's
// behind it show, the motion pass sees it isn't what's there and doesn't take it.
layout(early_fragment_tests) in;

layout(location = 10) in vec3 vBack;

layout(set = 5, binding = 0, rgba16f) uniform writeonly image2D motionOut;

void main()
{
    imageStore(motionOut, ivec2(gl_FragCoord.xy), vec4(vBack, -gl_FragCoord.z));
}
