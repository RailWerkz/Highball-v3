// Octahedral impostors: a tree baked once (ImpostorBaker) from Frames x Frames directions over the upper hemisphere (hemi-octahedral),
// each frame its colour, its coverage (as a distance to its edge), its normal and its depth, framed tight on the cylinder round the tree.
// A far tree is then one quad facing the camera that blends the three frames nearest the way it's seen (the corners of the triangle of
// frames round it, weighted as the way it's seen lies in it), each read through its own depth for parallax, so it has its real silhouette
// from any side and turns smoothly (after Brucks' octahedral impostors and KSA's: three frames, iterative parallax (Premecz 2006),
// coverage from a distance field so it stays sharp at every distance).
//
// Model space here is the tree's own (at a size of 1), turned as its instance is, the cylinder's centre at the origin.

// ImpostorBaker.FramePixels, FrameMargin and SdfTexels.
const float FramePixels = 192.0;
const float FrameMargin = 4.0;
const float SdfTexels = 16.0;

// How many frames each way: ImpostorBaker.Frames, or a detailed tree's FineFrames, told by half its height being less than nothing.
float framesOf(float halfHeight)
{
    return halfHeight < 0.0 ? 12.0 : 8.0;
}

// How much sharper than its footprint an impostor's read (a mip bias of about -0.5).
const float MipSharpen = 0.7;

// How much of a pixel's footprint an impostor's edge is soft over. Over all of it, an open crown (a pine's: twigs a texel wide, gaps between)
// comes out half there in most of its pixels once a pixel covers several texels, and dithers see-through; more so drawn at half the
// screen's size and built up. Over a quarter, each pixel's mostly there or not, as many as the crown covers.
const float EdgeSoft = 0.25;

// How far out an impostor's edge is taken, for each of its texels a pixel covers (up to 8 of them): an open crown's twigs, averaged with the
// gaps between them, come out a little thinner than its model's drawn as small.
const float EdgeOut = 0.1;

// A direction in the upper hemisphere and where it lands in the frames' square, -1 to 1 each way (hemi-octahedral).
vec2 hemiOctEncode(vec3 v)
{
    v.y = max(v.y, 0.0);
    vec3 a = abs(v);
    vec2 p = v.xz / (a.x + a.y + a.z);
    return vec2(p.x + p.y, p.x - p.y);
}

vec3 hemiOctDecode(vec2 g)
{
    vec2 p = vec2(g.x + g.y, g.x - g.y) * 0.5;
    return normalize(vec3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y));
}

// Which way, towards the viewer, a frame was baked from.
vec3 frameView(vec2 frame, float frames)
{
    return hemiOctDecode((frame + 0.5) / frames * 2.0 - 1.0);
}

// The frame's picture plane: right and up as it was baked (ImpostorBaker).
void frameBasis(vec3 view, out vec3 right, out vec3 up)
{
    right = normalize(cross(vec3(0.0, 1.0, 0.0), view));
    up = cross(view, right);
}

// How far the cylinder (radius r, half its height h, upright) reaches along a direction.
float cylinderReach(vec3 u, float r, float h)
{
    return h * abs(u.y) + r * sqrt(max(1.0 - u.y * u.y, 0.0));
}

// A frame's scale: how far the cylinder reaches across it, up it (both grown for its margin) and along its view.
vec3 frameScale(vec3 view, vec3 right, vec3 up, float r, float h)
{
    float grow = FramePixels / (FramePixels - 2.0 * FrameMargin);
    return vec3(cylinderReach(right, r, h) * grow, cylinderReach(up, r, h) * grow, cylinderReach(view, r, h));
}

// A point in model space and where it falls in the atlas in a frame.
vec2 frameUv(vec2 frame, float frames, vec3 p, vec3 right, vec3 up, vec3 scale)
{
    vec2 local = vec2(0.5 + 0.5 * dot(p, right) / scale.x, 0.5 - 0.5 * dot(p, up) / scale.y);
    return (frame + clamp(local, vec2(0.5 / FramePixels), vec2(1.0 - 0.5 / FramePixels))) / frames;
}

// The three frames an instance blends, seen from toViewer (model space), and their weights.
void impostorFrames(vec3 toViewer, float frames, out vec2 f0, out vec2 f1, out vec2 f2, out vec3 weights)
{
    vec2 cell = (hemiOctEncode(toViewer) * 0.5 + 0.5) * frames - 0.5;
    vec2 base = floor(cell);
    vec2 f = cell - base;
    if (f.x + f.y <= 1.0)
    {
        f0 = base;
        f1 = base + vec2(1.0, 0.0);
        f2 = base + vec2(0.0, 1.0);
        weights = vec3(1.0 - f.x - f.y, f.x, f.y);
    }
    else
    {
        f0 = base + vec2(1.0, 1.0);
        f1 = base + vec2(0.0, 1.0);
        f2 = base + vec2(1.0, 0.0);
        weights = vec3(f.x + f.y - 1.0, 1.0 - f.x, 1.0 - f.y);
    }
    f0 = clamp(f0, vec2(0.0), vec2(frames - 1.0));
    f1 = clamp(f1, vec2(0.0), vec2(frames - 1.0));
    f2 = clamp(f2, vec2(0.0), vec2(frames - 1.0));
}

// What one frame shows a pixel: its colour, its coverage, its normal (short where the leaves under it disagree) and where on the tree
// it is (model space).
struct FrameSample
{
    vec3 albedo;
    float coverage;
    vec3 normal;
    vec3 hit;
};

// The pixel's ray (o where it meets the quad, d its way, model space) through a frame: started on the frame's plane through the
// centre, then twice moved along the ray to as deep as the tree is under it (iterative parallax), and read there. footprint: how much
// of the model a pixel covers (model metres).
FrameSample sampleFrame(sampler2D albedoMap, sampler2D coverageMap, sampler2D normalMap, sampler2D depthMap, vec2 frame, float frames, vec3 o, vec3 d,
    float r, float h, float footprint)
{
    vec3 view = frameView(frame, frames);
    vec3 right, up;
    frameBasis(view, right, up);
    vec3 scale = frameScale(view, right, up, r, h);
    float along = min(dot(d, view), -0.05);
    float start = dot(o, view);

    // (How many of the atlas's texels a pixel covers, and the gradient it's read with, a little sharper than that.)
    float texels = footprint * 0.5 / min(scale.x, scale.y) * FramePixels;
    vec2 grad = vec2(texels / (frames * FramePixels) * MipSharpen, 0.0);

    float t = -start / along;
    vec2 uv = frameUv(frame, frames, o + d * t, right, up, scale);
    for (int i = 0; i < 2; i++)
    {
        float depth = (textureGrad(depthMap, uv, grad, grad.yx).r * 2.0 - 1.0) * scale.z;
        t = (depth - start) / along;
        uv = frameUv(frame, frames, o + d * t, right, up, scale);
    }

    FrameSample s;
    s.hit = o + d * t;
    s.albedo = textureGrad(albedoMap, uv, grad, grad.yx).rgb;
    s.normal = textureGrad(normalMap, uv, grad, grad.yx).rgb * 2.0 - 1.0;
    float edge = (textureGrad(coverageMap, uv, grad, grad.yx).r - 0.5) * 2.0 * SdfTexels;
    s.coverage = clamp((edge + EdgeOut * min(texels, 8.0)) / max(texels * EdgeSoft, 1.0) + 0.5, 0.0, 1.0);
    return s;
}

// A ray into model space: the instance's turn (turnOf: cos, sin) undone, and back.
vec3 intoModel(vec3 v, vec2 turn)
{
    return vec3(v.x * turn.x + v.z * turn.y, v.y, -v.x * turn.y + v.z * turn.x);
}

vec3 outOfModel(vec3 v, vec2 turn)
{
    return vec3(v.x * turn.x - v.z * turn.y, v.y, v.x * turn.y + v.z * turn.x);
}
