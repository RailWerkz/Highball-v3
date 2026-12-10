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

/// F6 in a game: the driven train's lead unit's horn and bell, picked from every one there is (the Horns and Bells banks), searched by
/// name (every word searched for somewhere in it, spaces, underscores and dashes in either not counted: "ns k5lla" finds
/// "K5LLA NS 1041" and "K5LLA_NS_1073"); the first of each list its kind's own (Vehicle.xml Sounds). Each pick is the train's owner's command, so every player hears it
/// (as Run8 has each unit's own); its horn and bell keys (Horn, Bell) blow and ring it to hear it. Up and down step through the list shown; Save writes the horn
/// and bell it has now into its kind's Vehicle.xml (Sounds Horn and Bell: the repository's and the running game's), its own from then on
/// (every one of its kind, the next time the game's started).
public sealed partial class HornsWindow
{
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

    public void Draw(float2 size, Train? train, Action<Command> send)
    {
        if (!_shown || train is not { LeadUnit: >= 0 })
            return;
        var lead = train.LeadUnit;
        var car = train.Cars[lead];
        var width = S(340f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.22f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin($"{car.Def.Name} horn and bell###horns", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var half = new float2((width - S(6f)) * 0.5f, 0f);
            if (Segment("Horn##horns", !_bells, half, Accent))
                _bells = false;
            ImGui.SameLine();
            if (Segment("Bell##horns", _bells, half, Accent))
                _bells = true;

            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##hornsearch"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
            var words = _search.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Bare).Where(w => w.Length > 0).ToArray();
            var names = _bells ? _bellNames ??= AudioEngine.EventNames("Bells", "event:/Bells/") : _horns ??= AudioEngine.EventNames("Horns", "event:/Horns/");
            var (chosen, own, tag) = _bells ? (car.Bell, car.Def.Sounds.Bell, Tag.Bell) : (car.Horn, car.Def.Sounds.Horn, Tag.Horn);

            // (What's listed, its own ("") first while nothing's searched for; up and down step to the one before or after what it has.)
            var shown = new List<string>();
            if (words.Length == 0)
                shown.Add("");
            shown.AddRange(names.Where(n => words.Length == 0 || Bare(n) is var bare && words.All(w => bare.Contains(w, StringComparison.Ordinal))));
            var step = (Keyboard.Pressed(ImGuiKey.DownArrow, true) ? 1 : 0) - (Keyboard.Pressed(ImGuiKey.UpArrow, true) ? 1 : 0);
            string? stepped = null;
            if (step != 0 && shown.Count > 0)
            {
                var at = shown.IndexOf(chosen);
                stepped = shown[at < 0 ? (step > 0 ? 0 : shown.Count - 1) : (at + step + shown.Count) % shown.Count];
                send(new TagCommand(train.Id, lead, tag, stepped));
                Sfx.Hover();
            }

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            if (ImGui.BeginChild("##hornlist", new float2(width, S(360f)), ImGuiChildFlags.Borders))
            {
                foreach (var name in shown)
                {
                    var picked = (stepped ?? chosen) == name;
                    if (ImGui.Selectable(name.Length == 0 ? $"{own} (its own)##own" : $"{name}##{name}", picked))
                        send(new TagCommand(train.Id, lead, tag, name));
                    if (picked && stepped is not null)
                        ImGui.SetScrollHereY(0.5f);
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();

            if (ImGui.Button("Save as its own##hornsave", new float2(width, 0f)))
                Save(car.Def, car.HornSound, car.BellSound);
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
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
