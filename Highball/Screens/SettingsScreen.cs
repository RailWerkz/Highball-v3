using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Settings: Graphics. Every change applies at once (the ground's textures are got ready in the background and swapped in)
/// and is saved on the way out.
public sealed class SettingsScreen : MenuScreen
{
    public SettingsScreen() : base("GRAPHICS")
    {
        Menu.Look = MenuLook.Rows;
        var s = Settings.Current;
        Menu.Add(new MenuItem
        {
            Label = "View distance",
            Value = () => Distance(s.ViewDistance),
            Meter = () => (s.ViewDistance - MetersPerMile) / (MaxViewDistance - MetersPerMile),
            OnChange = d => s.ViewDistance = StepDistance(s.ViewDistance, d),
        });
        Menu.Add(new MenuItem
        {
            Label = "Terrain textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TerrainTextures)]),
            OnChange = d => s.TerrainTextures = Sizes[Math.Clamp(Index(s.TerrainTextures) + d, 0, Sizes.Length - 1)],
        });
        // (How much of the picture's size the world's drawn at, temporal anti-aliasing building the rest: WorldRenderer.WorldSize.)
        Menu.Add(new MenuItem
        {
            Label = "Render resolution",
            Value = () => $"{s.RenderScale * 100f:0}%",
            Meter = () => (s.RenderScale - MinRenderScale) / (1f - MinRenderScale),
            OnChange = d => s.RenderScale = StepRenderScale(s.RenderScale, d),
            SeparatorAfter = true,
        });

        // The picture's look: the curve that fits it to the screen, its grade, and how bright it's exposed.
        Menu.Add(new MenuItem
        {
            Label = "Tonemapper",
            Value = () => World.Tonemapper.Find(s.Tonemapper).Label.ToUpperInvariant(),
            OnChange = d => s.Tonemapper = Next(World.Tonemapper.All, World.Tonemapper.Find(s.Tonemapper), d).Id,
        });
        Menu.Add(new MenuItem
        {
            Label = "Color grade",
            Value = () => World.ColorGrade.Find(s.ColorGrade).Label.ToUpperInvariant(),
            OnChange = d => s.ColorGrade = Next(World.ColorGrade.All, World.ColorGrade.Find(s.ColorGrade), d).Id,
        });
        Menu.Add(new MenuItem { Label = "Auto exposure", Value = () => s.AutoExposure ? "ON" : "OFF", OnChange = _ => s.AutoExposure = !s.AutoExposure });
        Menu.Add(new MenuItem
        {
            Label = "Exposure",
            Value = () => $"{s.Exposure:0.00}",
            Meter = () => (s.Exposure - 0.1f) / 3.9f,
            OnChange = d => s.Exposure = MathF.Round(Math.Clamp(s.Exposure + d * 0.05f, 0.1f, 4f), 2),
        });
    }

    /// The next (or previous) of a list after one, round from the end to the start.
    private static T Next<T>(IReadOnlyList<T> all, T current, int direction)
    {
        var at = 0;
        for (var i = 0; i < all.Count; i++)
            if (EqualityComparer<T>.Default.Equals(all[i], current))
                at = i;
        return all[(at + direction + all.Count) % all.Count];
    }

    private static int[] Sizes => World.GroundTextures.Sizes;

    /// The least of the picture the world's drawn at, and the steps it goes in.
    public const float MinRenderScale = 0.5f;

    public static float StepRenderScale(float scale, int direction) => MathF.Round(Math.Clamp(scale + direction * 0.05f, MinRenderScale, 1f), 2);

    private const float MetersPerMile = (float)Units.MetresPerMile;
    private static bool Imperial => Units.Imperial;

    /// A distance in whole miles or kilometres, as the Units setting has it.
    private static string Distance(float meters) => Imperial ? $"{meters / MetersPerMile:0} MI" : $"{meters / 1000f:0} KM";

    /// As far as the view can reach: 25 miles.
    private const float MaxViewDistance = 25f * MetersPerMile;

    /// The next whole mile (1 to 25) or kilometre (2 to 40) up or down.
    private static float StepDistance(float meters, int direction) => Imperial
        ? Math.Clamp(MathF.Round(meters / MetersPerMile) + direction, 1f, 25f) * MetersPerMile
        : Math.Clamp(MathF.Round(meters / 1000f) + direction, 2f, 40f) * 1000f;

    /// Where a size is among Sizes (2K if it's none of them).
    private static int Index(int size) => Array.IndexOf(Sizes, size) is var i and >= 0 ? i : Array.IndexOf(Sizes, 2048);

    protected override void Back()
    {
        Settings.Save();
        Game.Instance.Pop();
    }

    protected override (string Key, string Action)[] HintKeys() => [("LEFT/RIGHT", "Change"), ("ESC", "Back")];
}
