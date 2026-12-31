using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackGeometry;
using static RailWerkz.UI.Style;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// EDITOR_V4's settings line, under the tools' keys: the name of the tool that's on, then every setting it has, side by side; on to
/// another row where they don't fit, never put away. Only what bears on what's picked is there (how far apart tracks are, with more than
/// one laid).
public sealed partial class EditorScreen
{
    // --- The line's own controls. ---

    /// How tall the line is, how much taller each row past the first makes it, and how tall what's on it is.
    private static float LineHeight => S(36f);
    private static float LineStep => S(Flat ? 26f : 30f);
    private static float ControlHeight => S(Flat ? 20f : 24f);

    /// How many rows the line came to last frame, and this one so far; where the next setting goes; how far across there's room.
    private int _lineRows = 1, _lineRow;
    private float2 _lineAt;
    private float _lineEnd;

    /// Where each row starts.
    private float _lineStart = 10f;

    /// Room for something so wide, on the next row if this one's full.
    private float2 LineRoom(float width)
    {
        if (_lineAt.X + width > _lineEnd && _lineAt.X > _lineStart + 1f)
        {
            _lineRow++;
            _lineAt = new float2(_lineStart, _lineAt.Y + LineStep);
        }

        var at = new float2(MathF.Round(_lineAt.X), MathF.Round(_lineAt.Y));
        _lineAt.X += width + S(Flat ? 18f : 24f);
        return at;
    }

    /// Room for a setting so wide, its name (dim) before it.
    private float2 LineSpot(string label, float width)
    {
        var words = label.Length == 0 ? 0f : Canvas.TextSize(Regular, WordSize(13f), label).X + S(9f);
        var at = LineRoom(words + width);
        LineWords(at, label, TextDim);
        return new float2(MathF.Round(at.X + words), at.Y);
    }

    private static void LineWords(float2 at, string words, Rgba colour) =>
        Canvas.Text(ImGui.GetWindowDrawList(), Regular, WordSize(13f), new float2(at.X, MathF.Round(at.Y + (ControlHeight - Canvas.TextSize(Regular, WordSize(13f), words).Y) * 0.5f)), colour, words);

    private static float KeyWidth(string name) => MathF.Round(Canvas.TextSize(Regular, WordSize(13f), name).X + S(22f));

    private static float KeyGap => MathF.Round(S(2f));

    /// A choice of a few, keys side by side, the one it is let in.
    private void LineChoice<T>(string label, IReadOnlyList<(T Value, string Name)> options, T now, Action<T> pick, Func<T, bool>? enabled = null, string? tip = null)
    {
        var at = LineSpot(label, options.Sum(o => KeyWidth(o.Name)) + KeyGap * (options.Count - 1));
        foreach (var (value, name) in options)
        {
            var (width, on) = (KeyWidth(name), EqualityComparer<T>.Default.Equals(value, now));
            if (KeyAt($"##line{label}{name}", name, at, new float2(width, ControlHeight), on, enabled?.Invoke(value) ?? true, tip) && !on)
                pick(value);
            at.X += width + KeyGap;
        }
    }

    /// Things there or not, a key each, let in while it's there.
    private void LineParts(string label, params ReadOnlySpan<(string Name, bool On, Action<bool> Set)> parts)
    {
        var width = KeyGap * (parts.Length - 1);
        foreach (var part in parts)
            width += KeyWidth(part.Name);
        var at = LineSpot(label, width);
        foreach (var (name, on, set) in parts)
        {
            if (KeyAt($"##line{label}{name}", name, at, new float2(KeyWidth(name), ControlHeight), on))
                set(!on);
            at.X += KeyWidth(name) + KeyGap;
        }
    }

    /// A choice of many, dropped down (group: the heading each is listed under).
    private void LineList<T>(string label, IReadOnlyList<(T Value, string Name)> options, T now, Action<T> pick, Func<T, string>? group = null)
    {
        var width = MathF.Max(S(142f), options.Count == 0 ? 0f : options.Max(o => Canvas.TextSize(Regular, WordSize(13.5f), o.Name).X) + S(46f));
        width = MathF.Min(width, S(260f));
        ImGui.SetCursorScreenPos(LineSpot(label, width));
        ListBox($"##line{label}", options, now, pick, width, group);
    }

    /// A list dropped down from a well, so wide.
    private static void ListBox<T>(string id, IReadOnlyList<(T Value, string Name)> options, T now, Action<T> pick, float width, Func<T, string>? group = null)
    {
        ImGui.BeginDisabled(options.Count == 0);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(10f), (ControlHeight - ImGui.GetFontSize()) * 0.5f));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.SetNextItemWidth(width);
        var (name, list, at) = ("", ImGui.GetWindowDrawList(), ImGui.GetCursorScreenPos());
        foreach (var option in options)
            if (EqualityComparer<T>.Default.Equals(option.Value, now))
                name = option.Name;
        var open = ImGui.BeginCombo(id, name);
        ImGui.PopStyleVar(2);
        if (open)
        {
            var under = "";
            foreach (var (value, label) in options)
            {
                if (group?.Invoke(value) is { } heading && heading != under)
                    ImGui.SeparatorText(under = heading);
                if (ImGui.Selectable(label, EqualityComparer<T>.Default.Equals(value, now)))
                    pick(value);
            }

            ImGui.EndCombo();
        }

        Bevel(list, at, at + new float2(width, ControlHeight), null, true, ImGui.GetStyle().Alpha);
        ImGui.EndDisabled();
    }

    /// Something set by sliding it: its slot, filled up to it, and what it's at.
    private void LineSlider(string label, ref float value, float least, float most, Func<float, string> show, float step = 0f)
    {
        // (As much room for the figure as its longest, so nothing after it shifts as it's slid.)
        var figure = MathF.Max(Canvas.TextSize(Figures, WordSize(12.5f), show(most)).X, Canvas.TextSize(Figures, WordSize(12.5f), show(least)).X) + S(12f);
        var (slot, knob) = (S(120f), S(5f));
        var at = LineSpot(label, slot + S(10f) + figure);
        ImGui.SetCursorScreenPos(at);
        ImGui.InvisibleButton($"##line{label}", new float2(slot, ControlHeight));
        var held = ImGui.IsItemActive();
        var under = least + (ImGui.GetIO().MousePos.X - at.X - knob) / (slot - knob * 2f) * (most - least);
        if (held && step == 0f)
            value = Math.Clamp(under, least, most);
        else if (held)
        {
            // (Stepped: a press off its knob puts it there; then each pixel along is one step, finer than the slot has room for.)
            var by = ImGui.IsItemActivated() ? MathF.Abs(under - value) * (slot - knob * 2f) > knob * (most - least) ? under - value : 0f : ImGui.GetIO().MouseDelta.X * step;
            if (by != 0f)
                value = Math.Clamp(MathF.Round((value + by) / step) * step, least, most);
        }

        var lit = held || ImGui.IsItemHovered();
        var list = ImGui.GetWindowDrawList();
        var (middle, half) = (at.Y + MathF.Round(ControlHeight * 0.5f), MathF.Round(S(2f)));
        var x = at.X + knob + (slot - knob * 2f) * Math.Clamp((value - least) / (most - least), 0f, 1f);
        Bevel(list, new float2(at.X, middle - half - 1f), new float2(at.X + slot, middle + half + 1f), Well, true);
        list.AddRectFilled(new float2(at.X + 1f, middle - half), new float2(x, middle + half), Flat ? TextDim : Accent);
        Bevel(list, new float2(x - knob, middle - S(8f)), new float2(x + knob, middle + S(8f)), lit ? RaisedHover : Raised, held);
        var shown = show(value);
        var size = Canvas.TextSize(Figures, WordSize(12.5f), shown);
        Canvas.Text(list, Figures, WordSize(12.5f), new float2(at.X + slot + S(10f), MathF.Round(at.Y + (ControlHeight - size.Y) * 0.5f)), Flat ? Text : Accent, shown);
    }

    /// A number typed, or stepped with its buttons; whether it's changed.
    private bool LineNumber(string label, ref float value, float step, float fast, string format)
    {
        var width = S(150f);
        ImGui.SetCursorScreenPos(LineSpot(label, width));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), (ControlHeight - ImGui.GetFontSize()) * 0.5f));
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.InputFloat($"##line{label}", ref value, step, fast, format);
        ImGui.PopStyleVar();
        return changed;
    }

    /// Words typed; what they are once they're entered, else null.
    private string? LineText(string label, string id, string now, float width, int most)
    {
        ImGui.SetCursorScreenPos(LineSpot(label, width));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(8f), (ControlHeight - ImGui.GetFontSize()) * 0.5f));
        var typed = TextBox(id, now, width, most);
        ImGui.PopStyleVar();
        return typed;
    }

    /// Something done at once.
    private bool LineKey(string name, bool enabled = true, string? tip = null)
    {
        var width = KeyWidth(name);
        return KeyAt($"##linekey{name}", name, LineRoom(width), new float2(width, ControlHeight), false, enabled, tip);
    }

    /// A figure that's worked out, not set.
    private void LineFigure(string label, string figure)
    {
        if (figure.Length > 0)
            LineWords(LineSpot(label, Canvas.TextSize(Regular, WordSize(13f), figure).X), figure, Text);
    }

    // --- Each tool's settings. ---

    private static readonly (bool, string)[] ManualControlled = [(false, "Manual"), (true, "Controlled")];
    private static readonly (int, string)[] OneToEight = [.. Enumerable.Range(1, 8).Select(n => (n, n.ToString(CultureInfo.InvariantCulture)))];
    private static (string, string)[] Named(IEnumerable<string> names) => [.. names.Select(n => (n, n))];
    private static (string?, string)[] Models(IEnumerable<string> models) => [.. models.Select(m => ((string?)m, ModelName(m)))];

    /// The settings of whatever the mouse does now; with a table up, the table's; with neither, the tool's name alone.
    private void DrawSettingsLine(float2 size, float top)
    {
        (_lineRow, _lineStart, _lineEnd) = (0, S(10f), size.X - S(14f));
        _lineAt = new float2(S(10f), top + (LineHeight - ControlHeight) * 0.5f - S(2f));
        var mode = _selectMode ? null : ModeOn(_workspace);
        var table = _showLines && _workspace == Workspace.Route;
        var name = table ? LinesPageName(_linesPage) : mode?.Name ?? (_tool == Tool.Board && !_selectMode ? "Dispatcher board" : _selectMode && !VerbOn(Verb.Select) ? "Move" : "Select");
        var font = HeadSize(17f);
        var words = Canvas.TextSize(PlateFont, font, name);
        var at = LineRoom(words.X);
        Canvas.Text(ImGui.GetWindowDrawList(), PlateFont, font, new float2(at.X, MathF.Round(at.Y + (ControlHeight - words.Y) * 0.5f)), Accent, name);

        ToolSettings(table, mode);
        if (_previewing && _workspace == Workspace.Signals)
            ClearTestKey();
        _lineRows = _lineRow + 1;
    }

    /// Every setting of a mode, or the line a table's of.
    private void ToolSettings(bool table, WorkTool? mode)
    {
        if (table)
        {
            // (Signalling is made a line at a time.)
            var lines = Named(LineNames());
            var one = _linesPage == LinesPage.Signalling;
            if (one && _line.Length == 0 && lines.Length > 0)
                _line = lines[0].Item1;
            LineList("Line", one ? lines : [("", "Every line"), .. lines], _line, line => _line = line);
        }
        else if (mode is not null)
            switch (_tool)
            {
                case Tool.Track when _trackPage == TrackPage.Lay: LaySettings(); break;
                case Tool.Track when _trackPage == TrackPage.Junctions: JunctionSettings(); break;
                case Tool.Measure: MeasureSettings(); break;
                case Tool.Derail: DerailSettings(); break;
                case Tool.WorkSign: WorkSignSettings(); break;
                case Tool.Structures when _structuresPage == StructuresPage.Spans: SpanSettings(); break;
                case Tool.Structures when _structuresPage == StructuresPage.Outlines: BridgeTypeSetting(_outlineType, type => _outlineType = type); break;
                case Tool.Signalling: SignalSettings(); break;
                case Tool.Roads: RoadSettings(); break;
                case Tool.Signage: SignSettings(); break;
                case Tool.Buildings: BuildingSettings(); break;
                case Tool.Lineside: PoleSettings(); break;
                case Tool.Fence: FenceSettings(); break;
                case Tool.Terrain: TerrainSettings(); break;
                case Tool.Cover: PaintSettings(); break;
                case Tool.Tiles: MapSettings(); break;
            }
    }

    private void ClearTestKey()
    {
        if (LineKey("Clear test", _previewOccupied.Count > 0 || _previewThrown.Count > 0, "Free every circuit occupied and put every turnout back"))
            ClearPreview();
    }

    private static string LinesPageName(LinesPage page) => page switch
    {
        LinesPage.Speeds => "Speed limits",
        LinesPage.Signalling => "Signal table",
        LinesPage.Symbols => "Train symbols",
        _ => page.ToString(),
    };

    /// The spacing between tracks, to the whole foot or the tenth of a metre.
    private void LineSpacing(ref float spacing)
    {
        LineSlider("Spacing", ref spacing, (float)JunctionGeometry.MinSpacing, (float)JunctionGeometry.MaxSpacing, v => Units.Length(v));
        var step = Units.Imperial ? Units.MetresPerFoot : 0.1;
        spacing = (float)Math.Clamp(Math.Round(spacing / step) * step, JunctionGeometry.MinSpacing, JunctionGeometry.MaxSpacing);
    }

    private void LaySettings()
    {
        var types = Named([AutoType, .. TrackTypes]);
        if (_trackMode == TrackMode.Parallel)
        {
            LineList("Type", types, _trackType, type => _trackType = type);
            return;
        }

        var toggle = Bindings.Shortcut("Track.CurveToggle") is { Length: > 0 } key ? $"{key} switches straight and curve" : null;
        LineChoice("Shape", [(TrackMode.Straight, "Straight"), (TrackMode.Curve, "Curve"), (TrackMode.Join, "Join")], _trackMode, mode =>
        {
            // (Join mid-line: back to straight or curve once the join's laid.)
            if (mode == TrackMode.Join && Laying)
                _modeBeforeJoin = _trackMode;
            _trackMode = mode;
        }, mode => mode != TrackMode.Join || !Laying || _trackCount == 1, toggle);
        var several = _trackMode is TrackMode.Straight or TrackMode.Curve;
        if (several)
        {
            LineChoice("Tracks", OneToEight, _trackCount, n => _trackCount = n);
            if (_trackCount > 1)
            {
                LineChoice("Side", [(TrackSide.Left, "Left"), (TrackSide.Centre, "Centre"), (TrackSide.Right, "Right")], _trackSide, side => _trackSide = side);
                LineSpacing(ref _turnoutSpacing);
            }
        }

        LineList("Type", types, _trackType, type => _trackType = type);
        if (!several)
            return;
        LineChoice("Grade", [(false, "Follow ground"), (true, "Set")], _layGrade is not null, set => _layGrade = set ? _layGradeTyped : null);
        if (_layGrade is not null && LineNumber("", ref _layGradeTyped, 0.1f, 0.5f, "%.2f %%"))
            _layGrade = _layGradeTyped = Math.Clamp(_layGradeTyped, -6f, 6f);

        if (_trackMode == TrackMode.Curve)
            LineChoice("Curvature", [(false, "Free"), (true, "Exact")], _curveExact, exact => _curveExact = exact);
        var adding = Laying && LineEnd().Direction is not null;
        if (_trackMode == TrackMode.Curve || adding)
        {
            var degree = _curveDegree;
            if (LineNumber(_trackMode == TrackMode.Curve ? "Degree" : "Curve", ref degree, 0.25f, 1f, "%.2f°"))
            {
                _curveDegree = Math.Clamp(degree, LeastDegree, MostDegree);
                if (_trackMode == TrackMode.Curve)
                    _curveExact = true;
            }

            LineFigure("Radius", Units.Radius(RadiusOf(_curveDegree)));
        }

        // (While a curve's being drawn to the pointer: its degrees and radius, its cant.)
        if (_trackMode == TrackMode.Curve && Laying && _preview is { Curve: true } curve)
            LineFigure("Drawn", CantLabel(curve) is { } cant ? $"{CurveLabel(curve.Radius)}, {cant}" : CurveLabel(curve.Radius));

        // (Once the line has a way it's going: a part of it added by its length.)
        if (!adding || LineEnd().Direction is not { } way)
            return;
        var perUnit = Units.Imperial ? Units.MetresPerFoot : 1.0;
        var length = (float)(_exactLength / perUnit);
        if (LineNumber("Add", ref length, 10f, 100f, Units.Imperial ? "%.1f ft" : "%.1f m"))
            _exactLength = Math.Clamp((float)(length * perUnit), 1f, LongestExact);
        var (from, radius) = (LineEnd().At, RadiusOf(Math.Clamp(_curveDegree, LeastDegree, MostDegree)));
        Part? added = null;
        if (LineKey("Add straight"))
            added = Part.Straight(from, (from.X + way.X * _exactLength, from.Z + way.Z * _exactLength));
        if (LineKey("Add curve left"))
            added = CurveOfLength(from, way, radius, _exactLength, false);
        if (LineKey("Add curve right"))
            added = CurveOfLength(from, way, radius, _exactLength, true);
        if (added is not { } part)
            return;
        _laying.Add(part);
        _layingTo.Add(null);
    }

    private void JunctionSettings()
    {
        var c = CultureInfo.InvariantCulture;
        var diamond = _junction == JunctionKind.Diamond;
        // (A connection's numbers are the pair that fits, as it's laid; a turnout to a track's, the one that fits its angle.)
        if (diamond)
            LineFigure("Angle", _junctionPlans is [{ Kind: JunctionKind.Diamond } crossing, ..] ? string.Create(c, $"{crossing.Angle:0.#}°") : "");
        else if (_connection)
            LineFigure("Numbers", _connectionPlan is { } pair ? $"{pair.First.Number} and {pair.Second.Number}" : "");
        else if (ToTracking)
            LineFigure("Number", _toTrackPlan is { } t ? double.IsPositiveInfinity(t.Radius) ? $"{t.Turnout.Number}, straight" : $"{t.Turnout.Number}, {Units.Length(t.Radius)} radius" : "");
        else
            LineChoice("Number", [.. JunctionGeometry.Numbers.Select(n => (n, n.ToString(c)))], _turnoutNumber, n => _turnoutNumber = n);

        if (_junction == JunctionKind.Turnout && !_connection)
        {
            LineChoice("Branch", [(0, "Angled"), (1, "Parallel"), (2, "To track")], _turnoutToTrack ? 2 : _turnoutParallel ? 1 : 0,
                branch => (_turnoutParallel, _turnoutToTrack) = (branch == 1, branch == 2));
            if (_turnoutParallel)
                LineSpacing(ref _turnoutSpacing);
        }

        if (_junction is JunctionKind.Turnout or JunctionKind.Crossover)
            LineChoice("Stand", [(true, "Opposite"), (false, "Diverging side")], _standOpposite, opposite => _standOpposite = opposite);
        if (!diamond)
            LineChoice("Switch", ManualControlled, _layControlled, controlled => _layControlled = controlled);
    }

    private void MeasureSettings()
    {
        var c = CultureInfo.InvariantCulture;
        var total = 0.0;
        for (var k = 1; k < _measured.Count; k++)
            total += Plan(_measured[k - 1], _measured[k]);
        LineFigure("Points", _measured.Count.ToString(c));
        LineFigure("Length", Units.Distance(total));
        if (_measured.Count >= 2)
        {
            var (a, b) = (_measured[^2], _measured[^1]);
            var leg = Plan(a, b);
            LineFigure("Last leg", Units.Length(leg));
            LineFigure("Rise", (b.Y >= a.Y ? "+" : "-") + Units.Height(Math.Abs(b.Y - a.Y)));
            LineFigure("Grade", string.Create(c, $"{(leg > 0 ? (b.Y - a.Y) / leg * 100.0 : 0.0):0.00} %"));
        }

        if (_measured.Count >= 3 && RadiusThrough(_measured[^3], _measured[^2], _measured[^1]) is { } r)
        {
            LineFigure("Radius", Units.Radius(r));
            LineFigure("Degree", string.Create(c, $"{DegreeOf(r):0.00}°"));
        }

        if (LineKey("Clear", _measured.Count > 0))
            _measured.Clear();
    }

    private void BridgeTypeSetting(BridgeType now, Action<BridgeType> pick) =>
        LineChoice("Type", [(BridgeType.Girder, "Girder"), (BridgeType.PlateGirder, "Plate girder"), (BridgeType.ThroughTruss, "Truss")], now, pick);

    private void SpanSettings()
    {
        BridgeTypeSetting(_spanType, type => _spanType = type);
        LineChoice("Tracks", OneToEight, _spanTracks, n => _spanTracks = n);
        if (_spanTracks > 1)
            LineSpacing(ref _spanSpacing);
    }

    private static readonly (SignalType, string)[] LightCounts = [(SignalType.ColorLightTwo, "2"), (SignalType.ColorLight, "3"), (SignalType.ColorLightFour, "4")];

    private void SignalSettings()
    {
        if (_signalPage == SignalPage.Circuits)
            LineSlider("Length", ref _blockLength, 400f, 8000f, v => Distance(v));
        else if (_placeHouses)
            LineChoice("Model", TrackNetwork.HouseModels, _houseModel, model => _houseModel = model);
        else if (_placeBridges)
            return;
        else if (TrackSignal.IsDwarf(_signalType))
            LineChoice("Heads", DwarfKinds, _signalType, type => _signalType = type);
        else if (_signalType is SignalType.ColorLight or SignalType.ColorLightTwo or SignalType.ColorLightFour)
            LineChoice("Lights", LightCounts, _signalType, type => _signalType = type);
    }

    private static readonly (bool, string)[] CrossingOrBridge = [(false, "Crossing"), (true, "Bridge")];

    private void RoadSettings()
    {
        switch (_roadsPage)
        {
            case RoadsPage.Roads:
                LineChoice("Shape", [(RoadMode.Straight, "Straight"), (RoadMode.Curve, "Curve"), (RoadMode.Join, "Join")], _roadMode, mode =>
                {
                    _roadMode = mode;
                    ClearRoad();
                });
                // (A type picked brings its own surface and lanes.)
                LineList("Type", [.. RoadSection.Listed.Select(t => (t, RoadSection.Of(t).Name))], _roadType,
                    type => (_roadType, _roadSurface, _roadLanes, _roadDivider, _roadEdges) = (type, RoadSection.Of(type).Surface, 0, false, new RoadEdges(Condition: _roadEdges.Condition)), t => RoadSection.Of(t).Group);
                if (RoadSection.Of(_roadType) is { LanesVary: true } varies)
                    LineChoice(varies.LanesTitle, [.. Enumerable.Range(varies.Fewest, varies.Most - varies.Fewest + 1).Select(n => (n, varies.LanesName(n)))],
                        RoadSection.Of(_roadType, 0.0, _roadLanes).LanesEach, n => _roadLanes = n);
                if (RoadSection.Of(_roadType).OneWay)
                    LineChoice("Divider", NoneOrLeft, _roadDivider, on => _roadDivider = on);
                RoadEdgeChoices(_roadType, _roadLanes, _roadEdges, edges => _roadEdges = edges, (title, options, now, pick) => LineChoice(title, options, now, pick),
                    (title, options, now, pick) => LineChoice(title, options, now, pick));
                LineList("Surface", Named(Crossings.RoadSurfaces), _roadSurface, surface => _roadSurface = surface);
                if (Crossings.ShowsWear(_roadType, _roadSurface))
                    LineChoice("Condition", Conditions, (RoadCondition)RoadSection.Of(_roadType, 0.0, _roadLanes, _roadEdges).Wear, condition => _roadEdges = _roadEdges with { Condition = condition });
                LineChoice("Over track", CrossingOrBridge, _roadBridgesTrack, bridges => _roadBridgesTrack = bridges);
                break;
            case RoadsPage.Surfaces:
                LineList("Surface", Named(Crossings.RoadSurfaces), _surfaceKind, surface => _surfaceKind = surface);
                if (Crossings.IsAsphalt(_surfaceKind))
                    LineChoice("Condition", Conditions, _surfaceCondition, condition => _surfaceCondition = condition);
                break;
            default:
                CrossingSettings();
                break;
        }
    }

    private void CrossingSettings()
    {
        static string Facing(string flashers) => flashers is "" ? "None" : flashers;
        var c = _crossingKind;
        LineList("Road", [.. RoadSection.Crossable.Select(t => (t, RoadSection.Of(t).Name))], c.Preset, preset => _crossingKind = _crossingKind with { Preset = preset });
        LineList("Surface", Named(Crossings.RoadSurfaces), c.RoadSurface is "" ? Crossings.Roads[0].Name : c.RoadSurface, surface => _crossingKind = _crossingKind with { RoadSurface = surface });
        if (Crossings.ShowsWear(c.Preset, c.RoadSurface is "" ? Crossings.Roads[0].Name : c.RoadSurface))
            LineChoice("Condition", Conditions, (RoadCondition)Crossings.WearOf(c), condition => _crossingKind = _crossingKind with { Condition = condition });
        LineChoice("Panels", Named(Crossings.Surfaces), c.Surface, surface => _crossingKind = _crossingKind with { Surface = surface });
        LineChoice("Road laid", [(false, "To each side"), (true, "Island only")], c.Island, island => _crossingKind = _crossingKind with { Island = island });
        if (!c.Island)
            LineSlider("Past the tracks", ref _crossingApproach, (float)Crossings.MinApproach, (float)Crossings.MaxApproach, v => Units.Length(v));
        LineParts("Mast", ("Crossbuck", c.MastCrossbuck, on => _crossingKind = _crossingKind with { MastCrossbuck = on }), ("Gate", c.MastGate, on => _crossingKind = _crossingKind with { MastGate = on }));
        LineChoice("Flashers", Crossings.FacingKinds, Facing(c.Flashers), kind => _crossingKind = _crossingKind with { Flashers = kind });
        LineChoice("Traffic side", [(false, "Right"), (true, "Left")], c.Swap, swap => _crossingKind = _crossingKind with { Swap = swap });
        LineChoice("House", Crossings.HouseKinds, c.House, house => _crossingKind = _crossingKind with { House = house });
        LineChoice("Cantilever", [(false, "None"), (true, "Over the road")], c.Cantilever, on => _crossingKind = _crossingKind with { Cantilever = on });
        if (!c.Cantilever)
            return;
        LineParts("On it", ("Crossbuck ", c.CantileverCrossbuck, on => _crossingKind = _crossingKind with { CantileverCrossbuck = on }));
        LineChoice("Arm flashers", Crossings.FacingKinds, Facing(c.ArmFlashers), kind => _crossingKind = _crossingKind with { ArmFlashers = kind });
        LineChoice("Pole flashers", Crossings.FacingKinds, Facing(c.PoleFlashers), kind => _crossingKind = _crossingKind with { PoleFlashers = kind });
    }

    private void SignSettings()
    {
        LineChoice("Place", [(SignAt.Roadside, "By a road"), (SignAt.Trackside, "By the track"), (SignAt.Free, "Anywhere")], _signAt, at => _signAt = at);
        if (_signAt == SignAt.Roadside)
            LineSlider("Past the road's edge", ref _signOffset, 0.3f, 6f, v => Units.Length(v));
        else if (_signAt == SignAt.Trackside)
            LineSlider("Off the track", ref _signTrackOffset, 1.5f, 15f, v => Units.Length(v));
        if (_signModel != SignMeshes.Milepost)
        {
            LineList("Sign", Models(SignMeshes.Names), _signModel, model => _signModel = model);
            return;
        }

        if (_signAt != SignAt.Trackside)
            return;
        if (LineText("Prefix", "milepostprefix", _milepostPrefix, S(80f), 16) is { } prefix)
            _milepostPrefix = prefix;
        if (LineText("Number", "milepostnumber", NumberText(_milepostNumber), S(80f), 16) is { } typed && double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            _milepostNumber = Math.Round(number, 1);
        LineChoice("Put down", [(false, "One"), (true, "One every mile")], _milepostEvery, every => _milepostEvery = every);
        if (_milepostEvery)
            LineSlider("How many", ref _milepostCount, 2f, 50f, v => v.ToString("0", CultureInfo.InvariantCulture));
    }

    private void BuildingSettings()
    {
        if (!_buildingModelsRead)
            ReadBuildingModels();
        LineChoice("Place", [(BuildingAt.Roadside, "By a road"), (BuildingAt.Free, "Anywhere")], _buildingAt, at => _buildingAt = at);
        if (_buildingAt == BuildingAt.Roadside)
            LineSlider("Past the road's edge", ref _buildingOffset, 0f, 30f, v => Units.Length(v));
        LineSlider(_buildingAt == BuildingAt.Roadside ? "Turned from the road" : "Facing", ref _buildingTurn, 0f, 360f, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "°", 0.5f);
        LineList("Model", Models(_structureModels), _structureModel, model => _structureModel = model);
    }

    private const string LightPrefix = "light_", PolePrefix = "pole_";

    /// Whether the lineside model picked is a light or a utility pole, by how its name starts.
    private string LinesidePrefix => _linesideModel?.StartsWith(PolePrefix, StringComparison.OrdinalIgnoreCase) == true ? PolePrefix : LightPrefix;

    private void SetLinesidePrefix(string prefix)
    {
        if (!_linesideModelsRead)
            ReadLinesideModels();
        if (LinesidePrefix != prefix || _linesideModel is null)
            _linesideModel = _linesideModels.FirstOrDefault(m => m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) ?? _linesideModel;
    }

    private void PoleSettings()
    {
        if (_linesideMode == LinesideMode.Wire)
            return;
        if (!_linesideModelsRead)
            ReadLinesideModels();
        if (_linesideMode == LinesideMode.Fence)
            LineChoice("Kind", [(LightPrefix, "Lights"), (PolePrefix, "Utility poles")], LinesidePrefix, SetLinesidePrefix);
        LineList("Model", Models(_linesideModels.Where(m => m.StartsWith(LinesidePrefix, StringComparison.OrdinalIgnoreCase))), _linesideModel, model => _linesideModel = model);
        // (A row follows the track or a road.)
        LineChoice("Place", [(LinesideAt.Trackside, "By the track"), (LinesideAt.Roadside, "By a road"), (LinesideAt.Free, "Anywhere")], _linesideAt, at => _linesideAt = at,
            at => at != LinesideAt.Free || !Fencing);
        if (_linesideAt == LinesideAt.Trackside)
            LineSlider("Off the track", ref _linesideOffset, 1.5f, 40f, v => Units.Length(v));
        else if (_linesideAt == LinesideAt.Roadside)
            LineSlider("Past the road's edge", ref _linesideRoadOffset, 0.3f, 20f, v => Units.Length(v));
        if (Fencing)
            LineSlider("Spacing", ref _linesideSpacing, 3f, 300f, v => Units.Length(v));
    }

    private void TerrainSettings()
    {
        LineSlider("Size", ref _terrainSize, 2f, 200f, v => Units.Length(v));
        LineSlider("Strength", ref _terrainStrength, 0f, 1f, v => $"{v * 100f:0}%");
        if (_terrainBrush is not (TerrainBrush.Flatten or TerrainBrush.Slope))
            return;
        LineChoice("Height", [(false, "Ground"), (true, "Set")], _sampledHeight is not null, set => _sampledHeight = set ? GroundBelow() : null);
        if (_sampledHeight is not { } height)
            return;
        var perUnit = Units.Imperial ? (float)Units.MetresPerFoot : 1f;
        var shown = height / perUnit;
        if (LineNumber("", ref shown, 0.1f, 1f, Units.Imperial ? "%.2f ft" : "%.2f m") && float.IsFinite(shown))
            _sampledHeight = shown * perUnit;
    }

    /// The ground's height in the middle of the view, or under the camera where that's sky.
    private float GroundBelow()
    {
        if (_world.Terrain?.Source is not { } source)
            return 0f;
        var (origin, size) = (_viewport.Min, _viewport.Max - _viewport.Min);
        return Pick(origin + size * 0.5f, origin, size, source) is { } at ? (float)at.Y : source.HeightAt(_camera.X, _camera.Z);
    }

    private void PaintSettings()
    {
        if (!_coverPaint)
            LineChoice("Clear", [(CoverLayer.Ground, "Ground"), (CoverLayer.Vegetation, "Trees")], _coverLayer, layer => _coverLayer = layer);
        else if (_coverLayer == CoverLayer.Ground)
        {
            ReadGroundMaterials();
            LineList("Material", Models(_groundMaterials), _groundMaterial, material => _groundMaterial = material);
        }
        else
            LineList("Kind", Models(TileEdits.VegetationKinds), _vegetationKind, kind => _vegetationKind = kind);
        LineSlider("Size", ref _coverSize, 2f, 200f, v => Units.Length(v));
        LineSlider("Strength", ref _coverStrength, 0f, 1f, v => $"{v * 100f:0}%");
    }

    /// Downloading the map: which tiles, how fine, what comes with them; then fetching or deleting what's selected.
    private void MapSettings()
    {
        var busy = _download is not null;
        ImGui.BeginDisabled(busy);
        LineChoice("Click to", [(false, "Select"), (true, "Deselect")], _removeMode, SetRemoveMode);
        if (_removeMode && LineKey("Deselect marked"))
            DeselectMarked();
        LineChoice("Resolution", [(0, "Auto"), (1, "1 m"), (2, "8 m")], !_customDetail ? 0 : _customAs == Detail.Fine ? 1 : 2,
            detail => (_customDetail, _customAs) = (detail != 0, detail == 0 ? _customAs : detail == 1 ? Detail.Fine : Detail.Coarse));
        Kinds("Roads", RoadKinds, _roads);
        Kinds("Track", TrackKinds, _track);
        LineParts("Imagery", ("Aerial photos", _imagery, on => _imagery = on));
        ImGui.EndDisabled();

        LineFigure("Selected", SelectedText());
        if (_download is { } download)
        {
            Progress(DownloadProgress, download);
            if (LineKey(download.Cancelled ? "Cancelling" : "Cancel", !download.Cancelled))
                download.Cancel();
        }
        else
        {
            if (_downloadNote is { } note)
                LineFigure("", note);
            if (LineKey(_picked.Count == 0 ? "Download selected" : $"Download selected, {SizeText(EstimatedBytes())}", _picked.Count > 0))
                StartDownload();
        }

        if (_utilityFetch is { } fetch)
        {
            Progress(FetchProgress, fetch);
            if (LineKey(fetch.Cancelled ? "Cancelling utility lines" : "Cancel utility lines", !fetch.Cancelled))
                fetch.Cancel();
        }
        else
        {
            if (_utilityNote is { } note)
                LineFigure("", note);
            _utilitiesMissing ??= UtilityFetch.Missing(_downloaded).Count;
            if (LineKey(_utilitiesMissing > 0 ? $"Fetch utility lines, {_utilitiesMissing} tiles" : "Fetch utility lines", !busy && _utilitiesMissing > 0,
                    "OpenStreetMap's power and telephone lines, for the utility guides"))
                StartUtilityFetch(UtilityFetch.Missing(_downloaded));
        }

        if (_waterFetch is { } water)
        {
            Progress(WaterProgress, water);
            if (LineKey(water.Cancelled ? "Cancelling water" : "Cancel water", !water.Cancelled))
                water.Cancel();
        }
        else
        {
            if (_waterNote is { } note)
                LineFigure("", note);
            _waterMissing ??= WaterFetch.Missing(_downloaded).Count;
            if (LineKey(_waterMissing > 0 ? $"Fetch water, {_waterMissing} tiles" : "Fetch water", !busy && _waterMissing > 0,
                    "OpenStreetMap's lakes and rivers, their levels baked from the ground"))
                StartWaterFetch(WaterFetch.Missing(_downloaded));
        }

        if (LineKey("Delete selected", !busy && _picked.Keys.Any(_downloaded.ContainsKey), "Send the selected tiles' data to the Recycle Bin"))
            DeleteSelected();

        void Kinds(string label, string[] names, bool[] on)
        {
            var parts = new (string, bool, Action<bool>)[names.Length];
            for (var k = 0; k < names.Length; k++)
            {
                var kind = k;
                parts[k] = (names[k], on[k], v => on[kind] = v);
            }

            LineParts(label, parts);
        }

        void Progress<T>(Action<T, float> draw, T of)
        {
            var width = S(240f);
            ImGui.SetCursorScreenPos(LineRoom(width));
            draw(of, width);
        }
    }
}
