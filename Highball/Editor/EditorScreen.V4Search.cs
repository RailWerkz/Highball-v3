using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// EDITOR_V4's search, at the menus' right end: one box for everything that's gone to or opened by name.
/// - Places, as Go to finds them (GoToTyped): a milepost ("12.4", "MP 12.4", and part of a line's name after it for that line's), an id
///   ("signal 12"), a latitude and longitude, a location, a junction; and a line, opened in the route databases.
/// - Every tool, whatever subject it's in, and every panel and window.
/// Enter takes the one lit, Up and Down move it, Esc puts the search away.
public sealed partial class EditorScreen
{
    private sealed record Found(string Name, string Kind, bool Place, Action Do);

    private ImInputString _searchText = new(96, ""u8);

    /// Set to put the typing in the search next frame; whether its results are up; which is lit.
    private bool _searchWanted, _searchOpen;
    private int _searchPicked;

    /// What was found for what's typed: looked for again only when that changes.
    private string _searchedFor = "";
    private List<Found> _found = [];

    /// How many of one kind are shown at most.
    private const int FoundOfAKind = 6;

    /// The search's box, in the menus' row: a well, its name on it till it's typed in.
    private void DrawSearchBox(float2 at, float2 size)
    {
        if (_goToOpen)
            (_goToOpen, _searchWanted) = (false, true);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), (size.Y - ImGui.GetFontSize()) * 0.5f));
        ImGui.SetCursorScreenPos(at);
        if (_searchWanted)
        {
            ImGui.SetWindowFocus();
            ImGui.SetKeyboardFocusHere();
        }

        _searchWanted = false;
        // (Not by the box's own Enter flag: it'd keep what's typed to itself till then, with nothing found meanwhile.)
        FindBox("##v4searchtext", _searchText, "Find a tool, place or milepost", size.X);
        _searchEntered = ImGui.IsItemDeactivated() && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter, false));
        _searchActive = ImGui.IsItemActive();
        ImGui.PopStyleVar();
        Tip(Keyed("Go to a milepost, a location or an id; find a tool or a panel", "Editor.GoTo"));
        var typed = _searchText.ToString().Trim();
        if (typed != _searchedFor)
            (_searchedFor, _found, _searchPicked) = (typed, Find(typed), 0);
    }

    /// Whether the box is being typed in, and whether Enter has just been pressed in it.
    private bool _searchActive, _searchEntered;

    /// What's found, in a list under the box, over everything else.
    private void DrawSearchFound(float2 at, float boxWidth)
    {
        Found? taken = null;
        if (_searchActive && _found.Count > 0)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.DownArrow, true))
                _searchPicked = (_searchPicked + 1) % _found.Count;
            if (ImGui.IsKeyPressed(ImGuiKey.UpArrow, true))
                _searchPicked = (_searchPicked + _found.Count - 1) % _found.Count;
        }

        if (_searchEntered && _searchedFor.Length > 0)
        {
            if (_found.Count > 0)
                taken = _found[Math.Min(_searchPicked, _found.Count - 1)];
            else
                Say($"Nothing found for \"{_searchedFor}\"", RailWerkz.Core.Logging.Log.Level.Warn);
        }

        var hovered = false;
        if ((_searchActive || _searchOpen) && _found.Count > 0 && taken is null)
        {
            var (rowHeight, headHeight, pad) = Flat ? (S(22f), S(24f), S(4f)) : (S(28f), S(26f), S(5f));
            var width = MathF.Max(boxWidth, S(380f));
            at.X += boxWidth - width;
            var height = _found.Count * rowHeight + ((_found.Any(f => f.Place) ? 1 : 0) + (_found.Any(f => !f.Place) ? 1 : 0)) * headHeight + pad * 2f;
            ImGui.SetNextWindowPos(at);
            ImGui.SetNextWindowSize(new float2(width, height));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(1f).Float4);
            PopOut.KeepNextIn();
            ImGui.Begin("##v4found", DockFlags & ~ImGuiWindowFlags.NoBringToFrontOnFocus);
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
            if (ImGui.Internal.FindWindowByName("##v4found") is var window && !window.IsNull())
                ImGui.Internal.BringWindowToDisplayFront(window);
            var list = ImGui.GetWindowDrawList();
            Bevel(list, at, at + new float2(width, height), null, false);
            var y = at.Y + pad;
            for (var k = 0; k < _found.Count; k++)
            {
                var found = _found[k];
                if (k == 0 || found.Place != _found[k - 1].Place)
                {
                    Canvas.Text(list, PlateFont, HeadSize(16f), new float2(at.X + S(12f), y + S(5f)), Flat ? TextDim : Accent, found.Place ? "Places" : "Tools and panels");
                    y += headHeight;
                }

                var row = new float2(at.X + 1f, y);
                var rowSize = new float2(width - 2f, rowHeight);
                ImGui.SetCursorScreenPos(row);
                if (ImGui.InvisibleButton($"##v4found{k}", rowSize))
                    taken = found;
                if (ImGui.IsItemHovered() && ImGui.GetIO().MouseDelta is var moved && (moved.X != 0f || moved.Y != 0f))
                    _searchPicked = k;
                var on = k == _searchPicked;
                if (on)
                    list.AddRectFilled(row, row + rowSize, Flat ? Style.Selection : Accent);
                var kind = Canvas.TextSize(Regular, WordSize(12f), found.Kind);
                list.PushClipRect(row, row + new float2(rowSize.X - kind.X - S(20f), rowHeight), true);
                Canvas.Text(list, Regular, WordSize(13f), row + new float2(S(12f), MathF.Round((rowHeight - Canvas.TextSize(Regular, WordSize(13f), found.Name).Y) * 0.5f)), on && !Flat ? OnAccent : Text, found.Name);
                list.PopClipRect();
                Canvas.Text(list, Regular, WordSize(12f), row + new float2(rowSize.X - kind.X - S(12f), MathF.Round((rowHeight - kind.Y) * 0.5f)), on && !Flat ? OnAccent : TextDim, found.Kind);
                y += rowHeight;
            }

            // (Kept up while the pointer's on what's found, so a click on it lands after the box has let the typing go.)
            hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
            ImGui.End();
        }

        _searchOpen = _searchActive || _searchOpen && hovered && !ImGui.IsKeyPressed(ImGuiKey.Escape, false) && !_searchEntered;
        if (taken is not null)
        {
            _searchOpen = false;
            taken.Do();
        }

        if (_searchOpen || _searchWanted || _searchedFor.Length == 0)
            return;
        _searchText = new ImInputString(96, ""u8);
        (_searchedFor, _found) = ("", []);
    }

    /// Everything what's typed might be: places, then tools and panels; in each kind, names that start with it first.
    private List<Found> Find(string text)
    {
        var found = new List<Found>();
        if (text.Length == 0)
            return found;
        var c = CultureInfo.InvariantCulture;
        var words = text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var track = _world.Track;
        void Take<T>(IEnumerable<T> all, Func<T, string?> name, Func<T, Found> as_) =>
            found.AddRange(all.Where(t => name(t)?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)
                .OrderByDescending(t => name(t)!.StartsWith(text, StringComparison.OrdinalIgnoreCase)).Take(FoundOfAKind).Select(as_));

        // (A thing by its id, or a latitude and longitude.)
        if (words.Length == 2 && words[0].ToLowerInvariant() is "node" or "segment" or "signal" or "junction" or "object" && int.TryParse(words[1], NumberStyles.Integer, c, out _))
            found.Add(new Found(Capital(text), "id", true, () => GoToTyped(text)));
        else if (words.Length == 2 && text.Contains(',') && double.TryParse(words[0], NumberStyles.Float, c, out _) && double.TryParse(words[1], NumberStyles.Float, c, out _))
            found.Add(new Found(text, "latitude, longitude", true, () => GoToTyped(text)));
        else if (words.Length > 0)
        {
            // (A milepost, on each line it might be: those with part of a name typed after it, else the one the databases are on and those
            // with mileposts.)
            var first = words[0].Equals("MP", StringComparison.OrdinalIgnoreCase) && words.Length > 1 ? 1 : 0;
            if (double.TryParse(words[first], NumberStyles.Float, c, out _))
            {
                var rest = string.Join(' ', words[(first + 1)..]);
                var measured = Lines.Anchors.Select(a => a.Line).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var lines = rest.Length > 0 ? LineNames().Where(l => l.Contains(rest, StringComparison.OrdinalIgnoreCase))
                    : _line.Length > 0 ? measured.Where(l => !l.Equals(_line, StringComparison.OrdinalIgnoreCase)).Prepend(_line)
                    : measured.Length > 0 ? measured : LineNames();
                foreach (var line in lines.Take(FoundOfAKind))
                    found.Add(new Found($"MP {words[first]}", line, true, () =>
                    {
                        _line = line;
                        GoToTyped(words[first]);
                    }));
            }
        }

        Take(Lines.Locations, l => l.Name, l => new Found(l.Name, "location", true, () => GoTo(l.At)));
        Take(track.Junctions.Values, j => j.Name, j => new Found(j.Name!, "junction", true, () =>
        {
            ClearSelection();
            _selectedJunction = j;
            GoTo(j.At);
        }));
        Take(LineNames(), l => l, l => new Found(l, "line", true, () =>
        {
            _line = l;
            ShowLinesPage(_linesPage);
        }));

        Take(FindableTools(), t => t.Name, t => t);
        return found;
    }

    /// Every tool and panel, by name: Select and Move, each subject's (picked, its subject turned to), the panels, what the route's tables
    /// make, and the windows.
    private IEnumerable<Found> FindableTools()
    {
        foreach (var (verb, name, _, _) in VerbGroups[0])
            yield return new Found(name, "tool", false, () => SetVerb(verb));
        for (var w = 0; w < Tools.Length; w++)
        {
            var subject = (Workspace)w;
            foreach (var tool in Tools[w].SelectMany(g => g))
                if (tool.Enabled?.Invoke() ?? true)
                    yield return new Found(tool.Name, WorkspaceNames[w].ToLowerInvariant(), false, () =>
                    {
                        PickWorkspace(subject);
                        // (A window found is one to see: never shut by it.)
                        if (tool.Mode || !tool.On())
                            tool.Pick();
                    });
        }

        yield return new Found("Hierarchy", "panel", false, () => _showOutliner = true);
        yield return new Found("Properties", "panel", false, () => _showInspector = true);
        yield return new Found("Problems", "panel", false, () => ShowBottom(BottomTab.Problems));
        yield return new Found("Console", "panel", false, () => ShowBottom(BottomTab.Console));
        foreach (var (page, name) in ((LinesPage, string)[])[(LinesPage.Speeds, "Speed signs from the speeds"), (LinesPage.Mileposts, "Milepost signs from the anchors"),
                     (LinesPage.Detectors, "Whistle posts from the crossings"), (LinesPage.Signalling, "Signal the line")])
            yield return new Found(name, "route", false, () => ShowLinesPage(page));
        foreach (var name in Theme.Names())
            yield return new Found($"{name} theme", "view", false, () => _themePicked = name);
        yield return new Found("Fill speeds from OpenStreetMap", "route", false, () => _showAudit = true);
        yield return new Found("Time & weather", "view", false, () => _weather.Shown = true);
        yield return new Found("Map layers", "view", false, () => _showLayers = true);
        yield return new Found("2D map", "view", false, () => SetWorld3D(false));
        yield return new Found("3D view", "view", false, () => SetWorld3D(true));
        yield return new Found("Keybinds", "settings", false, () => _keybinds.Shown = true);
        yield return new Found("Lighting", "developer", false, () => _showLighting = true);
        yield return new Found("Wireframe", "developer", false, () => _showWireframe = true);
        yield return new Found("Frame statistics", "developer", false, () => _showFrameStats = true);
        yield return new Found("GPU timings", "developer", false, () => _showGpuTimings = true);
        yield return new Found("Threads", "developer", false, () => _showThreads = true);
    }
}
