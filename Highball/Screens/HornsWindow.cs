using System.Security;
using System.Text.RegularExpressions;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F6 in a game: the driven train's lead unit's horn and bell, at the left (LeftPanel), picked from every one there is (the Horns and Bells banks), searched by
/// name (every word searched for somewhere in it, spaces, underscores and dashes in either not counted: "ns k5lla" finds
/// "K5LLA NS 1041" and "K5LLA_NS_1073"); the first of each list its kind's own (Vehicle.xml Sounds). Each pick is the train's owner's command, so every player hears it
/// (as Run8 has each unit's own); its horn and bell keys (Horn, Bell) blow and ring it to hear it. Up and down step through the list shown; Save writes the horn
/// and bell it has now into its kind's Vehicle.xml (Sounds Horn and Bell: the repository's and the running game's), its own from then on
/// (every one of its kind, the next time the game's started).
public sealed partial class HornsWindow
{
    private readonly LeftPanel _panel = new();
    private bool _shown, _bells;
    private readonly ImInputString _search = new(64, ""u8);
    private IReadOnlyList<string>? _horns, _bellNames;

    public void Update()
    {
        if (Bindings.Pressed("Window.Horns"))
            Shown = !Shown;
    }

    /// Shown or put away (its key, or the menu bar's Train menu).
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            Sfx.Toggle();
        }
    }

    public void Draw(float2 size, Train? train, Action<Command> send, float top, float bottom)
    {
        if (!_panel.Update(ref _shown) || train is not { LeadUnit: >= 0 })
            return;
        var lead = train.LeadUnit;
        var car = train.Cars[lead];
        var about = car.RoadNumber.Length > 0 ? $"{VehicleWindow.NameOf(car)}, {car.Def.Name}" : car.Def.Name;
        if (_panel.Draw("##horns", size, top, bottom, _shown, "Horn & bell", about, page =>
        {
            _bells = page.Tabs("horntab", _bells ? 1 : 0, "Horn", "Bell") == 1;
            page.Box("hornsearch", _search, "Search");
            var words = _search.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w.Length > 0).ToArray();
            var names = _bells ? _bellNames ??= AudioEngine.EventNames("Bells", "event:/Bells/") : _horns ??= AudioEngine.EventNames("Horns", "event:/Horns/");
            var (chosen, own, tag) = _bells ? (car.Bell, car.Def.Sounds.Bell, Tag.Bell) : (car.Horn, car.Def.Sounds.Horn, Tag.Horn);

            // (What's listed, its own ("") first while nothing's searched for; up and down step to the one before or after what it has.)
            var shown = new List<string>();
            if (words.Length == 0)
                shown.Add("");
            shown.AddRange(names.Where(n => words.Length == 0 || Bare(n) is var bare && words.All(w => bare.Contains(w, StringComparison.Ordinal))));
            var step = !_shown ? 0 : (Keyboard.Pressed(ImGuiKey.DownArrow, true) ? 1 : 0) - (Keyboard.Pressed(ImGuiKey.UpArrow, true) ? 1 : 0);
            string? stepped = null;
            if (step != 0 && shown.Count > 0)
            {
                var at = shown.IndexOf(chosen);
                stepped = shown[at < 0 ? (step > 0 ? 0 : shown.Count - 1) : (at + step + shown.Count) % shown.Count];
                send(new TagCommand(train.Id, lead, tag, stepped));
                Sfx.Hover();
            }

            var (row, _) = page.List("hornlist", 400f, shown.Count, i => shown[i].Length == 0 ? own : shown[i], i => shown[i].Length == 0 ? "Its own" : "",
                shown.IndexOf(stepped ?? chosen), stepped is not null);
            if (row >= 0)
                send(new TagCommand(train.Id, lead, tag, shown[row]));
            if (page.Keys("hornsave", new KeyOf("Save as its own")) == 0)
                Save(car.Def, car.HornSound, car.BellSound);
        }))
            Shown = false;
    }

    /// A name or a word searched for as it's matched: lower case, with no spaces, underscores, dashes or dots.
    private static string Bare(string text) =>
        string.Concat(text.Where(c => c is not (' ' or '_' or '-' or '.'))).ToLowerInvariant();

    /// Its kind's Vehicle.xml given this horn and bell (Sounds Horn and Bell, the rest of the file as it is): the repository's copy and
    /// the one the game read, if that's another.
    private static void Save(VehicleDef def, string horn, string bell)
    {
        var running = Path.GetFullPath(def.File);
        var source = Path.GetFullPath(Path.Combine(ContentPath.SourceRoot, Path.GetRelativePath(ContentPath.Root, running)));
        foreach (var file in new[] { source, running }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(file))
                    continue;
                var text = File.ReadAllText(file);
                var sounds = SoundsTag().Match(text);
                if (!sounds.Success)
                {
                    Log.Warn($"Horn and bell not saved: {file} has no Sounds");
                    continue;
                }

                var tag = Attribute(Attribute(sounds.Value, "Horn", horn), "Bell", bell);
                File.WriteAllText(file, text[..sounds.Index] + tag + text[(sounds.Index + sounds.Length)..]);
                Log.Info($"Horn and bell saved for {def.Id}: Horn=\"{horn}\" Bell=\"{bell}\" ({file})");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Horn and bell not saved to {file}: {e.Message}");
            }
        }
    }

    /// A tag with an attribute set to a value: replaced if it's there, else added before its end.
    private static string Attribute(string tag, string name, string value)
    {
        var escaped = SecurityElement.Escape(value);
        var found = Regex.Match(tag, $@"\s{name}=""[^""]*""");
        if (found.Success)
            return tag[..found.Index] + $" {name}=\"{escaped}\"" + tag[(found.Index + found.Length)..];
        var end = tag.EndsWith("/>", StringComparison.Ordinal) ? tag.Length - 2 : tag.Length - 1;
        return tag[..end].TrimEnd() + $" {name}=\"{escaped}\" " + tag[end..];
    }

    [GeneratedRegex(@"<Sounds\b[^>]*>")]
    private static partial Regex SoundsTag();
}
