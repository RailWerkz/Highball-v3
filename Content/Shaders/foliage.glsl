// The sun on leaves and grass (plant.frag, impostor.frag). Include after lighting.glsl.
//
// Leaves take the sun as any surface does on their normals (a crown's leaf cards face out of it, so its far side's in shade), and a
// little more comes through them where they're seen against the sun: a narrow glow round the way to it, nudged by the leaf's facing,
// with a faint floor, its colour the leaf's taken a little toward red (light through a leaf isn't as green), as the sun's shadowed
// (after Barré-Brisebois and Bouchard's fast translucency, GDC 2011).

// How tight the glow through a leaf is round the way to the sun, how strong, how much the leaf's facing moves it, and its faint
// floor.
const float ThroughPower = 3.5;
const float ThroughScale = 0.3;
const float ThroughDistortion = 0.05;
const float ThroughFloor = 0.01;

// What the light through a leaf keeps of each colour.
const vec3 ThroughTint = vec3(1.0, 0.8, 0.7);

// How much of the sun comes through a leaf to the eye.
float throughLeaf(Surface s, vec3 sun, float lets)
{
    vec3 bent = sun + s.normal * ThroughDistortion;
    return (pow(clamp(dot(s.view, -bent), 0.0, 1.0), ThroughPower) * ThroughScale + ThroughFloor) * lets;
}

// The sun's light on a leaf, its colour there (shadowed by the caller): as on any surface, and what comes through it seen against
// the sun (so much of it as the leaf lets through: thin, 1; KSA's leaves, by their thickness maps).
vec3 shadeFoliageSun(Surface s, vec3 sun, vec3 light, float lets)
{
    return shadeLight(s, sun, light) + s.albedo * ThroughTint * light * throughLeaf(s, sun, lets);
}

// The normal a leaf's sun shadow's looked up along: turned to the sun, so a leaf lit through from behind is shadowed as one facing it.
vec3 foliageShadowNormal(vec3 n, vec3 sun)
{
    return dot(n, sun) < 0.0 ? -n : n;
}
