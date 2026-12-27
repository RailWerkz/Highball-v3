using System.Globalization;
using System.Text.Json;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace RailWerkz.UI;

/// A look for the whole interface, read from one JSON file: the colours every screen and window is drawn in, how round its corners
/// are and how much room it leaves. The game's own are in Content/UI/Themes; a player's own go in the user folder's Themes (the same
/// name there wins). Colours are "#RRGGBB" or "#RRGGBBAA"; any left out are worked out from the others, so a theme can be a few lines.
public sealed class Theme
{
    public const string DefaultName = "Dispatcher";

    public string Name { get; init; } = DefaultName;

    // Surfaces, darkest to lightest: behind everything, the panels, the bars round the edge (menu, tool row, status), buttons and
    // their hover, the fields typed into, hairlines, a window's title and a selected row or tab.
    public Rgba Background { get; init; }
    public Rgba Panel { get; init; }
    public Rgba Bar { get; init; }
    public Rgba Raised { get; init; }
    public Rgba RaisedHover { get; init; }
    public Rgba Field { get; init; }
    public Rgba Border { get; init; }
    public Rgba Title { get; init; }
    public Rgba Selection { get; init; }

    /// A key's lit edges (its top and left) and its shaded ones (its bottom and right): what stands up out of a panel, or, the other way
    /// round, is let into it; and what's let in deepest (a slider's slot, an unlit lamp).
    public Rgba BevelLight { get; init; }
    public Rgba BevelDark { get; init; }
    public Rgba Well { get; init; }

    // Text, three strengths.
    public Rgba Text { get; init; }
    public Rgba TextDim { get; init; }
    public Rgba TextFaint { get; init; }

    /// The one accent: the current tool or tab, the primary button, what's on, the selection's edge. Used sparingly.
    public Rgba Accent { get; init; }

    /// Text on the accent: worked out from the accent's lightness unless given.
    public Rgba OnAccent { get; init; }

    // State, named for the aspects: clear, approach, stop, and plain information.
    public Rgba Clear { get; init; }
    public Rgba Approach { get; init; }
    public Rgba Stop { get; init; }
    public Rgba Info { get; init; }

    /// Corner radius for everything (0, square, is the console look), and the hairline's width.
    public float Rounding { get; init; }
    public float BorderSize { get; init; } = 1f;

    /// Room: inside a window, inside a button or field, and between items.
    public float Pad { get; init; } = 8f;
    public float FramePad { get; init; } = 4f;
    public float Gap { get; init; } = 4f;

    /// The theme in use (Use), Dispatcher until one's chosen.
    public static Theme Current { get; private set; } = Builtin();

    /// Folders themes are read from, the user's last so theirs win.
    private static string GameFolder => ContentPath.Get(Path.Combine("UI", "Themes"));
    public static string UserFolder => Path.Combine(ContentPath.UserData, "Themes");

    /// Every theme there is, by name, the game's and the user's: looked for again at most every two seconds (a file dropped in shows).
    public static IReadOnlyList<string> Names()
    {
        if (_names is not null && Environment.TickCount64 - _namesAt < 2000)
            return _names;
        (_names, _namesAt) = (FindNames(), Environment.TickCount64);
        return _names;
    }

    private static IReadOnlyList<string>? _names;
    private static long _namesAt;

    private static IReadOnlyList<string> FindNames()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in (string[])[GameFolder, UserFolder])
        {
            if (!Directory.Exists(folder))
                continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                names.Add(Path.GetFileNameWithoutExtension(file));
        }

        if (names.Count == 0)
            names.Add(DefaultName);
        // (The default first, the rest in order.)
        var list = names.ToList();
        var at = list.FindIndex(n => n.Equals(DefaultName, StringComparison.OrdinalIgnoreCase));
        if (at > 0)
            (list[0], list[at]) = (list[at], list[0]);
        return list;
    }

    /// The theme of that name made current (Dispatcher's if it can't be read) and the interface repainted in it.
    public static void Use(string name)
    {
        Current = Load(name) ?? Load(DefaultName) ?? Builtin();
        Style.ApplyTheme(Current);
    }

    /// The theme of that name, read from the user's folder or the game's; null if neither has it or it won't read.
    public static Theme? Load(string name)
    {
        foreach (var folder in (string[])[UserFolder, GameFolder])
        {
            var path = Path.Combine(folder, name + ".json");
            if (!File.Exists(path))
                continue;
            try
            {
                return Parse(name, File.ReadAllText(path));
            }
            catch (Exception e) when (e is JsonException or FormatException or IOException)
            {
                Log.Warn($"Theme {name} won't read ({path}): {e.Message}");
            }
        }

        return null;
    }

    /// A theme from its JSON; colours left out are worked out from those given, from the Background, Text and Accent up.
    public static Theme Parse(string name, string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        Rgba? C(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? ParseColour(v.GetString()!) : null;
        float F(string key, float fallback) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

        var background = C("Background") ?? Rgba.Hex(0x070B14);
        var text = C("Text") ?? Rgba.Hex(0xE5EBF5);
        var accent = C("Accent") ?? Rgba.Hex(0xFF9F1C);
        var panel = C("Panel") ?? Rgba.Mix(background, text, 0.04f);
        var raised = C("Raised") ?? Rgba.Mix(panel, text, 0.08f);
        var dim = C("TextDim") ?? Rgba.Mix(text, background, 0.42f);
        var field = C("Field") ?? Rgba.Mix(panel, background, 0.6f);
        var border = C("Border") ?? Rgba.Mix(panel, text, 0.2f);
        // (The border as it looks on a panel, where it's seen through.)
        var edge = Rgba.Lerp(panel, border, border.A).WithAlpha(1f);
        var light = panel.R * 0.299f + panel.G * 0.587f + panel.B * 0.114f > 0.5f;
        return new Theme
        {
            Name = name,
            Background = background,
            Panel = panel,
            Bar = C("Bar") ?? Rgba.Mix(background, panel, 0.5f),
            Raised = raised,
            RaisedHover = C("RaisedHover") ?? Rgba.Mix(raised, text, 0.08f),
            Field = field,
            Border = border,
            BevelLight = C("BevelLight") ?? (light ? Rgba.White : Rgba.Lerp(edge, text, 0.09f)),
            BevelDark = C("BevelDark") ?? (light ? Rgba.Lerp(edge, text, 0.12f) : Rgba.Lerp(background, Rgba.Black, 0.55f).WithAlpha(1f)),
            Well = C("Well") ?? (light ? Rgba.Lerp(background, text, 0.1f) : Rgba.Lerp(field, Rgba.Black, 0.25f).WithAlpha(1f)),
            Title = C("Title") ?? Rgba.Mix(panel, accent, 0.1f),
            Selection = C("Selection") ?? Rgba.Mix(raised, accent, 0.25f),
            Text = text,
            TextDim = dim,
            TextFaint = C("TextFaint") ?? Rgba.Mix(dim, background, 0.4f),
            Accent = accent,
            OnAccent = C("OnAccent") ?? (accent.R * 0.299f + accent.G * 0.587f + accent.B * 0.114f > 0.55f ? Rgba.Hex(0x0B0D12) : Rgba.White),
            Clear = C("Clear") ?? Rgba.Hex(0x3DDC97),
            Approach = C("Approach") ?? Rgba.Hex(0xFFC14D),
            Stop = C("Stop") ?? Rgba.Hex(0xFF5A5F),
            Info = C("Info") ?? Rgba.Hex(0x6CB8FF),
            Rounding = F("Rounding", 0f),
            BorderSize = F("BorderSize", 1f),
            Pad = F("Pad", 8f),
            FramePad = F("FramePad", 4f),
            Gap = F("Gap", 4f),
        };
    }

    /// "#RRGGBB" or "#RRGGBBAA" (the # optional).
    public static Rgba ParseColour(string s)
    {
        var hex = s.Trim().TrimStart('#');
        if (hex.Length is not (6 or 8) || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            throw new FormatException($"\"{s}\" isn't a colour (#RRGGBB or #RRGGBBAA)");
        return hex.Length == 6 ? Rgba.Hex(v) : Rgba.Hex(v >> 8, (v & 0xFF) / 255f);
    }

    /// Dispatcher, as it is with no files at all.
    private static Theme Builtin() => Parse(DefaultName, "{}");
}
