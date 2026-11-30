#version 450
// The exhaust put over the world's picture (smoke_apply.comp worked it out at each pixel): where it changes anything, what it made in
// place of what's there (the blend keeps what's behind by the alpha: none of it); elsewhere left alone.

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D picture;

void main()
{
    vec4 made = texelFetch(picture, ivec2(gl_FragCoord.xy), 0);
    if (made.a <= 0.0)
        discard;
    outColor = vec4(made.rgb, 0.0);
}
