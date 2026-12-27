using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Go to (in EDITOR_V4 the search: EditorScreen.V4Search): one box, and the view taken to what's typed in it:
/// - a milepost on the line chosen ("12.4", "MP 12.4"), between its anchors (along the track, scaled as the anchors say), or else
///   at its milepost sign;
/// - "node 12", "segment 12", "signal 12", "junction 12", "object 12" (selected too);
/// - a latitude and longitude ("41.88, -87.63");
/// - a location's name, or a junction's (the first that has it in its name).
public sealed partial class EditorScreen
{
    private bool _goToOpen;
    private readonly ImInputString _goToText = new(96, ""u8);

    private void GoToInput()
    {
        if (Bindings.Pressed("Editor.GoTo"))
            _goToOpen = true;
    }

    /// Whether the Go to box is open (its button lit), and why what was last typed in it wasn't found.
    private bool _goToShown;
    private string? _goToRefused;

    /// The Go to box: over the middle of the view, under the tool's options, an accent line along its top; its heading, then the line
    /// a milepost's on and the box typed in, side by side; why what was typed wasn't found under them.
    private void DrawGoTo()
    {
        if (_goToOpen)
        {
            ImGui.OpenPopup("##goto");
            (_goToOpen, _goToRefused) = (false, null);
        }

        var (min, max) = _viewport;
        ImGui.SetNextWindowPos(new float2((min.X + max.X) * 0.5f, min.Y + _bandHeight + S(24f)), ImGuiCond.Always, new float2(0.5f, 0f));
        ImGui.SetNextWindowSize(new float2(S(560f), 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(14f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(10f)));
        _goToShown = ImGui.BeginPopup("##goto");
        if (!_goToShown)
        {
            ImGui.PopStyleVar(2);
            return;
        }

        var list = ImGui.GetWindowDrawList();
        var (pos, size) = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
        list.AddRectFilled(pos, new float2(pos.X + size.X, pos.Y + S(2f)), Accent);
        var heading = ImGui.GetCursorScreenPos();
        var fontSize = ImGui.GetFontSize();
        Canvas.Text(list, Bold, fontSize, heading, Text, "GO TO");
        ImGui.Dummy(new float2(0f, Canvas.TextSize(Bold, fontSize, "GO TO").Y));

        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "LINE");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(S(170f));
        if (ImGui.BeginCombo("##gotoline", _line.Length == 0 ? "Every line" : _line))
        {
            if (ImGui.Selectable("Every line", _line.Length == 0))
                _line = "";
            foreach (var name in LineNames())
                if (ImGui.Selectable(name, string.Equals(name, _line, StringComparison.OrdinalIgnoreCase)))
                    _line = name;
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, S(16f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, "FIND");
        ImGui.SameLine();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.InputText("##gototext", _goToText, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll, null, IntPtr.Zero))
        {
            var typed = _goToText.ToString().Trim();
            if (GoToTyped(typed))
                ImGui.CloseCurrentPopup();
            else if (typed.Length > 0)
                _goToRefused = StatusMessage?.Text;
        }

        if (_goToRefused is { } refused)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(Stop.Float4, refused);
            ImGui.PopTextWrapPos();
        }

        ImGui.EndPopup();
        ImGui.PopStyleVar(2);
    }

    /// What's typed gone to (and, for a thing by its id, selected); whether it was found (if not, said why).
    private bool GoToTyped(string text)
    {
        if (text.Length == 0)
            return false;
        var c = CultureInfo.InvariantCulture;
        var words = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var track = _world.Track;

        // (A thing by its id.)
        if (words.Length == 2 && int.TryParse(words[1], NumberStyles.Integer, c, out var id))
        {
            ClearSelection();
            switch (words[0].ToLowerInvariant())
            {
                case "node" when track.Nodes.TryGetValue(id, out var node):
                    _selected = node;
                    GoTo((node.X, node.Z));
                    return true;
                case "segment" when track.Segments.TryGetValue(id, out var segment):
                    _selectedRun = RunOf(segment).Segments;
                    GoTo(segment.Part.At(0.5));
                    return true;
                case "signal" when track.Signals.TryGetValue(id, out var signal) && track.Nodes.TryGetValue(signal.Joint, out var joint):
                    _selectedSignal = signal;
                    GoTo((joint.X, joint.Z));
                    return true;
                case "junction" when track.Junctions.TryGetValue(id, out var junction):
                    _selectedJunction = junction;
                    GoTo(track.WhereIs(junction));
                    return true;
                case "object" when track.Objects.TryGetValue(id, out var routeObject):
                    _selectedObject = routeObject;
                    GoTo((routeObject.X, routeObject.Z));
                    return true;
                case "node" or "segment" or "signal" or "junction" or "object":
                    Say($"No {words[0].ToLowerInvariant()} {id} in the track read in", RailWerkz.Core.Logging.Log.Level.Warn);
                    return false;
            }
        }

        // (A latitude and longitude.)
        if (words.Length == 2 && double.TryParse(words[0], NumberStyles.Float, c, out var lat) && double.TryParse(words[1], NumberStyles.Float, c, out var lon) &&
            Math.Abs(lat) <= 90.0 && Math.Abs(lon) <= 180.0 && text.Contains(','))
        {
            var (x, y) = Tiles.Forward(lat, lon);
            GoTo((x, -y));
            return true;
        }

        // (A milepost on the line chosen.)
        var number = words.Length == 2 && words[0].Equals("MP", StringComparison.OrdinalIgnoreCase) ? words[1] : words.Length == 1 ? words[0] : null;
        if (number is not null && double.TryParse(number, NumberStyles.Float, c, out var mile))
        {
            if (_line.Length == 0)
            {
                Say("Choose the line the milepost's on", RailWerkz.Core.Logging.Log.Level.Warn);
                return false;
            }

            if (MilepostPlace(_line, mile) is { } at)
            {
                GoTo(at);
                return true;
            }

            Say(string.Create(c, $"MP {mile:0.###} isn't between {_line}'s anchors, and no milepost sign has it"), RailWerkz.Core.Logging.Log.Level.Warn);
            return false;
        }

        // (A location's name, or a junction's.)
        if (Lines.Locations.FirstOrDefault(l => l.Name.Contains(text, StringComparison.OrdinalIgnoreCase)) is { } location)
        {
            GoTo(location.At);
            return true;
        }

        if (track.Junctions.Values.FirstOrDefault(j => j.Name?.Contains(text, StringComparison.OrdinalIgnoreCase) == true) is { } named)
        {
            ClearSelection();
            _selectedJunction = named;
            GoTo(named.At);
            return true;
        }

        Say($"Nothing found for \"{text}\"", RailWerkz.Core.Logging.Log.Level.Warn);
        return false;
    }

    /// Where a milepost is on a line: between the anchors either side of it, along the track from the one before, the miles scaled to
    /// the track between them; or, with none either side, the milepost sign with that number beside the line's track.
    private (double X, double Z)? MilepostPlace(string line, double mile)
    {
        var anchors = Lines.Anchors.Where(a => string.Equals(a.Line, line, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Mile).ToList();
        for (var k = 0; k + 1 < anchors.Count; k++)
        {
            var (a, b) = (anchors[k], anchors[k + 1]);
            var from = a.Ahead ?? a.Mile;
            if (Math.Abs(mile - a.Mile) < 1e-6)
                return (a.X, a.Z);
            if (mile < from || mile > b.Mile || b.Mile <= from)
                continue;
            if (_world.Track.SegmentsNear((a.X, a.Z), LineData.OnTrack).MinBy(s => s.Part.DistanceTo((a.X, a.Z))) is not { } start)
                continue;
            var t = start.Part.NearestShare((a.X, a.Z));
            if (WalkTo(start, t, (b.X, b.Z), (b.Mile - from) * Units.MetresPerMile * 1.6 + 500.0) is not { } path)
                continue;
            var target = (mile - from) / (b.Mile - from) * path.Length;
            var walked = 0.0;
            foreach (var (_, part) in Walk(start, t, path.Forward))
            {
                if (walked + part.Length >= target)
                    return part.At(Math.Clamp((target - walked) / Math.Max(part.Length, 1e-9), 0.0, 1.0));
                walked += part.Length;
            }
        }

        if (anchors.LastOrDefault() is { } last && Math.Abs(last.Mile - mile) < 1e-6)
            return (last.X, last.Z);
        foreach (var sign in _world.Track.Objects.Values)
            if (sign.Kind == ObjectKind.Sign && sign.Model == SignMeshes.Milepost && Mileposts.NumberOf(sign.Text) is { } n && Math.Abs(n - mile) < 1e-6 &&
                _world.Track.SegmentsNear((sign.X, sign.Z), 30.0).Any(s => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase)))
                return (sign.X, sign.Z);
        return null;
    }
}
