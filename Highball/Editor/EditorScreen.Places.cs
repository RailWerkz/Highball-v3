using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Lines window's Industries and Yards pages (World.LineData: Operations/Industries.xml and Operations/Yards.xml), each change a step to undo:
/// - Industries: down the left, each by its name, code and local freight symbol; beside them the one picked: its name, code and symbol,
///   its tracks (each a stretch of one track picked by its two ends, with its doors: places along it a car's spotted to), and the car
///   types it takes (each: how many at once, hours, loads or empties made, and the tags a finished car's sent on to).
/// - Yards: a yard location's tracks, each named, picked by its two ends, with what it's for and its clear length (between the fouling
///   points at its ends: worked out, unless set).
public sealed partial class EditorScreen
{
    private readonly ImInputString _yardTrackName = new(32, ""u8);
    private int _industryPicked, _spotPicked, _yardPicked;
    private YardRole _yardRole = YardRole.Classification;
    private List<string>? _carTypes;

    /// What's worked out from the track for a spot or yard track (its id): its length, and a yard track's clear length; kept till the
    /// track or the line data changes.
    private readonly Dictionary<int, (int Track, int Lines, double? Length, double? Clear)> _stretchFacts = [];

    private (double? Length, double? Clear) StretchFacts(int id, (double X, double Z) from, (double X, double Z) to, YardTrack? yard)
    {
        if (_stretchFacts.TryGetValue(id, out var had) && had.Track == _world.Track.Version && had.Lines == _linesVersion)
            return (had.Length, had.Clear);
        var length = TrackStretches.LengthOf(_world.Track, from, to);
        var clear = yard is null ? null : TrackStretches.ClearLength(_world.Track, yard);
        _stretchFacts[id] = (_world.Track.Version, _linesVersion, length, clear);
        return (length, clear);
    }

    private const double FootLength = 0.3048;

    private static string LengthText(double? metres) => metres is { } m ? Units.Length(m) : "not loaded";

    /// A number typed (none: blank or not a number).
    private static double? Typed(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0.0 ? v : null;

    private static string Shown(double? v) => v?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    // --- Industries. ---

    private void IndustriesPage()
    {
        var data = Lines;
        var industries = data.Industries.Where(i => i.Line.Length == 0 || OnLine(i.Line)).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = industries.Select(i => (Industry: i, Cells: new[] { i.Name, i.Code, i.Symbol })).ToList();
        string[] heads = ["Industry", "Code", "Local freight"];
        var (widths, total) = Screens.FitColumns.Of(heads, rows.Select(r => r.Cells));
        var style = ImGui.GetStyle();
        // (Down the left, wider than its columns to start with; its right edge dragged to size it.)
        ImGui.SetNextWindowSizeConstraints(new float2(S(200f), 0f), new float2(float.MaxValue, float.MaxValue));
        ImGui.BeginChild("##industrylist", new float2(Math.Max(total, S(200f)) + style.WindowPadding.X * 2f + S(60f), 0f), ImGuiChildFlags.Borders | ImGuiChildFlags.ResizeX);
        if (ImGui.Button("New industry##industrynew"))
        {
            var line = _line;
            ChangeLines(d =>
            {
                _industryPicked = d.NextId;
                d.Industries.Add(new Industry(d.NextId++, "New industry", "", "", line, []));
            });
        }

        ImGui.SameLine(0f, S(6f));
        var picked = industries.FirstOrDefault(i => i.Id == _industryPicked);
        ImGui.BeginDisabled(picked is null);
        if (ImGui.Button("Delete##industrydel") && picked is not null)
        {
            var gone = picked.Id;
            ChangeLines(d =>
            {
                d.Industries.RemoveAll(i => i.Id == gone);
                d.IndustryTracks.RemoveAll(t => t.Industry == gone);
            });
        }

        ImGui.EndDisabled();
        if (ImGui.BeginTable("##industries", heads.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            for (var k = 0; k < heads.Length; k++)
                ImGui.TableSetupColumn(heads[k], k < heads.Length - 1 ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch, widths[k]);
            ImGui.TableHeadersRow();
            foreach (var (industry, cells) in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.Selectable($"{cells[0]}##industry{industry.Id}", industry.Id == _industryPicked, ImGuiSelectableFlags.SpanAllColumns))
                {
                    (_industryPicked, _spotPicked) = (industry.Id, 0);
                    if (data.IndustryTracks.Find(t => t.Industry == industry.Id) is { } first)
                        GoTo(first.From);
                }

                for (var k = 1; k < cells.Length; k++)
                {
                    ImGui.TableSetColumnIndex(k);
                    ImGui.TextColored(Text.Float4, cells[k]);
                }
            }

            ImGui.EndTable();
        }

        ImGui.EndChild();
        if (picked is null)
            return;
        ImGui.SameLine();
        ImGui.BeginChild("##industryform", new float2(0f, 0f));
        IndustryForm(picked);
        ImGui.EndChild();
    }

    private static void Replace<T>(List<T> list, T was, T now) where T : class
    {
        var at = list.IndexOf(was);
        if (at >= 0)
            list[at] = now;
    }

    private void EditIndustry(int id, Func<Industry, Industry> edit) =>
        ChangeLines(d =>
        {
            var at = d.Industries.FindIndex(i => i.Id == id);
            if (at >= 0)
                d.Industries[at] = edit(d.Industries[at]);
        });

    /// The picked industry: its name, code and symbol over its tracks; beside them the car types it takes. Each panel as tall as what's in it.
    private void IndustryForm(Industry industry)
    {
        var c = CultureInfo.InvariantCulture;
        var id = industry.Id;
        const ImGuiChildFlags Panel = ImGuiChildFlags.Borders | ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.AlwaysUseWindowPadding;
        var label = S(110f);
        void Label(string text)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, text);
            ImGui.SameLine(label);
        }

        ImGui.BeginGroup();
        ImGui.BeginChild($"##industryinfo{id}", new float2(S(400f), 0f), Panel);
        Section("Industry");
        Label("Name");
        if (TextBox($"industryname{id}", industry.Name, S(260f)) is { Length: > 0 } name && name != industry.Name)
            EditIndustry(id, i => i with { Name = name });
        Label("Code");
        if (TextBox($"industrycode{id}", industry.Code, S(90f), 12) is { } code && code.ToUpperInvariant() != industry.Code)
            EditIndustry(id, i => i with { Code = code.ToUpperInvariant() });
        Label("Local freight");
        if (TextBox($"industrysymbol{id}", industry.Symbol, S(160f), 24) is { } symbol && symbol.ToUpperInvariant() != industry.Symbol)
            EditIndustry(id, i => i with { Symbol = symbol.ToUpperInvariant() });
        ImGui.EndChild();

        ImGui.BeginChild($"##industrytracks{id}", new float2(S(400f), 0f), Panel);
        Section("Tracks");
        if (Segment("Place track##spotplace", _linePick is LinePick.SpotFrom or LinePick.SpotTo, new float2(0f, 0f), Accent))
            Arm(LinePick.SpotFrom);
        var tracks = Lines.IndustryTracks.Where(t => t.Industry == id).ToList();
        if (tracks.Count > 0 && ImGui.BeginTable($"##industrytracklist{id}", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Length", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Doors", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            IndustryTrack? gone = null;
            foreach (var track in tracks)
            {
                var (length, _) = StretchFacts(track.Id, track.From, track.To, null);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                if (ImGui.Selectable($"{LengthText(length)}##industrytrack{track.Id}", track.Id == _spotPicked, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowOverlap))
                {
                    _spotPicked = track.Id;
                    GoTo(track.From);
                }

                ImGui.TableSetColumnIndex(1);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Text.Float4, track.Doors.Length.ToString(c));
                ImGui.TableSetColumnIndex(2);
                if (Segment($"Place door##doorplace{track.Id}", _linePick == LinePick.Door && _spotPicked == track.Id, new float2(0f, 0f), Accent))
                {
                    _spotPicked = track.Id;
                    Arm(LinePick.Door);
                }

                ImGui.SameLine(0f, S(4f));
                ImGui.BeginDisabled(track.Doors.Length == 0);
                if (ImGui.Button($"Clear doors##doorclear{track.Id}"))
                    ChangeLines(d => Replace(d.IndustryTracks, track, track with { Doors = [] }));
                ImGui.EndDisabled();
                ImGui.TableSetColumnIndex(3);
                if (ImGui.Button($"Remove##industrytrackdel{track.Id}"))
                    gone = track;
            }

            ImGui.EndTable();
            if (gone is not null)
                ChangeLines(d => d.IndustryTracks.RemoveAll(t => t.Id == gone.Id));
        }

        ImGui.EndChild();
        ImGui.EndGroup();
        ImGui.SameLine();
        ImGui.BeginChild($"##industrycars{id}", new float2(S(700f), 0f), Panel);
        Section("Car types");
        IndustryCars(industry, c);
        ImGui.EndChild();
    }

    /// An industry's car types, a row each, and one to add.
    private void IndustryCars(Industry industry, CultureInfo c)
    {
        var id = industry.Id;
        _carTypes ??= Industries.CarTypes();
        void Set(int k, IndustryCar now) => EditIndustry(id, i => i with { Cars = [.. i.Cars.Select((x, n) => n == k ? now : x)] });
        if (industry.Cars.Length > 0 && ImGui.BeginTable($"##industrycartypes{id}", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Car type", ImGuiTableColumnFlags.WidthFixed, S(170f));
            ImGui.TableSetupColumn("Capacity", ImGuiTableColumnFlags.WidthFixed, S(64f));
            ImGui.TableSetupColumn("Hours", ImGuiTableColumnFlags.WidthFixed, S(56f));
            ImGui.TableSetupColumn("Produces", ImGuiTableColumnFlags.WidthFixed, S(72f));
            ImGui.TableSetupColumn("Outgoing tags", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed);
            ImGui.TableHeadersRow();
            var gone = -1;
            for (var k = 0; k < industry.Cars.Length; k++)
            {
                var row = industry.Cars[k];
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.SetNextItemWidth(-1f);
                if (ImGui.BeginCombo($"##industrycartype{id}.{k}", row.Kind, ImGuiComboFlags.HeightLarge))
                {
                    foreach (var kind in _carTypes)
                        if (ImGui.Selectable($"{kind}##industrycarkind{kind}", kind == row.Kind) && kind != row.Kind)
                            Set(k, row with { Kind = kind });
                    ImGui.EndCombo();
                }

                ImGui.TableSetColumnIndex(1);
                if (TextBox($"industrycap{id}.{k}", row.Capacity.ToString(c), -1f, 6) is { } cap && Typed(cap) is { } capacity && (int)Math.Round(capacity) != row.Capacity)
                    Set(k, row with { Capacity = Math.Max(1, (int)Math.Round(capacity)) });
                ImGui.TableSetColumnIndex(2);
                if (TextBox($"industryhours{id}.{k}", Shown(row.Hours), -1f, 6) is { } typed && Typed(typed) is { } hours && hours > 0.0 && hours != row.Hours)
                    Set(k, row with { Hours = hours });
                ImGui.TableSetColumnIndex(3);
                if (Pill($"industryloads{id}.{k}", row.Loads ? "Loads" : "Empties", row.Loads ? Clear : Accent, -1f))
                    Set(k, row with { Loads = !row.Loads });
                ImGui.TableSetColumnIndex(4);
                if (TextBox($"industryout{id}.{k}", string.Join(',', row.Out), -1f, 256) is { } tags)
                {
                    string[] now = [.. tags.ToUpperInvariant().Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
                    if (!now.SequenceEqual(row.Out))
                        Set(k, row with { Out = now });
                }

                ImGui.TableSetColumnIndex(5);
                if (ImGui.Button($"Remove##industrycardel{id}.{k}"))
                    gone = k;
            }

            ImGui.EndTable();
            if (gone >= 0)
                EditIndustry(id, i => i with { Cars = [.. i.Cars.Where((_, n) => n != gone)] });
        }

        ImGui.SetNextItemWidth(S(170f));
        if (ImGui.BeginCombo($"##industrycaradd{id}", "Add car type", ImGuiComboFlags.HeightLarge))
        {
            foreach (var kind in _carTypes)
                if (ImGui.Selectable($"{kind}##industrycaraddkind{kind}"))
                    EditIndustry(id, i => i with { Cars = [.. i.Cars, new IndustryCar(kind, 1, 24.0, true, [])] });
            ImGui.EndCombo();
        }
    }

    // --- Yards. ---

    private void YardsPage()
    {
        var c = CultureInfo.InvariantCulture;
        var data = Lines;
        var yards = data.Locations.Where(l => l.Kind == LocationKind.Yard && OnLine(l.Line)).OrderBy(l => l.Name).ToList();
        if (yards.Count == 0)
        {
            ImGui.TextColored(TextDim.Float4, "No yards on this line: place one on the Locations page");
            return;
        }

        if (yards.All(y => y.Id != _yardPicked))
            _yardPicked = yards[0].Id;
        var yard = yards.First(y => y.Id == _yardPicked);
        ImGui.SetNextItemWidth(S(200f));
        if (ImGui.BeginCombo("##yardpicked", yard.Code.Length > 0 ? $"{yard.Name} ({yard.Code})" : yard.Name))
        {
            foreach (var y in yards)
                if (ImGui.Selectable($"{(y.Code.Length > 0 ? $"{y.Name} ({y.Code})" : y.Name)}##yard{y.Id}", y.Id == _yardPicked))
                    _yardPicked = y.Id;
            ImGui.EndCombo();
        }

        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(140f));
        ImGui.InputTextWithHint("##yardtrackname", "Track name", _yardTrackName, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(12f));
        ImGui.SetNextItemWidth(S(140f));
        RoleCombo("##yardrole", _yardRole, role => _yardRole = role);
        ImGui.SameLine(0f, S(12f));
        ImGui.BeginDisabled(_yardTrackName.ToString().Trim().Length == 0);
        if (Segment("Place track##yardplace", _linePick is LinePick.YardFrom or LinePick.YardTo, new float2(0f, 0f), Accent))
            Arm(LinePick.YardFrom);
        ImGui.EndDisabled();

        var tracks = data.YardTracks.Where(t => t.Yard == yard.Id).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (!ImGui.BeginTable("##yardtracks", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new float2(0f, Math.Max(S(80f), ImGui.GetContentRegionAvail().Y))))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Id", ImGuiTableColumnFlags.WidthFixed, S(50f));
        ImGui.TableSetupColumn("Name");
        ImGui.TableSetupColumn("Role");
        ImGui.TableSetupColumn("Length");
        ImGui.TableSetupColumn(Units.Imperial ? "Clear length (ft)" : "Clear length (m)");
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, S(60f));
        ImGui.TableHeadersRow();
        YardTrack? gone = null;
        foreach (var track in tracks)
        {
            var (length, clear) = StretchFacts(track.Id, track.From, track.To, track with { Clear = null });
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            if (ImGui.Selectable($"{track.Id.ToString(c)}##yardtrack{track.Id}", false))
                GoTo(track.From);
            ImGui.TableSetColumnIndex(1);
            if (TextBox($"yardtrackname{track.Id}", track.Name, -1f) is { Length: > 0 } name && name != track.Name)
                ChangeLines(d => Replace(d.YardTracks, track, track with { Name = name }));
            ImGui.TableSetColumnIndex(2);
            ImGui.SetNextItemWidth(-1f);
            RoleCombo($"##yardtrackrole{track.Id}", track.Role, role => ChangeLines(d => Replace(d.YardTracks, track, track with { Role = role })));
            ImGui.TableSetColumnIndex(3);
            ImGui.TextColored(Text.Float4, LengthText(length));
            ImGui.TableSetColumnIndex(4);
            // (Set in the user's units; blank, worked out.)
            var shown = track.Clear is { } set ? (Units.Imperial ? set / FootLength : set).ToString("0.#", c) : clear is { } worked ? $"{Units.Length(worked)} (worked out)" : "";
            if (TextBox($"yardtrackclear{track.Id}", shown, -1f) is { } typed)
            {
                double? now = Typed(typed) is { } v ? (Units.Imperial ? v * FootLength : v) : null;
                if (now != track.Clear)
                    ChangeLines(d => Replace(d.YardTracks, track, track with { Clear = now }));
            }

            ImGui.TableSetColumnIndex(5);
            if (ImGui.SmallButton($"Delete##yardtrackdel{track.Id}"))
                gone = track;
        }

        ImGui.EndTable();
        if (gone is not null)
            ChangeLines(d => d.YardTracks.RemoveAll(t => t.Id == gone.Id));
    }

    private static void RoleCombo(string id, YardRole role, Action<YardRole> set)
    {
        if (!ImGui.BeginCombo(id, RoleName(role)))
            return;
        foreach (var r in Enum.GetValues<YardRole>())
            if (ImGui.Selectable(RoleName(r), r == role))
                set(r);
        ImGui.EndCombo();
    }

    private static string RoleName(YardRole role) => role == YardRole.RunThrough ? "Run-through" : role.ToString();

    // --- Placing them. ---

    /// An industry track's, a yard track's or a door's place picked on the track (LinesInput): the second end of an industry or yard track found from
    /// the first along the track, or it isn't placed.
    private void PickPlace(LinePick pick, (double X, double Z) p, string line)
    {
        switch (pick)
        {
            case LinePick.SpotFrom:
            case LinePick.YardFrom:
                (_pickedFrom, _pickedLine, _linePick) = (p, line, pick == LinePick.SpotFrom ? LinePick.SpotTo : LinePick.YardTo);
                return;
            case LinePick.SpotTo:
            case LinePick.YardTo:
            {
                var from = _pickedFrom;
                line = _pickedLine;
                if (TrackStretches.Between(_world.Track, from, p) is null)
                {
                    Say("Not placed: its ends must be on one track, straight on from each other", RailWerkz.Core.Logging.Log.Level.Warn);
                    break;
                }

                if (pick == LinePick.SpotTo)
                {
                    var industry = _industryPicked;
                    ChangeLines(d =>
                    {
                        _spotPicked = d.NextId;
                        d.IndustryTracks.Add(new IndustryTrack(d.NextId++, industry, line, from, p, []));
                        if (d.Industries.FindIndex(i => i.Id == industry) is >= 0 and var at && d.Industries[at].Line.Length == 0)
                            d.Industries[at] = d.Industries[at] with { Line = line };
                    });
                }
                else
                {
                    var (yard, name, role) = (_yardPicked, _yardTrackName.ToString().Trim(), _yardRole);
                    ChangeLines(d => d.YardTracks.Add(new YardTrack(d.NextId++, yard, name, line, from, p, role, null)));
                }

                ShowLine(line);
                break;
            }
            case LinePick.Door when Lines.IndustryTracks.FirstOrDefault(s => s.Id == _spotPicked) is { } spot:
            {
                if (TrackStretches.Between(_world.Track, spot.From, p) is null)
                {
                    Say("Door not placed: it must be on its industry track", RailWerkz.Core.Logging.Log.Level.Warn);
                    break;
                }

                ChangeLines(d => Replace(d.IndustryTracks, spot, spot with { Doors = [.. spot.Doors, p] }));
                break;
            }
        }

        _linePick = LinePick.None;
    }

    /// The industry tracks, their doors and the yard tracks over the view (LinesInput's DrawLineMarks).
    private void DrawPlaceMarks(Action<(double X, double Z), (double X, double Z), Rgba> join, Action<(double X, double Z), Rgba, string> mark)
    {
        var data = Lines;
        var (spotColor, yardColor) = (Rgba.Hex(0xD98CF2), Rgba.Hex(0x5FB0FF));
        foreach (var spot in data.IndustryTracks.Where(s => OnLine(s.Line)))
        {
            join(spot.From, spot.To, spotColor);
            mark(spot.From, spotColor, data.Industries.Find(i => i.Id == spot.Industry) is { } industry ? industry.Code.Length > 0 ? industry.Code : industry.Name : "");
            mark(spot.To, spotColor, "");
            foreach (var door in spot.Doors)
                mark(door, Rgba.White, "");
        }

        foreach (var track in data.YardTracks.Where(t => OnLine(t.Line)))
        {
            join(track.From, track.To, yardColor);
            mark(track.From, yardColor, track.Name);
            mark(track.To, yardColor, "");
        }
    }
}
