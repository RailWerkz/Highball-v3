using Highball.App;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Screens;

/// Settings: Graphics, for now. Every change applies at once (the ground's textures are got ready in the background and swapped in)
/// and is saved on the way out.
public sealed class SettingsScreen : MenuScreen
{
    public SettingsScreen() : base("GRAPHICS")
    {
        Menu.Look = MenuLook.Rows;
        var s = Settings.Current;
        Menu.Add(new MenuItem
        {
            Label = "Terrain textures",
            Value = () => World.GroundTextures.SizeName(Sizes[Index(s.TerrainTextures)]),
            OnChange = d => s.TerrainTextures = Sizes[Math.Clamp(Index(s.TerrainTextures) + d, 0, Sizes.Length - 1)],
        });
    }

    private static int[] Sizes => World.GroundTextures.Sizes;

    /// Where a size is among Sizes (2K if it's none of them).
    private static int Index(int size) => Array.IndexOf(Sizes, size) is var i and >= 0 ? i : Array.IndexOf(Sizes, 2048);

    protected override void Back()
    {
        Settings.Save();
        Game.Instance.Pop();
    }

    protected override (string Key, string Action)[] HintKeys() => [("LEFT/RIGHT", "Change"), ("ESC", "Back")];
}
