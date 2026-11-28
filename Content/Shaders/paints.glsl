// What a painted model's parts are painted (TrackMesh.Paints, a part's name saying which): shared by the world's shaders and the
// model viewer's.

// The paints (TrackMesh.Paints: a part's name says which, its piece's number picks it): black iron, the yellow of a lever, a target's
// red and teal, a switch machine's grey, brass; concrete, galvanised steel, black, white, wood, green; a lamp's lens, which glows as
// the lamps come on; and a signal's lit lens, red, yellow or green, glowing day and night. Linear colour, roughness, how metallic.
const int Paints = 16;
const int Lens = 12;
const int SignalLens = 13;
const vec3 PaintColour[16] = vec3[](vec3(0.025, 0.025, 0.025), vec3(0.78, 0.52, 0.01), vec3(0.62, 0.025, 0.02), vec3(0.01, 0.40, 0.36),
    vec3(0.40, 0.42, 0.36), vec3(0.62, 0.45, 0.13), vec3(0.42, 0.41, 0.38), vec3(0.56, 0.57, 0.56), vec3(0.02, 0.02, 0.02),
    vec3(0.80, 0.80, 0.78), vec3(0.20, 0.13, 0.08), vec3(0.04, 0.22, 0.07), vec3(0.85, 0.85, 0.82),
    vec3(0.60, 0.04, 0.02), vec3(0.70, 0.45, 0.02), vec3(0.04, 0.55, 0.20));
const float PaintRough[16] = float[](0.6, 0.45, 0.4, 0.4, 0.45, 0.35, 0.9, 0.4, 0.5, 0.4, 0.8, 0.45, 0.15, 0.15, 0.15, 0.15);
const float PaintMetal[16] = float[](0.3, 0.0, 0.0, 0.0, 0.15, 0.9, 0.0, 0.85, 0.1, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0);
int paintOf(float seed)
{
    return clamp(int(seed * float(Paints)), 0, Paints - 1);
}

// A lit signal lens's light (red, yellow, green; how bright: atmosphere.glsl's SignalGlow).
const vec3 SignalColour[3] = vec3[](vec3(1.0, 0.07, 0.03), vec3(1.0, 0.62, 0.05), vec3(0.10, 1.0, 0.45));
