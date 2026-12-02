#version 450

// The selected vehicle's silhouette in the outline's mask: covered.

layout(location = 0) out vec4 outMask;

void main()
{
    outMask = vec4(1.0);
}
