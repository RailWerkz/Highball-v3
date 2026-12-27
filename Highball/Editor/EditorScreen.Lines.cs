using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static Highball.World.TrackNetwork;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Lines window: what a line (a subdivision: the name its track carries) has that its track doesn't, kept in World.LineData
/// (Board/Lines.xml), each change a step to undo:
/// - Speeds: permanent speed ranges, from a place to a place on its track, for passenger and freight trains, both ways or one.
/// - Mileposts: anchors (a milepost at a place; with Ahead, an equation), milepost signs made between them every mile, and anchors
///   taken from the Milepost signs already there.
/// - Locations: stations, sidings, control points, OS points, yards and places beyond the route, each a point on the track, a name and a code.
/// - Detectors: defect detectors; and whistle posts made a quarter mile out from every crossing on the line.
/// - Signalling: Signal the line (a control point at every controlled junction without one, junctions within the line's interlocking
///   limit one control point; automatic blocks between them at braking distance), what it made marked so it can all be taken away
///   again; Check the line (PTC data and the dispatching board), into Problems; its track warrant stretches (dark territory: main
///   track from a place to a place, run on track warrants); and the line's signals in a table.
/// - Schedule: the trains that appear on the route, by the time they're due (EditorScreen.Schedule).
/// A place is picked with a click on the track in the view (Pick), after the button for what's placed.
public sealed partial class EditorScreen
{
    private const string LinesWindow = "Lines";

    private bool _showLines = true;
    private LineData? _lineData;
    private LineData Lines => _lineData ??= OpenLines();

    /// The route's line data as read; or, where its files can't be read, none, each of them copied aside first (logged), so what's saved
    /// over them can't lose what was in them.
    private LineData OpenLines()
    {
        if (LineData.TryLoad(_world.Track.RouteFolder) is { } lines)
            return lines;
        foreach (var file in LineData.FilesOf(_world.Track.RouteFolder))
            if (RailWerkz.Core.IO.Files.KeepAside(file) is { } aside)
                RailWerkz.Core.Logging.Log.Warn($"Line data: couldn't be read; {Path.GetFileName(file)} is kept as it was in {aside}");
        return new LineData();
    }

    /// The line shown (none: every line).
    private string _line = "";

    private enum LinesPage { Speeds, Mileposts, Locations, Industries, Yards, Detectors, Signalling, Symbols, Schedule }

    private LinesPage _linesPage;

    /// What the next click on the track places: a range's ends, an anchor, a location's ends, a detector, a spot's ends, a door, a yard
    /// track's ends, a track warrant stretch's ends.
    private enum LinePick { None, RangeFrom, RangeTo, Anchor, Location, Detector, SpotFrom, SpotTo, Door, YardFrom, YardTo, DarkFrom, DarkTo }

    private LinePick _linePick;
    private (double X, double Z) _pickedFrom;

    /// The line of the track the first end was picked on: what a range, location, spot or yard track is filed under, wherever its other
    /// end lands (a yard spans tracks of other names).
    private string _pickedLine = "";

    // (What's placed next: typed in the page.)
    private readonly ImInputString _rangePassenger = new(8, ""u8), _rangeFreight = new(8, ""u8), _rangeNote = new(64, ""u8);
    private LineWay _rangeWay = LineWay.Both;
    private readonly ImInputString _anchorMile = new(12, ""u8), _anchorAhead = new(12, ""u8);
    private LocationKind _locationKind = LocationKind.Station;
    private readonly ImInputString _locationName = new(64, ""u8), _locationCode = new(8, ""u8);
    private readonly ImInputString _detectorTrack = new(4, "1"u8), _detectorTalk = new(128, ""u8);
    private bool _detectorAei, _detectorHotBox = true, _detectorDragging = true, _detectorHighWide;

    /// A quarter mile: how far out from a crossing its whistle posts stand (metres).
    private const double WhistleOut = 402.336;

    /// The line names known: the subdivisions', the line data's, and the loaded track's (kept by the track's version).
    private (int Version, string[] Names) _lineNames = (-1, []);

    private string[] LineNames()
    {
        if (_lineNames.Version == _world.Track.Version)
            return _lineNames.Names;
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(SubdivisionTable.Keys);
        names.UnionWith(Lines.Lines());
        foreach (var segment in _world.Track.Segments.Values)
            if (segment.Name is { Length: > 0 } name)
                names.Add(name);
        _lineNames = (_world.Track.Version, [.. names]);
        return _lineNames.Names;
    }

    private bool OnLine(string line) => _line.Length == 0 || string.Equals(line, _line, StringComparison.OrdinalIgnoreCase);

    // --- Changes, to undo. ---

    /// The line data changed: a step to undo, saved.
    private void ChangeLines(Action<LineData> edit)
    {
        var before = Lines.Copy();
        edit(Lines);
        Lines.Save(_world.Track.RouteFolder);
        _linesVersion++;
        Keep(new EditStep(null, null, Lines: (before, Lines.Copy())));
    }

    /// Counted up each time the line data changes (for what's drawn from it to know).
    private int _linesVersion;

    /// The track and the line data changed together (signals made and marked): one step to undo.
    private void ChangeTrackAndLines(Action<LineData> edit)
    {
        var before = Lines.Copy();
        var top = _undo.Count > 0 ? _undo[^1] : null;
        BeginChange();
        edit(Lines);
        EndChange();
        Lines.Save(_world.Track.RouteFolder);
        _linesVersion++;
        if (_undo.Count > 0 && _undo[^1] != top)
            _undo[^1] = _undo[^1] with { Lines = (before, Lines.Copy()) };
        else
            Keep(new EditStep(null, null, Lines: (before, Lines.Copy())));
    }

    /// The line data put back as it was before a step, or after it (undo, redo).
    private void PutLines(LineData data)
    {
        _lineData = data.Copy();
        _lineData.Save(_world.Track.RouteFolder);
        _linesVersion++;
    }

    // --- Picking places on the track. ---

    /// Once a frame in 3D: with a place to pick, a click on the track picks it (Escape lets it go). Whether the pointer's its, so the
    /// tools under it don't pick anything too.
    private bool LinesInput(bool over)
    {
        if (_linePick == LinePick.None)
            return false;
        var io = ImGui.GetIO();
        if (!io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            _linePick = LinePick.None;
            return false;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left) || _world.Terrain is not { } terrain || _pointerGround is not { } ground)
            return over && !_fly.Looking;
        var (min, max) = _viewport;
        var source = terrain.Source;
        if (SegmentUnderPointer(io.MousePos, source, min, max - min) is not { } segment)
        {
            Say("Nothing placed: click on the track", RailWerkz.Core.Logging.Log.Level.Warn);
            return true;
        }

        var p = segment.Part.At(segment.Part.NearestShare(source.ToRoute(ground.X, ground.Z)));
        var line = segment.Name ?? _line;
        if (_line.Length == 0 && line.Length > 0)
            _line = line;
        var c = CultureInfo.InvariantCulture;
        if (_linePick is LinePick.SpotFrom or LinePick.SpotTo or LinePick.Door or LinePick.YardFrom or LinePick.YardTo)
        {
            PickPlace(_linePick, p, line);
            return true;
        }

        switch (_linePick)
        {
            case LinePick.RangeFrom:
                (_pickedFrom, _pickedLine, _linePick) = (p, line, LinePick.RangeTo);
                return true;
            case LinePick.DarkFrom:
                (_pickedFrom, _pickedLine, _linePick) = (p, line, LinePick.DarkTo);
                return true;
            case LinePick.DarkTo:
            {
                line = _pickedLine;
                var from = _pickedFrom;
                ChangeLines(d => d.Dark.Add(new DarkStretch(d.NextId++, line, from, p)));
                break;
            }
            case LinePick.RangeTo:
            {
                line = _pickedLine;
                var (passenger, freight) = (UserSpeed(_rangePassenger.ToString()), UserSpeed(_rangeFreight.ToString()));
                var (from, way, note) = (_pickedFrom, _rangeWay, _rangeNote.ToString());
                ChangeLines(d => d.Ranges.Add(new SpeedRange(d.NextId++, line, from, p, passenger, freight, way, note)));
                break;
            }
            case LinePick.Anchor:
            {
                if (!double.TryParse(_anchorMile.ToString(), NumberStyles.Float, c, out var mile))
                {
                    Say("Anchor not placed: its milepost isn't a number", RailWerkz.Core.Logging.Log.Level.Warn);
                    break;
                }

                double? ahead = double.TryParse(_anchorAhead.ToString(), NumberStyles.Float, c, out var a) ? a : null;
                ChangeLines(d => d.Anchors.Add(new MileAnchor(d.NextId++, line, p.X, p.Z, mile, ahead)));
                break;
            }
            case LinePick.Location:
            {
                var (kind, name, code) = (_locationKind, _locationName.ToString().Trim(), _locationCode.ToString().Trim().ToUpperInvariant());
                ChangeLines(d => d.Locations.Add(new LineLocation(d.NextId++, kind, name.Length > 0 ? name : KindName(kind), line, p, code)));
                break;
            }
            case LinePick.Detector:
            {
                var detector = new Detector(0, line, p.X, p.Z, _detectorTrack.ToString().Trim(), _detectorAei, _detectorHotBox, _detectorDragging, _detectorHighWide, _detectorTalk.ToString());
                ChangeLines(d => d.Detectors.Add(detector with { Id = d.NextId++ }));
                break;
            }
        }

        ShowLine(line);
        _linePick = LinePick.None;
        return true;
    }

    /// What's just been placed shown: the line shown switched to its line, if another's shown.
    private void ShowLine(string line)
    {
        if (!OnLine(line))
            _line = line;
    }

    /// A speed typed in the user's units, in mph (none: blank or not a number).
    private static double? UserSpeed(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v <= 0.0)
            return null;
        return Units.Imperial ? v : v / 1.609344;
    }

    private static string ShownSpeed(double? mph) =>
        mph is not { } v ? "" : (Units.Imperial ? v : v * 1.609344).ToString("0.#", CultureInfo.InvariantCulture);

    private static string SpeedUnit => Units.Imperial ? "mph" : "km/h";

    /// The places a mark's ends are joined through, along the track (walked from one to the other: TrackStretches.Between), every few
    /// metres; straight where they're not on track one reaches the other along (not kept: looked at again as track loads). Kept till the
    /// track changes.
    private readonly Dictionary<((double, double), (double, double)), List<(double X, double Z)>> _joins = [];
    private int _joinsVersion = -1;

    private List<(double X, double Z)> JoinPoints((double X, double Z) from, (double X, double Z) to)
    {
        if (_joinsVersion != _world.Track.Version)
        {
            _joins.Clear();
            _joinsVersion = _world.Track.Version;
        }

        if (_joins.TryGetValue((from, to), out var known))
            return known;
        var points = new List<(double X, double Z)> { from };
        if (TrackStretches.Between(_world.Track, from, to) is not { } stretch)
            return [from, to];
        foreach (var part in stretch.Parts)
        {
            var pieces = Math.Max(1, (int)Math.Ceiling(part.Length / 4.0));
            for (var k = 1; k <= pieces; k++)
                points.Add(part.At((double)k / pieces));
        }

        points.Add(to);
        return _joins[(from, to)] = points;
    }

    /// What the line data has, over the view: ranges (their ends joined), anchors, locations, detectors; the end picked first.
    private void DrawLineMarks(ImDrawListPtr draw)
    {
        if (!_showLines || !_world3D || _world.Terrain is not { } terrain)
            return;
        var source = terrain.Source;
        var (min, max) = _viewport;
        var (origin, size) = (min, max - min);
        draw.PushClipRect(min, max, true);
        void Mark((double X, double Z) p, Rgba color, string text)
        {
            p = Shown(p);
            if (Project(Ground(source, p), origin, size) is not { } at)
                return;
            draw.AddCircleFilled(at, S(5f), color);
            draw.AddCircle(at, S(5f), Rgba.Hex(0x101114), 0, 1f);
            if (text.Length > 0)
            {
                Canvas.Text(draw, Mono, S(12f), at + new float2(S(9f) + 1f, -S(7f) + 1f), Rgba.Hex(0x000000, 0.6f), text);
                Canvas.Text(draw, Mono, S(12f), at + new float2(S(9f), -S(7f)), Rgba.White, text);
            }
        }

        // (Along the track from one end to the other, where it's walked from one to the other; else straight.)
        void Join((double X, double Z) a, (double X, double Z) b, Rgba color)
        {
            var (from, to) = (Shown(a), Shown(b));
            float2? last = null;
            foreach (var p in JoinPoints(from, to))
            {
                var q = Project(Ground(source, p), origin, size);
                if (q is { } q1 && last is { } l)
                    draw.AddLine(l, q1, color, S(2f));
                last = q;
            }
        }

        var data = Lines;
        var speedColor = Rgba.Hex(0xF29B38);
        foreach (var r in data.Ranges.Where(r => OnLine(r.Line)))
        {
            Join(r.From, r.To, speedColor);
            var text = $"{ShownSpeed(r.Passenger)}/{ShownSpeed(r.Freight)}{(r.Way == LineWay.Both ? "" : r.Way == LineWay.Forward ? " >" : " <")}";
            Mark(r.From, speedColor, text);
            Mark(r.To, speedColor, "");
        }

        foreach (var a in data.Anchors.Where(a => OnLine(a.Line)))
            Mark((a.X, a.Z), Rgba.Hex(0x3DC2F2), a.Ahead is { } ahead ? string.Create(CultureInfo.InvariantCulture, $"MP {a.Mile:0.###} = {ahead:0.###}") : string.Create(CultureInfo.InvariantCulture, $"MP {a.Mile:0.###}"));
        foreach (var l in data.Locations.Where(l => OnLine(l.Line)))
            Mark(l.At, Rgba.Hex(0x8BD46A), l.Name);

        foreach (var d in data.Dark.Where(d => OnLine(d.Line)))
        {
            Join(d.From, d.To, Rgba.Hex(0xB18CF2));
            Mark(d.From, Rgba.Hex(0xB18CF2), "Track warrant");
            Mark(d.To, Rgba.Hex(0xB18CF2), "");
        }

        foreach (var d in data.Detectors.Where(d => OnLine(d.Line)))
            Mark((d.X, d.Z), Rgba.Hex(0xE5484D), $"Detector trk {d.Track}");
        DrawPlaceMarks(Join, Mark);
        if (_linePick is LinePick.RangeTo or LinePick.SpotTo or LinePick.YardTo or LinePick.DarkTo)
            Mark(_pickedFrom, Accent, "");
        DrawPickedMark(draw, source, origin, size);
        draw.PopClipRect();
    }

    // --- The window. ---

    private void DrawLines()
    {
        var c = CultureInfo.InvariantCulture;
        var width = ImGui.GetContentRegionAvail().X;
        // (EDITOR_V4 has the line, and the pages, over the view: the route's tools.)
        var here = !_v4 || _v5;
        if (here)
            ImGui.SetNextItemWidth(Math.Min(width, S(260f)));
        if (here && ImGui.BeginCombo("##linesline", _line.Length == 0 ? "Every line" : _line))
        {
            if (ImGui.Selectable("Every line", _line.Length == 0))
                _line = "";
            foreach (var name in LineNames())
                if (ImGui.Selectable(name, string.Equals(name, _line, StringComparison.OrdinalIgnoreCase)))
                    _line = name;
            ImGui.EndCombo();
        }

        foreach (var page in here ? Enum.GetValues<LinesPage>() : [])
        {
            ImGui.SameLine(0f, page == LinesPage.Speeds ? S(14f) : S(4f));
            if (Segment($"{page}##linespage", _linesPage == page, new float2(0f, 0f), Accent))
                (_linesPage, _linePick) = (page, LinePick.None);
        }

        if (here)
            ImGui.Separator();
        switch (_linesPage)
        {
            case LinesPage.Speeds: SpeedsPage(c); break;
            case LinesPage.Mileposts: MilepostsPage(c); break;
            case LinesPage.Locations: LocationsPage(); break;
            case LinesPage.Industries: IndustriesPage(); break;
            case LinesPage.Yards: YardsPage(); break;
            case LinesPage.Detectors: DetectorsPage(); break;
            case LinesPage.Signalling: SignallingPage(c); break;
            case LinesPage.Symbols: SymbolsPage(); break;
            case LinesPage.Schedule: SchedulePage(); break;
        }
    }

    /// Arms a pick: the next click on the track places it (in 3D, with the Look tool, so no other tool takes the click).
    private void Arm(LinePick pick)
    {
        if (!_world3D)
        {
            Say("Places are picked in the 3D view", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        SetTool(Tool.Look);
        _linePick = pick;
    }

    /// A table of a line data list: each row its cells, a click going to it, Delete on the row taking it away.
    private void EntryTable<T>(string id, string[] heads, List<T> items, Func<T, string[]> cells, Func<T, (double X, double Z)> at, Action<T> remove)
    {
        if (!ImGui.BeginTable(id, heads.Length + 1, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new float2(0f, Math.Max(S(80f), ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var head in heads)
            ImGui.TableSetupColumn(head);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, S(60f));
        HeadersRow();
        T? gone = default;
        var removing = false;
        for (var k = 0; k < items.Count; k++)
        {
            var item = items[k];
            var row = cells(item);
            ImGui.TableNextRow();
            for (var n = 0; n < row.Length; n++)
            {
                ImGui.TableSetColumnIndex(n);
                if (n == 0)
                {
                    if (ImGui.Selectable($"{row[0]}##{id}{k}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap))
                        GoTo(at(item));
                }
                else
                    ImGui.TextColored(Text.Float4, row[n]);
            }

            ImGui.TableSetColumnIndex(row.Length);
            if (ImGui.SmallButton($"Delete##{id}{k}"))
                (gone, removing) = (item, true);
        }

        ImGui.EndTable();
        if (removing && gone is not null)
            remove(gone);
    }

    private void SpeedsPage(CultureInfo c)
    {
        ImGui.SetNextItemWidth(S(80f));
        ImGui.InputText($"Passenger {SpeedUnit}##rangep", _rangePassenger, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(80f));
        ImGui.InputText($"Freight {SpeedUnit}##rangef", _rangeFreight, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        foreach (var way in Enum.GetValues<LineWay>())
        {
            if (Segment($"{(way == LineWay.Both ? "Both ways" : way == LineWay.Forward ? "First to second" : "Second to first")}##rangeway", _rangeWay == way, new float2(0f, 0f), Accent))
                _rangeWay = way;
            ImGui.SameLine(0f, S(4f));
        }

        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(160f));
        ImGui.InputText("Note##rangenote", _rangeNote, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        SameRow("Place range##rangeplace", S(12f));
        ImGui.BeginDisabled(UserSpeed(_rangePassenger.ToString()) is null && UserSpeed(_rangeFreight.ToString()) is null);
        if (Segment("Place range##rangeplace", _linePick is LinePick.RangeFrom or LinePick.RangeTo, new float2(0f, 0f), Accent))
            Arm(LinePick.RangeFrom);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(_line.Length == 0);
        SameRow("Make speed signs", S(12f));
        if (Press("Make speed signs##speedsigns"))
            MakeSpeedSigns(_line);
        var signs = _line.Length > 0 && Lines.AutoSigns.TryGetValue(SpeedSignKey(_line), out var madeSigns) ? madeSigns.Count(_world.Track.Objects.ContainsKey) : 0;
        SameRow($"Remove speed signs ({signs})", S(4f));
        ImGui.BeginDisabled(signs == 0);
        if (Press($"Remove speed signs ({signs})##unspeedsigns"))
            ChangeTrackAndLines(d => RemoveMadeSigns(d, SpeedSignKey(_line)));
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        // (In the old editor, on its Track menu.)
        if (_v4)
        {
            SameRow("Fill from OpenStreetMap", S(12f));
            if (Press("Fill from OpenStreetMap##speedsaudit"))
                _showAudit = true;
        }

        var ranges = Lines.Ranges.Where(r => OnLine(r.Line)).ToList();
        EntryTable("##ranges", ["Id", "Line", "Passenger", "Freight", "Way", "Length", "Note"], ranges,
            r => [r.Id.ToString(c), r.Line, ShownSpeed(r.Passenger), ShownSpeed(r.Freight), r.Way.ToString(),
                Units.Length(Math.Sqrt((r.To.X - r.From.X) * (r.To.X - r.From.X) + (r.To.Z - r.From.Z) * (r.To.Z - r.From.Z))), r.Note],
            r => r.From, r => ChangeLines(d => d.Ranges.RemoveAll(x => x.Id == r.Id)));
    }

    private void MilepostsPage(CultureInfo c)
    {
        ImGui.SetNextItemWidth(S(90f));
        ImGui.InputText("Milepost##anchormile", _anchorMile, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(90f));
        ImGui.InputText("Ahead (equation)##anchorahead", _anchorAhead, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        SameRow("Place anchor##anchorplace", S(12f));
        if (Segment("Place anchor##anchorplace", _linePick == LinePick.Anchor, new float2(0f, 0f), Accent))
            Arm(LinePick.Anchor);
        ImGui.BeginDisabled(_line.Length == 0);
        SameRow("Anchors from milepost signs##anchorimport", S(12f));
        if (Press("Anchors from milepost signs##anchorimport"))
            AnchorsFromSigns(_line);
        SameRow("Make milepost signs##anchorsigns", S(4f));
        if (Press("Make milepost signs##anchorsigns"))
            MakeMilepostSigns(_line);
        var made = _line.Length > 0 && Lines.AutoSigns.TryGetValue(_line, out var signs) ? signs.Count(_world.Track.Objects.ContainsKey) : 0;
        SameRow($"Remove made signs ({made})##anchorunmake", S(4f));
        ImGui.BeginDisabled(made == 0);
        if (Press($"Remove made signs ({made})##anchorunmake"))
            ChangeTrackAndLines(d => RemoveMadeSigns(d, _line));
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        var anchors = Lines.Anchors.Where(a => OnLine(a.Line)).OrderBy(a => a.Line).ThenBy(a => a.Mile).ToList();
        EntryTable("##anchors", ["Id", "Line", "Milepost", "Ahead"], anchors,
            a => [a.Id.ToString(c), a.Line, a.Mile.ToString("0.###", c), a.Ahead?.ToString("0.###", c) ?? ""],
            a => (a.X, a.Z), a => ChangeLines(d => d.Anchors.RemoveAll(x => x.Id == a.Id)));
    }

    private void LocationsPage()
    {
        ImGui.SetNextItemWidth(S(150f));
        if (ImGui.BeginCombo("##locationkind", KindName(_locationKind)))
        {
            foreach (var kind in Enum.GetValues<LocationKind>())
                if (ImGui.Selectable(KindName(kind), kind == _locationKind))
                    _locationKind = kind;
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(200f));
        ImGui.InputText("Name##locationname", _locationName, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(70f));
        ImGui.InputText("Code##locationcode", _locationCode, ImGuiInputTextFlags.CharsUppercase, null, IntPtr.Zero);
        SameRow("Place location##locationplace", S(12f));
        if (Segment("Place location##locationplace", _linePick == LinePick.Location, new float2(0f, 0f), Accent))
            Arm(LinePick.Location);
        var locations = Lines.Locations.Where(l => OnLine(l.Line)).OrderBy(l => l.Line).ThenBy(l => l.Name).ToList();
        // (As wide as its columns: the kind (clicked, to go to it), name, code, line.)
        var (kinds, _) = Screens.FitColumns.Of(["Kind", "Line"], locations.Select(l => new[] { KindName(l.Kind), l.Line }));
        float[] widths = [kinds[0], S(200f), S(70f), kinds[1], S(300f), ImGui.CalcTextSize("Delete").X + ImGui.GetStyle().FramePadding.X * 2f];
        var cell = ImGui.GetStyle().CellPadding.X * 2f;
        var width = widths.Sum() + (cell + 1f) * widths.Length + ImGui.GetStyle().ScrollbarSize + 2f;
        if (!ImGui.BeginTable("##locations", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY,
                new float2(width, Math.Max(S(80f), ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        string[] heads = ["Kind", "Name", "Code", "Line", "Reaches", ""];
        for (var k = 0; k < heads.Length; k++)
            ImGui.TableSetupColumn(heads[k], ImGuiTableColumnFlags.WidthFixed, widths[k]);
        HeadersRow();
        LineLocation? gone = null;
        foreach (var l in locations)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            ImGui.AlignTextToFramePadding();
            if (ImGui.Selectable($"{KindName(l.Kind)}##location{l.Id}", false))
                GoTo(l.At);
            ImGui.TableSetColumnIndex(1);
            if (TextBox($"locationname{l.Id}", l.Name, -1f) is { Length: > 0 } name && name != l.Name)
                ChangeLines(d => Replace(d.Locations, l, l with { Name = name }));
            ImGui.TableSetColumnIndex(2);
            if (TextBox($"locationcode{l.Id}", l.Code, -1f, 8) is { } code && code.ToUpperInvariant() != l.Code)
                ChangeLines(d => Replace(d.Locations, l, l with { Code = code.ToUpperInvariant() }));
            ImGui.TableSetColumnIndex(3);
            ImGui.TextColored(Text.Float4, l.Line);
            // (Off the world, the places beyond reached through it: the codes and names trains bound there carry.)
            ImGui.TableSetColumnIndex(4);
            if (l.Kind == LocationKind.Beyond && TextBox($"locationreaches{l.Id}", l.Reaches, -1f, 1024) is { } reaches && reaches != l.Reaches)
                ChangeLines(d => Replace(d.Locations, l, l with { Reaches = reaches }));
            ImGui.TableSetColumnIndex(5);
            if (Press($"Delete##locationdel{l.Id}"))
                gone = l;
        }

        ImGui.EndTable();
        if (gone is not null)
            ChangeLines(d => d.Locations.RemoveAll(x => x.Id == gone.Id));
    }

    private static string KindName(LocationKind kind) => kind switch
    {
        LocationKind.ControlPoint => "Control point",
        LocationKind.OsPoint => "OS point",
        LocationKind.Beyond => "Off World",
        _ => kind.ToString(),
    };

    private void DetectorsPage()
    {
        ImGui.SetNextItemWidth(S(50f));
        ImGui.InputText("Track##dettrack", _detectorTrack, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        ImGui.Checkbox("AEI##detaei", ref _detectorAei);
        ImGui.SameLine(0f, S(8f));
        ImGui.Checkbox("Hot box##dethot", ref _detectorHotBox);
        ImGui.SameLine(0f, S(8f));
        ImGui.Checkbox("Dragging##detdrag", ref _detectorDragging);
        ImGui.SameLine(0f, S(8f));
        ImGui.Checkbox("High/wide##dethigh", ref _detectorHighWide);
        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(200f));
        ImGui.InputText("Talk##dettalk", _detectorTalk, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        SameRow("Place detector##detplace", S(12f));
        if (Segment("Place detector##detplace", _linePick == LinePick.Detector, new float2(0f, 0f), Accent))
            Arm(LinePick.Detector);
        ImGui.BeginDisabled(_line.Length == 0);
        SameRow("Make whistle posts##whistles", S(12f));
        if (Press("Make whistle posts##whistles"))
            MakeWhistlePosts(_line);
        var whistles = _line.Length > 0 && Lines.AutoSigns.TryGetValue(WhistleKey(_line), out var made) ? made.Count(_world.Track.Objects.ContainsKey) : 0;
        SameRow($"Remove whistle posts ({whistles})##unwhistles", S(4f));
        ImGui.BeginDisabled(whistles == 0);
        if (Press($"Remove whistle posts ({whistles})##unwhistles"))
            ChangeTrackAndLines(d => RemoveMadeSigns(d, WhistleKey(_line)));
        ImGui.EndDisabled();
        ImGui.EndDisabled();
        var c = CultureInfo.InvariantCulture;
        var detectors = Lines.Detectors.Where(d => OnLine(d.Line)).ToList();
        EntryTable("##detectors", ["Id", "Line", "Track", "AEI", "Checks", "Talk"], detectors,
            d => [d.Id.ToString(c), d.Line, d.Track, d.Aei ? "Yes" : "No",
                string.Join(", ", new[] { d.HotBox ? "hot box" : null, d.Dragging ? "dragging" : null, d.HighWide ? "high/wide" : null }.OfType<string>()), d.Talk],
            d => (d.X, d.Z), d => ChangeLines(x => x.Detectors.RemoveAll(y => y.Id == d.Id)));
    }

    // --- Mileposts made. ---

    /// Anchors taken from the Milepost signs beside the line's loaded track: one at each, where it's beside the track, with its number
    /// (those already anchored within a few metres left as they are).
    private void AnchorsFromSigns(string line)
    {
        var found = new List<(double X, double Z, double Mile)>();
        foreach (var sign in _world.Track.Objects.Values)
        {
            if (sign.Kind != ObjectKind.Sign || sign.Model != SignMeshes.Milepost || Mileposts.NumberOf(sign.Text) is not { } number)
                continue;
            if (_world.Track.SegmentsNear((sign.X, sign.Z), 30.0).Where(s => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase))
                    .MinBy(s => s.Part.DistanceTo((sign.X, sign.Z))) is not { } on)
                continue;
            var p = on.Part.At(on.Part.NearestShare((sign.X, sign.Z)));
            if (Lines.Anchors.Any(a => string.Equals(a.Line, line, StringComparison.OrdinalIgnoreCase) && Math.Abs(a.X - p.X) < 5.0 && Math.Abs(a.Z - p.Z) < 5.0))
                continue;
            found.Add((p.X, p.Z, number));
        }

        if (found.Count == 0)
        {
            Say($"No milepost signs beside {line}'s track that aren't anchored already", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        ChangeLines(d =>
        {
            foreach (var (x, z, mile) in found)
                d.Anchors.Add(new MileAnchor(d.NextId++, line, x, z, mile));
        });
        Say($"{found.Count} anchors taken from {line}'s milepost signs");
    }

    /// The line's made signs taken away (those still there), and forgotten.
    private void RemoveMadeSigns(LineData data, string key)
    {
        if (!data.AutoSigns.TryGetValue(key, out var made))
            return;
        foreach (var id in made)
            if (_world.Track.Objects.TryGetValue(id, out var sign))
                _world.Track.RemoveObject(sign);
        data.AutoSigns.Remove(key);
    }

    /// The track from one place on a segment to another place, walked straight on either way (as far as it goes): how far along it is,
    /// and the way to walk; or none, if it isn't found within so far.
    private static (double Length, bool Forward)? WalkTo(TrackSegment segment, double t, (double X, double Z) to, double reach)
    {
        foreach (var forward in (ReadOnlySpan<bool>)[true, false])
        {
            var walked = 0.0;
            foreach (var (_, part) in Walk(segment, t, forward))
            {
                if (part.DistanceTo(to) < LineData.OnTrack)
                    return (walked + part.NearestShare(to) * part.Length, forward);
                walked += part.Length;
                if (walked > reach)
                    break;
            }
        }

        return null;
    }

    /// Milepost signs made along the line from its anchors: between each anchor and the next by milepost (found along the track
    /// straight on from it), one at every whole mile, the miles scaled to the track's length between them; the line's own made signs
    /// taken away first. Each beside the track on the left as the mileposts count, facing the trains that count them up.
    private void MakeMilepostSigns(string line)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var anchors = Lines.Anchors.Where(a => string.Equals(a.Line, line, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Mile).ToList();
        if (anchors.Count < 2)
        {
            Say($"No milepost signs made: {line} needs two anchors at least", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        var prefix = SubdivisionTable.TryGetValue(line, out var info) ? info.Prefix : "";
        var height = HeightAt(terrain.Source);
        var (made, missed) = (0, 0);
        ChangeTrackAndLines(d =>
        {
            RemoveMadeSigns(d, line);
            var ids = LineData.Of(d.AutoSigns, line);
            for (var k = 0; k + 1 < anchors.Count; k++)
            {
                var (a, b) = (anchors[k], anchors[k + 1]);
                var (from, to) = (a.Ahead ?? a.Mile, b.Mile);
                if (to <= from)
                    continue;
                if (_world.Track.SegmentsNear((a.X, a.Z), LineData.OnTrack).MinBy(s => s.Part.DistanceTo((a.X, a.Z))) is not { } start)
                {
                    missed++;
                    continue;
                }

                var t = start.Part.NearestShare((a.X, a.Z));
                if (WalkTo(start, t, (b.X, b.Z), (to - from) * Units.MetresPerMile * 1.6 + 500.0) is not { } path)
                {
                    missed++;
                    continue;
                }

                var scale = path.Length / ((to - from) * Units.MetresPerMile);
                var miles = new List<double>();
                for (var m = Math.Floor(from) + 1.0; m < to - 1e-6; m++)
                    miles.Add(m);
                if (k == 0 && Math.Abs(from - Math.Round(from)) < 1e-6)
                    miles.Insert(0, Math.Round(from));
                if (k + 2 == anchors.Count && Math.Abs(to - Math.Round(to)) < 1e-6)
                    miles.Add(Math.Round(to));
                var walked = 0.0;
                var next = 0;
                foreach (var (_, part) in Walk(start, t, path.Forward))
                {
                    while (next < miles.Count && (miles[next] - from) * Units.MetresPerMile * scale <= walked + part.Length + 1e-6)
                    {
                        var share = Math.Clamp(((miles[next] - from) * Units.MetresPerMile * scale - walked) / Math.Max(part.Length, 1e-9), 0.0, 1.0);
                        var way = part.DirectionAt(share);
                        var (x, z) = Beside(part.At(share), way, true, _signTrackOffset);
                        var heading = FacingBy(ObjectKind.Sign, SignMeshes.Milepost, BearingOf((-way.X, -way.Z)), way, true);
                        var sign = _world.Track.PlaceObject(new RouteObject
                        {
                            Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = x, Y = height(x, z), Z = z, Heading = heading, Offset = _signTrackOffset,
                            Text = $"{prefix}\n{NumberText(miles[next])}",
                        });
                        ids.Add(sign.Id);
                        made++;
                        next++;
                    }

                    walked += part.Length;
                    if (next >= miles.Count || walked > path.Length + 1.0)
                        break;
                }
            }
        });
        Say(missed == 0 ? $"{made} milepost signs made on {line}" : $"{made} milepost signs made on {line}; {missed} stretches between anchors not found along the track",
            missed == 0 ? RailWerkz.Core.Logging.Log.Level.Info : RailWerkz.Core.Logging.Log.Level.Warn);
    }

    private static string WhistleKey(string line) => "Whistle|" + line;

    /// Whistle posts made for every crossing on the line's loaded track: a quarter mile out each way along each track it crosses (none
    /// where the track ends first), on the right of the trains coming to it, facing them; the line's made whistle posts taken away first.
    private void MakeWhistlePosts(string line)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var height = HeightAt(terrain.Source);
        var made = 0;
        ChangeTrackAndLines(d =>
        {
            RemoveMadeSigns(d, WhistleKey(line));
            var ids = LineData.Of(d.AutoSigns, WhistleKey(line));
            foreach (var crossing in _world.Track.Objects.Values.Where(o => o.Kind == ObjectKind.Crossing).ToList())
                foreach (var segment in _world.Track.SegmentsNear((crossing.X, crossing.Z), 6.0)
                             .Where(s => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase) && s.Part.DistanceTo((crossing.X, crossing.Z)) < 6.0))
                {
                    var t = segment.Part.NearestShare((crossing.X, crossing.Z));
                    foreach (var forward in (ReadOnlySpan<bool>)[true, false])
                    {
                        var walked = 0.0;
                        foreach (var (_, part) in Walk(segment, t, forward))
                        {
                            if (walked + part.Length < WhistleOut)
                            {
                                walked += part.Length;
                                continue;
                            }

                            var share = (WhistleOut - walked) / Math.Max(part.Length, 1e-9);
                            var way = part.DirectionAt(share);
                            // (Trains coming to the crossing go against the way walked out: their right is its left.)
                            var (x, z) = Beside(part.At(share), way, true, _signTrackOffset);
                            var heading = FacingBy(ObjectKind.Sign, SignMeshes.WhistlePost, BearingOf(way), (-way.X, -way.Z), false);
                            var sign = _world.Track.PlaceObject(new RouteObject
                            {
                                Kind = ObjectKind.Sign, Model = SignMeshes.WhistlePost, X = x, Y = height(x, z), Z = z, Heading = heading, Offset = _signTrackOffset,
                            });
                            ids.Add(sign.Id);
                            made++;
                            break;
                        }
                    }
                }
        });
        Say($"{made} whistle posts made on {line}");
    }

    // --- Signalling. ---

    /// Whether a junction's one a line's dispatcher works: one of its legs (or a diamond's crossing) on the line, and set as controlled
    /// or with a leg on main track and every leg on running track.
    private bool ControlledOn(TrackJunction junction, string line)
    {
        var legs = junction.Legs.Concat(junction.Crossing).Select(id => _world.Track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>().ToList();
        if (legs.Count == 0 || !legs.Any(s => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase)))
            return false;
        return junction.Controlled || legs.Any(s => s.TrackType == "Main") && legs.All(s => s.TrackType is "Main" or "Branch" or "Siding" or "Controlled Yard");
    }

    /// Whether a controlled signal stands within so far of a place (its joint).
    private bool ControlledSignalNear((double X, double Z) at, double reach) =>
        _world.Track.Signals.Values.Any(s => s.Kind == SignalKind.Controlled && _world.Track.Nodes.TryGetValue(s.Joint, out var joint) &&
                                             (joint.X - at.X) * (joint.X - at.X) + (joint.Z - at.Z) * (joint.Z - at.Z) < reach * reach);

    /// What Signal the line would do on its loaded track: the groups of controlled junctions without a control point (each one control
    /// point), and the stretches of main track between control points with no signals in them yet.
    private (List<List<TrackJunction>> Points, List<TrackSegment> Stretches) SignalPlan(string line)
    {
        var limit = Lines.InterlockingOf(line);
        var junctions = _world.Track.Junctions.Values.Where(j => ControlledOn(j, line)).ToList();
        // (Junctions within the interlocking limit of each other: one group, grown from each in turn.)
        var groups = new List<List<TrackJunction>>();
        var left = new HashSet<TrackJunction>(junctions);
        foreach (var first in junctions)
        {
            if (!left.Remove(first))
                continue;
            var group = new List<TrackJunction> { first };
            for (var k = 0; k < group.Count; k++)
                foreach (var other in left.ToList())
                    if ((other.At.X - group[k].At.X) * (other.At.X - group[k].At.X) + (other.At.Z - group[k].At.Z) * (other.At.Z - group[k].At.Z) < limit * limit)
                    {
                        left.Remove(other);
                        group.Add(other);
                    }
            if (!group.Any(j => ControlledSignalNear(_world.Track.WhereIs(j), limit + ControlPointReachExtra)))
                groups.Add(group);
        }

        // (Each stretch of the line's main track once: one with any signal inside it already left as it is.)
        var stretches = new List<TrackSegment>();
        var seen = new HashSet<TrackSegment>();
        foreach (var segment in _world.Track.Segments.Values)
        {
            if (seen.Contains(segment) || segment.TrackType != "Main" || segment.Leg || !string.Equals(segment.Name, line, StringComparison.OrdinalIgnoreCase))
                continue;
            var stretch = _world.Track.StretchOf(segment);
            seen.UnionWith(stretch.Select(s => s.Item1));
            // (Its inner nodes: those two of its segments meet at; a signal at one is a signal inside it.)
            var inner = stretch.SelectMany(p => (TrackNode[])[p.Item1.From, p.Item1.To]).GroupBy(n => n.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            var signalled = _world.Track.Signals.Values.Any(s => inner.Contains(s.Joint));
            if (!signalled && stretch.Sum(s => s.Item1.Part.Length) > 300.0)
                stretches.Add(segment);
        }

        return (groups, stretches);
    }

    /// How far past the interlocking limit a control point's signals may stand from its junctions (its joints are clear of them).
    private const double ControlPointReachExtra = 120.0;

    private (string Line, int Version, List<List<TrackJunction>> Points, List<TrackSegment> Stretches)? _signalPlan;

    /// The line signalled: its plan done, as one step; what it made marked as the line's.
    private void SignalLine(string line)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var (points, stretches) = SignalPlan(line);
        var height = HeightAt(terrain.Source);
        var signalsBefore = _world.Track.Signals.Keys.ToHashSet();
        var jointsBefore = _world.Track.Nodes.Values.Where(n => n.CircuitJoint).Select(n => n.Id).ToHashSet();
        var (made, blocks) = (0, 0);
        ChangeTrackAndLines(d =>
        {
            foreach (var group in points)
                if (_world.Track.Junctions.ContainsKey(group[0].Id) && !ControlledSignalNear(_world.Track.WhereIs(group[0]), d.InterlockingOf(line) + ControlPointReachExtra))
                {
                    _world.Track.MakeControlPoint(_world.Track.Junctions[group[0].Id], _signalType, height);
                    made++;
                }

            foreach (var segment in stretches)
                if (_world.Track.Segments.ContainsKey(segment.Id))
                    blocks += _world.Track.SignalStretch(segment, _signalType, height).Blocks;
            LineData.Of(d.AutoSignals, line).UnionWith(_world.Track.Signals.Keys.Where(id => !signalsBefore.Contains(id)));
            LineData.Of(d.AutoJoints, line).UnionWith(_world.Track.Nodes.Values.Where(n => n.CircuitJoint && !jointsBefore.Contains(n.Id)).Select(n => n.Id));
        });
        _signalPlan = null;
        Say($"{line} signalled: {made} control points, {blocks} automatic blocks");
    }

    /// What Signal the line made on it taken away: its signals, then its joints (where nothing else stands on them).
    private void UnsignalLine(string line)
    {
        if (_world.Terrain is not { } terrain)
            return;
        var height = HeightAt(terrain.Source);
        var (signals, joints) = (0, 0);
        ChangeTrackAndLines(d =>
        {
            foreach (var id in d.AutoSignals.GetValueOrDefault(line) ?? [])
                if (_world.Track.Signals.TryGetValue(id, out var signal))
                {
                    _world.Track.RemoveSignal(signal);
                    signals++;
                }

            foreach (var id in d.AutoJoints.GetValueOrDefault(line) ?? [])
                if (_world.Track.Nodes.TryGetValue(id, out var joint) && joint.CircuitJoint && !_world.Track.Signals.Values.Any(s => s.Joint == id))
                {
                    _world.Track.RemoveJoint(joint, height);
                    joints++;
                }

            d.AutoSignals.Remove(line);
            d.AutoJoints.Remove(line);
        });
        Say($"Signalling made on {line} taken away: {signals} signals, {joints} joints");
    }

    private void SignallingPage(CultureInfo c)
    {
        // (EDITOR_V4 has it with the signals' tools: Test signals.)
        if (!_v4)
            PreviewRows();
        if (_line.Length == 0)
            return;
        var line = _line;
        // (The interlocking limit, in feet or metres.)
        var perUnit = Units.Imperial ? Units.MetresPerFoot : 1.0;
        var shown = (float)(Lines.InterlockingOf(line) / perUnit);
        ImGui.SetNextItemWidth(S(110f));
        if (ImGui.InputFloat(Units.Imperial ? "Interlocking limit (ft)##interlock" : "Interlocking limit (m)##interlock", ref shown, 0f, 0f, "%.0f",
                ImGuiInputTextFlags.EnterReturnsTrue) && shown > 0f)
        {
            var metres = shown * perUnit;
            ChangeLines(d => d.Interlocking[line] = metres);
            _signalPlan = null;
        }

        ImGui.SameLine(0f, S(14f));
        if (_signalPlan is not { } plan || plan.Line != line || plan.Version != _world.Track.Version)
        {
            var (points, stretches) = SignalPlan(line);
            _signalPlan = plan = (line, _world.Track.Version, points, stretches);
        }

        ImGui.TextColored(Text.Float4, string.Create(c, $"To make: {plan.Points.Count} control points, {plan.Stretches.Count} stretches of automatic blocks"));
        SameRow("Signal the line##signalline", S(14f));
        ImGui.BeginDisabled(plan.Points.Count == 0 && plan.Stretches.Count == 0);
        if (Press("Signal the line##signalline"))
            SignalLine(line);
        ImGui.EndDisabled();
        var made = (Lines.AutoSignals.GetValueOrDefault(line)?.Count(_world.Track.Signals.ContainsKey) ?? 0);
        SameRow($"Remove made signalling ({made})##unsignalline", S(4f));
        ImGui.BeginDisabled(made == 0);
        if (Press($"Remove made signalling ({made})##unsignalline"))
            UnsignalLine(line);
        ImGui.EndDisabled();
        SameRow("Check the line##checkline", S(14f));
        if (Press("Check the line##checkline"))
            CheckLine(line);

        // (Its dark territory: stretches of main run on track warrants.)
        if (Segment("Place track warrant stretch##darkplace", _linePick is LinePick.DarkFrom or LinePick.DarkTo, new float2(0f, 0f), Accent))
            Arm(LinePick.DarkFrom);
        var dark = Lines.Dark.Where(d => string.Equals(d.Line, line, StringComparison.OrdinalIgnoreCase)).OrderBy(d => d.Id).ToList();
        if (dark.Count > 0 && ImGui.BeginTable("##linedark", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV,
                new float2(0f, ImGui.GetFrameHeight() * (Math.Min(dark.Count, 4) + 1))))
        {
            foreach (var head in (ReadOnlySpan<string>)["Track warrant", "Length"])
                ImGui.TableSetupColumn(head);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, S(60f));
            HeadersRow();
            DarkStretch? gone = null;
            foreach (var d in dark)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.Selectable($"{d.Id.ToString(c)}##dark{d.Id}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap))
                    GoTo(d.From);
                ImGui.TableSetColumnIndex(1);
                ImGui.TextColored(Text.Float4, Units.Length(Math.Sqrt((d.To.X - d.From.X) * (d.To.X - d.From.X) + (d.To.Z - d.From.Z) * (d.To.Z - d.From.Z))));
                ImGui.TableSetColumnIndex(2);
                if (ImGui.SmallButton($"Delete##darkdel{d.Id}"))
                    gone = d;
            }

            ImGui.EndTable();
            if (gone is not null)
                ChangeLines(d => d.Dark.RemoveAll(x => x.Id == gone.Id));
        }

        // (The line's signals.)
        var auto = Lines.AutoSignals.GetValueOrDefault(line) ?? [];
        var rows = _world.Track.Signals.Values
            .Select(s => (Signal: s, Joint: _world.Track.Nodes.GetValueOrDefault(s.Joint)))
            .Where(r => r.Joint is not null && r.Joint.Segments.Any(seg => string.Equals(seg.Name, line, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (!ImGui.BeginTable("##linesignals", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new float2(0f, Math.Max(S(80f), ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        foreach (var head in (ReadOnlySpan<string>)["Signal", "Kind", "Heads", "Aspects", "Joint", "Next junction", "Made"])
            ImGui.TableSetupColumn(head);
        HeadersRow();
        string NearestJunction(TrackNode joint) =>
            _world.Track.Junctions.Values.MinBy(j => (_world.Track.WhereIs(j).X - joint.X) * (_world.Track.WhereIs(j).X - joint.X) + (_world.Track.WhereIs(j).Z - joint.Z) * (_world.Track.WhereIs(j).Z - joint.Z)) is { } j
                ? $"{j.Name ?? j.Id.ToString(c)} ({Units.Length(Math.Sqrt((_world.Track.WhereIs(j).X - joint.X) * (_world.Track.WhereIs(j).X - joint.X) + (_world.Track.WhereIs(j).Z - joint.Z) * (_world.Track.WhereIs(j).Z - joint.Z)))})" : "";
        rows = [.. rows.OrderBy(r => r.Signal.Id)];
        foreach (var (signal, joint) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            if (ImGui.Selectable($"{signal.Id}##linesignal{signal.Id}", _selectedSignal?.Id == signal.Id, ImGuiSelectableFlags.SpanAllColumns))
            {
                ClearSelection();
                _selectedSignal = signal;
                _focusInspector = true;
                GoTo((joint!.X, joint.Z));
            }

            ImGui.TableSetColumnIndex(1);
            ImGui.TextColored(Text.Float4, signal.Kind.ToString());
            ImGui.TableSetColumnIndex(2);
            ImGui.TextColored(Text.Float4, signal.Heads.Length.ToString(c));
            ImGui.TableSetColumnIndex(3);
            ImGui.TextColored(Text.Float4, signal.Aspects.ToString(c));
            ImGui.TableSetColumnIndex(4);
            ImGui.TextColored(Text.Float4, signal.Joint.ToString(c));
            ImGui.TableSetColumnIndex(5);
            ImGui.TextColored(Text.Float4, NearestJunction(joint!));
            ImGui.TableSetColumnIndex(6);
            ImGui.TextColored(Text.Float4, auto.Contains(signal.Id) ? "Yes" : "");
        }

        ImGui.EndTable();
    }

    // --- Checking a line (PTC data and the board). ---

    /// The milepost signs, indexed by the track they're beside (World.Mileposts keeps itself up with the track).
    private Mileposts? _lineMileposts;

    /// The line's loaded track checked for what PTC and the dispatching board need, each miss a Problem (shown with the rest, check
    /// "Line check", until the next check).
    private void CheckLine(string line)
    {
        var found = new List<Problem>();
        bool On(TrackSegment s) => string.Equals(s.Name, line, StringComparison.OrdinalIgnoreCase);
        var segments = _world.Track.Segments.Values.Where(On).ToList();
        var ptc = !SubdivisionTable.TryGetValue(line, out var info) || info.Ptc;
        void Add(Severity severity, string text, (double X, double Z) at, SelKind kind, object? thing) =>
            found.Add(new Problem(severity, "Line check", $"{line}: {text}", at, kind, thing));

        if (segments.Count == 0)
        {
            Say($"{line} has no track read in to check", RailWerkz.Core.Logging.Log.Level.Warn);
            return;
        }

        // (PTC: a limit on every running segment; mileposts (signs or anchors) to number the line; every controlled junction in a
        // control point; signals on their joints with heads.)
        if (ptc)
        {
            var noLimit = segments.Where(s => s.TrackType is not ("Yard" or "Industry") && s.SpeedLimit is null).ToList();
            foreach (var run in noLimit.Select(s => RunOf(s).Segments).DistinctBy(r => r.Min(s => s.Id)).Take(200))
                Add(Severity.Error, $"{RunLabel(run)} has no speed limit (PTC line)", run[run.Count / 2].Part.At(0.5), SelKind.Run, run);
            var anchors = Lines.Anchors.Count(a => string.Equals(a.Line, line, StringComparison.OrdinalIgnoreCase));
            _lineMileposts ??= new Mileposts(_world.Track);
            var signs = segments.Sum(s => _lineMileposts.On(s).Count);
            if (anchors + signs < 2)
                Add(Severity.Error, "no mileposts (signs or anchors): PTC can't number it", segments[0].Part.At(0.5), SelKind.Run, RunOf(segments[0]).Segments);
            var ordered = Lines.Anchors.Where(a => string.Equals(a.Line, line, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Mile).ToList();
            for (var k = 0; k + 1 < ordered.Count; k++)
                if (ordered[k].Ahead is { } ahead && ahead > ordered[k + 1].Mile)
                    Add(Severity.Warning, string.Create(CultureInfo.InvariantCulture, $"equation at MP {ordered[k].Mile:0.###} runs ahead past MP {ordered[k + 1].Mile:0.###}"),
                        (ordered[k].X, ordered[k].Z), SelKind.None, null);
        }

        var limit = Lines.InterlockingOf(line);
        foreach (var junction in _world.Track.Junctions.Values.Where(j => ControlledOn(j, line)))
            if (!ControlledSignalNear(_world.Track.WhereIs(junction), limit + ControlPointReachExtra))
                Add(ptc ? Severity.Error : Severity.Warning, $"junction {junction.Name ?? junction.Id.ToString(CultureInfo.InvariantCulture)} has no control point", _world.Track.WhereIs(junction),
                    SelKind.Junction, junction);
        if (!Lines.Locations.Any(l => string.Equals(l.Line, line, StringComparison.OrdinalIgnoreCase)))
            Add(Severity.Warning, "no locations named", segments[0].Part.At(0.5), SelKind.None, null);

        // (The board: every controlled junction a switch on a page, every controlled signal a button, nothing on a page that's gone.)
        var items = BoardPagesNow.SelectMany(p => p.Items).ToList();
        var switches = items.Where(i => i.Junction >= 0).Select(i => i.Junction).ToHashSet();
        var buttons = items.Where(i => i.Signal >= 0).Select(i => i.Signal).ToHashSet();
        foreach (var junction in _world.Track.Junctions.Values.Where(j => ControlledOn(j, line) && !switches.Contains(j.Id)))
            Add(Severity.Warning, $"junction {junction.Name ?? junction.Id.ToString(CultureInfo.InvariantCulture)} isn't on the dispatching board", _world.Track.WhereIs(junction), SelKind.Junction, junction);
        foreach (var signal in _world.Track.Signals.Values.Where(s => s.Kind == SignalKind.Controlled && !buttons.Contains(s.Id)))
            if (_world.Track.Nodes.TryGetValue(signal.Joint, out var joint) && joint.Segments.Any(On))
                Add(Severity.Warning, $"controlled signal {signal.Id} has no button on the dispatching board", (joint.X, joint.Z), SelKind.Signal, signal);
        foreach (var page in BoardPagesNow.Where(p => string.Equals(p.Subdivision, line, StringComparison.OrdinalIgnoreCase)))
            foreach (var item in page.Items)
            {
                if (item.Junction >= 0 && !_world.Track.Junctions.ContainsKey(item.Junction))
                    Add(Severity.Error, $"board page {page.Name} has a switch for junction {item.Junction}, which is gone", (0.0, 0.0), SelKind.None, null);
                if (item.Signal >= 0 && !_world.Track.Signals.ContainsKey(item.Signal))
                    Add(Severity.Error, $"board page {page.Name} has a button for signal {item.Signal}, which is gone", (0.0, 0.0), SelKind.None, null);
            }

        _lineProblems = found;
        _problemsDirty = true;
        _showProblems = true;
        Say(found.Count == 0 ? $"{line} checked: nothing found" : $"{line} checked: {found.Count} problems (in Problems, check \"Line check\")",
            found.Count == 0 ? RailWerkz.Core.Logging.Log.Level.Info : RailWerkz.Core.Logging.Log.Level.Warn);
    }
}
