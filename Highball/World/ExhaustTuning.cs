namespace Highball.World;

/// How the engines' exhaust behaves and looks (Exhaust, and Smoke's march): every number its plumes are made from, in one place.
/// Current is what's used; it starts as these defaults.
public sealed class ExhaustTuning
{
    /// What's used now.
    public static ExhaustTuning Current { get; set; } = new();

    // Black smoke: the turbo catching up with the fuel (seconds up, seconds down), how sharply fuel ahead of it smokes, how much
    // pulling hard at a crawl smokes, how thick black smoke is, and how much turbo lag rolls it into round billows.
    public float TurboSpool { get; set; } = 2.8f;
    public float TurboDrop { get; set; } = 0.7f;
    public float Rich { get; set; } = 3.5f;
    public float Lugging { get; set; } = 0.8f;
    public float BlackThickness { get; set; } = 16f;
    public float Billow { get; set; } = 0.6f;

    // The clean haze: how thick at idle, and how much more worked hard; how blue worked hard (0 none, 1 full).
    public float Haze { get; set; } = 0.04f;
    public float HazeWorked { get; set; } = 0.1f;
    public float Blue { get; set; } = 1f;

    // Flow: how fast it leaves the stack (m/s) at idle, more with revs, with black smoke and worked hard; how hard it rises (m/s)
    // likewise, with the stack's heat; how long that rise lasts (seconds); how hard the air slows it.
    public float Exit { get; set; } = 1.5f;
    public float ExitRevs { get; set; } = 3f;
    public float ExitBlack { get; set; } = 4f;
    public float ExitWorked { get; set; } = 6f;
    public float Lift { get; set; } = 0.6f;
    public float LiftBlack { get; set; } = 1.2f;
    public float LiftHeat { get; set; } = 0.8f;
    public float LiftWorked { get; set; } = 1.6f;
    public float RiseFade { get; set; } = 3f;
    public float Drag { get; set; } = 1.8f;
    public float MostPuffs { get; set; } = 25f;

    // Volume: how big a puff is leaving the stack (times the mouth), how fast it spreads (m/s^0.75), more with black smoke and worked hard.
    public float Size { get; set; } = 0.45f;
    public float Growth { get; set; } = 0.6f;
    public float GrowthBlack { get; set; } = 0.9f;
    public float GrowthWorked { get; set; } = 0.3f;

    // Fade: how long a puff lasts (seconds), more with black smoke and worked hard; how long its heat lasts (seconds) and how many times
    // longer worked hard; how fast under way (m/s) the smoke and the heat are mixed away to half.
    public float Life { get; set; } = 1.8f;
    public float LifeBlack { get; set; } = 2.8f;
    public float LifeWorked { get; set; } = 1.6f;
    public float HeatLife { get; set; } = 0.9f;
    public float HeatWorked { get; set; } = 1.5f;
    public float SmokeMixing { get; set; } = 18f;
    public float HeatMixing { get; set; } = 5f;

    // The shimmer: how strongly the hot air bends the light.
    public float Shimmer { get; set; } = 1f;

    // The colours (how much of what lights it each gives back): the grey haze, black soot, the blue haze.
    public float HazeR { get; set; } = 0.045f;
    public float HazeG { get; set; } = 0.043f;
    public float HazeB { get; set; } = 0.04f;
    public float SootR { get; set; } = 0.012f;
    public float SootG { get; set; } = 0.0105f;
    public float SootB { get; set; } = 0.009f;
    public float BlueR { get; set; } = 0.045f;
    public float BlueG { get; set; } = 0.06f;
    public float BlueB { get; set; } = 0.095f;
}
