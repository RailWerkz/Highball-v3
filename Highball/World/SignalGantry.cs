namespace Highball.World;

/// A signal bridge's length: its arm let out a bay of its truss at a time from the shortest (SignalMeshes.GantryLength). SignalMeshes
/// lays the bridge out from the bridges' kit (its tower, its bays, its arm's end or second tower).
public static class SignalGantry
{
    /// How long the truss's bay is (metres), and how many its arm can be let out by: enough for eight tracks.
    public const double Bay = 1.475;
    public const int MostBays = 22;

    /// How many tracks a bridge has signals over for it to be a span, a tower at each end, not an L.
    public const int SpanFrom = 4;

    /// How many bays a bridge as long as this has been let out by.
    public static int BaysOf(double span) => Math.Clamp((int)Math.Round((span - SignalMeshes.GantryLength) / Bay), 0, MostBays);

    /// How long a bridge let out by so many bays is.
    public static double SpanOf(int bays) => SignalMeshes.GantryLength + bays * Bay;
}
