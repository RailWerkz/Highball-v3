using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;
using Part = Highball.World.TrackPart;

namespace Highball.Editor;

/// What track's missing filled in: its type, speed limit, name and signal rules, from the OpenStreetMap railway it's over, its switch's
/// number, or the track it connects to. As it's laid (Track type Auto), and over the whole route with Developer > Segment Audit: every
/// run with something missing or unlike the map, each filled in once ticked and Apply's pressed, as one change.
public sealed partial class EditorScreen
{
    /// What a run would be filled in with (each none where it wouldn't be): its type, and the speed limit, name and signal rules of
    /// those of its segments with none. Override: its speed limit's set, but unlike the map's, which Speed is then. Flag: it has a
    /// signal or a joint, and its type would change. NoSpeed, NoName: it's missing one, and there's nowhere to get it.
    private sealed record TrackFill(List<TrackSegment> Run, string? Type, double? Speed, string? Name, string? Rules, bool Override, bool Flag,
        bool NoSpeed, bool NoName)
    {
        public bool Fills => Type is not null || Speed is not null || Name is not null || Rules is not null;
        public bool Ticked => Fills && !Override && !Flag;
    }

    private const string AutoType = "Auto";
    private const double YardSpeed = 10.0;

    /// How far from track the railway it's taken to be can be (metres); and, looking along the track for a value to copy, how much further
    /// off a junction's leg counts for (so the track straight on comes first), and the most segments looked at.
    private const double MapNear = 6.0, LegFurther = 50000.0;
    private const int CopyReach = 3000;

    /// The speed a switch's diverging track's good for (mph), by its number.
    private static double SwitchSpeed(int number) => number switch { < 10 => 10.0, < 15 => 15.0, < 20 => 30.0, _ => 45.0 };

    /// The kinds of track OpenStreetMap's are (TileDownload.TrackKind).
    private static string? MapType(byte kind) => kind switch { 0 => "Main", 1 => "Branch", 2 => "Industry", 3 => "Yard", 4 => "Siding", _ => null };

    /// A railway's name, where it's a line's (its railroad's isn't).
    private static string? LineName(string? tagged) =>
        tagged is null || ((string[])["Railway", "Railroad", "Transportation", "Company"]).Any(w => tagged.EndsWith(w, StringComparison.OrdinalIgnoreCase)) ? null : tagged;

    /// The OpenStreetMap railways under some parts, at places along each (those with one near enough).
    private List<TileWay> MapUnder(IEnumerable<Part> parts)
    {
        var found = new List<TileWay>();
        foreach (var part in parts)
            foreach (var t in (ReadOnlySpan<double>)[0.25, 0.5, 0.75])
                if (OsmRailNear(part.At(t), MapNear) is { } near && MapType(near.Way.Kind) is not null)
                    found.Add(near.Way);
        return found;
    }

    /// What most of them have (none, where most have none).
    private static T? Most<T>(List<TileWay> ways, Func<TileWay, T?> of) =>
        ways.GroupBy(of).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

    private static double? MapSpeed(TileWay way) =>
        way.Rail is { } tags ? MphOf(tags.MaxSpeed) ?? Lowest(MphOf(tags.Forward), MphOf(tags.Backward)) : null;

    /// The type new track's laid as: what's chosen, or (Auto) the map's under it, else a main.
    private string LayType(IEnumerable<Part> parts) =>
        _trackType != AutoType ? _trackType : Most(MapUnder(parts), w => MapType(w.Kind)) ?? "Main";

    /// What every run of some segments would be filled in with (those with nothing to fill and nothing missing left out).
    private List<TrackFill> FillsFor(IEnumerable<TrackSegment> segments)
    {
        var track = _world.Track;
        var left = segments.ToHashSet();
        var runs = new List<(List<TrackSegment> Segments, List<TileWay> Map, TrackJunction? Switch)>();
        foreach (var segment in left.OrderBy(s => s.Id).ToList())
        {
            if (!left.Contains(segment))
                continue;
            var run = TrackNetwork.RunOf(segment).Segments.Where(left.Contains).ToList();
            left.ExceptWith(run);
            runs.Add((run, MapUnder(run.Select(s => s.Part)), track.JunctionOfLeg(run[0])));
        }

        // (Types first: what's filled in after goes by them. The map can't tell a yard's controlled. A switch's own track stays on a circuit, unless it's all yard there.)
        var types = new Dictionary<TrackSegment, string>();
        string TypeOf(TrackSegment s) => types.GetValueOrDefault(s, s.TrackType);
        foreach (var (run, map, at) in runs)
            if (at is null && Most(map, w => MapType(w.Kind)) is { } type)
                foreach (var s in run)
                    types[s] = type == "Yard" && s.TrackType == "Controlled Yard" ? s.TrackType : type;
        foreach (var (run, map, at) in runs)
            if (at is not null && TypeOf(run[0]) != "Controlled Yard" && Most(map, w => MapType(w.Kind)) == "Yard" &&
                at.Points.All(id => track.Nodes.TryGetValue(id, out var points) && points.Segments.All(s => track.IsLeg(s) || TypeOf(s) == "Yard")))
                foreach (var s in run)
                    types[s] = "Yard";

        // (Then what each has of its own, or the map or its switch gives it.)
        var speeds = new Dictionary<TrackSegment, double>();
        var names = new Dictionary<TrackSegment, string>();
        foreach (var (run, map, at) in runs)
        {
            var speed = at is not null ? SwitchSpeed(at.Number) : Most(map, MapSpeed) ?? (TypeOf(run[0]) is "Yard" or "Controlled Yard" ? YardSpeed : null);
            var name = at is null ? LineName(Most(map, w => w.Rail?.Name)) : null;
            foreach (var s in run)
            {
                if (speed is { } mph)
                    speeds[s] = mph;
                if (name is not null)
                    names[s] = name;
            }
        }

        // (The nearest along the track with a value to copy, and the slowest switch on the way: a main line's from a main line.)
        (T Value, double Slowest)? Copied<T>(List<TrackSegment> run, Func<TrackSegment, T?> of)
        {
            var main = TypeOf(run[0]) is "Main" or "Branch" && !track.IsLeg(run[0]);
            var seen = run.ToHashSet();
            var queue = new PriorityQueue<(TrackSegment Segment, TrackNode From, double Slowest), double>();
            void From(TrackNode node, double slowest, double gone)
            {
                foreach (var next in node.Segments)
                    if (!seen.Contains(next) && TypeOf(next) != "Yard")
                        queue.Enqueue((next, node, slowest), gone + next.Part.Length + (track.IsLeg(next) ? LegFurther : 0.0));
            }

            foreach (var node in run.SelectMany(s => (TrackNode[])[s.From, s.To]).Distinct().ToList())
                From(node, double.MaxValue, 0.0);
            while (seen.Count < CopyReach && queue.TryDequeue(out var on, out var gone))
            {
                if (!seen.Add(on.Segment))
                    continue;
                var leg = track.JunctionOfLeg(on.Segment);
                var slowest = leg is null ? on.Slowest : Math.Min(on.Slowest, SwitchSpeed(leg.Number));
                if (leg is null && (!main || TypeOf(on.Segment) is "Main" or "Branch") && of(on.Segment) is { } value)
                    return (value, slowest);
                From(on.Segment.From == on.From ? on.Segment.To : on.Segment.From, slowest, gone);
            }

            return null;
        }

        var fills = new List<TrackFill>();
        foreach (var (run, map, at) in runs)
        {
            var type = TypeOf(run[0]);
            var yard = type == "Yard";
            double? speed = null;
            string? name = null, rules = null;
            if (run.Any(s => s.SpeedLimit is null))
            {
                // (Part of it has one already: the rest has that.)
                speed = run.Select(s => s.SpeedLimit).FirstOrDefault(v => v is not null) ?? (speeds.TryGetValue(run[0], out var own) ? own : null);
                if (speed is null && Copied<object>(run, s => s.SpeedLimit ?? (speeds.TryGetValue(s, out var v) ? v : null)) is { } found)
                    speed = type is "Main" or "Branch" ? (double)found.Value : Math.Min((double)found.Value, found.Slowest);
            }

            if (!yard && run.Any(s => s.Name is null))
                name = run.Select(s => s.Name).FirstOrDefault(v => v is not null) ?? names.GetValueOrDefault(run[0]) ??
                    Copied(run, s => s.Name ?? names.GetValueOrDefault(s))?.Value;
            if (run.Any(s => s.RuleSet is null))
                rules = run.Select(s => s.RuleSet).FirstOrDefault(v => v is not null) ?? RuleSets.ForOperator(Most(map, w => w.Rail?.Operator))?.Id ??
                    Copied(run, s => s.RuleSet)?.Value;

            var changed = run.Any(s => s.TrackType != type) ? type : null;
            var marked = changed is not null && run.SelectMany(s => (TrackNode[])[s.From, s.To]).Any(n => n.CircuitJoint || track.SignalsAt(n).Any());
            var fill = new TrackFill(run, changed, speed, name, rules, false, marked, speed is null && run.Any(s => s.SpeedLimit is null),
                !yard && name is null && run.Any(s => s.Name is null));
            if (fill.Fills || fill.NoSpeed || fill.NoName)
                fills.Add(fill);
            if (at is null && Most(map, MapSpeed) is { } mapped && run.All(s => s.SpeedLimit is not null) && run.Any(s => s.SpeedLimit != mapped))
                fills.Add(new TrackFill(run, null, mapped, null, null, true, false, false, false));
        }

        return fills;
    }

    /// A run filled in, as part of the change being made.
    private void Fill(TrackFill fill)
    {
        foreach (var segment in fill.Run)
        {
            if (fill.Type is { } type)
                _world.Track.SetTrackType(segment, type);
            if (fill.Speed is { } speed && (fill.Override || segment.SpeedLimit is null))
                _world.Track.SetSpeedLimit(segment, speed);
            if (fill.Name is { } name && segment.Name is null)
                _world.Track.SetName(segment, name);
            if (fill.Rules is { } rules && segment.RuleSet is null)
                _world.Track.SetRuleSet(segment, rules);
        }
    }

    /// Track just laid with Track type Auto filled in, as part of the change that laid it.
    private void FillLaid(IEnumerable<TrackSegment> laid)
    {
        if (_trackType != AutoType)
            return;
        foreach (var fill in FillsFor(laid))
            if (fill.Fills && !fill.Override)
                Fill(fill);
    }

    /// Junctions placed, as part of the change being made, their legs (and any track laid from a leg's end) filled in with Track type Auto.
    private void PlaceFilled(Action place)
    {
        var track = _world.Track;
        var had = track.Junctions.Keys.ToHashSet();
        var last = track.Segments.Keys.DefaultIfEmpty(0).Max();
        place();
        var legs = track.Junctions.Values.Where(j => !had.Contains(j.Id)).SelectMany(LegsOf).ToHashSet();
        legs.UnionWith(legs.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(n => track.JunctionAt(n) is null).SelectMany(n => n.Segments)
            .Where(s => s.Id > last).ToList());
        FillLaid(legs);
    }

    private IEnumerable<TrackSegment> LegsOf(TrackJunction junction) =>
        junction.Legs.Select(id => _world.Track.Segments.GetValueOrDefault(id)).OfType<TrackSegment>();

    // --- Developer > Segment Audit. ---

    private bool _showAudit;

    /// The audit's rows, and what the track was when they were worked out (its version, and the steps to undo and redo); the rows ticked
    /// or unticked by hand (by their first segment, and whether it's the map's speed over one set).
    private List<TrackFill> _audit = [];
    private (int Version, int Undo, int Redo, EditStep? Last)? _auditOf;
    private readonly Dictionary<(int Segment, bool Override), bool> _auditTicks = [];

    private bool AuditTicked(TrackFill fill) => fill.Fills && _auditTicks.GetValueOrDefault((fill.Run[0].Id, fill.Override), fill.Ticked);

    private void DrawAuditWindow()
    {
        var width = S(860f);
        if (!BeginPanel("Segment Audit", ref width, ref _showAudit))
        {
            ImGui.End();
            return;
        }

        var now = (_world.Track.Version, _undo.Count, _redo.Count, _undo.Count > 0 ? _undo[^1] : null);
        if (_auditOf != now)
        {
            _world.Track.ReadAll();
            _audit = [.. FillsFor(_world.Track.Segments.Values).OrderByDescending(f => f.Flag || f.Override || !f.Fills).ThenBy(f => f.Run[0].Id)];
            _auditOf = (_world.Track.Version, now.Item2, now.Item3, now.Item4);
        }

        var c = CultureInfo.InvariantCulture;
        var apply = false;
        var ticked = _audit.Count(AuditTicked);
        ImGui.BeginDisabled(ticked == 0);
        if (ImGui.Button(string.Create(c, $"Apply ({ticked})##audit"), new float2(S(140f), 0f)))
            apply = true;
        ImGui.EndDisabled();
        ImGui.Dummy(new float2(0f, S(2f)));

        var flags = ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY;
        if (ImGui.BeginTable("##audit", 6, flags, new float2(width, S(420f))))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("##tick", ImGuiTableColumnFlags.WidthFixed, S(22f));
            ImGui.TableSetupColumn("Track", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn("Speed", ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1.7f);
            ImGui.TableSetupColumn("Signal rules", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableHeadersRow();
            // (Only the rows in sight drawn, the rest just their height.)
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(2f), S(2f)));
            var height = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2f;
            var first = (int)(ImGui.GetScrollY() / height) - 2;
            var last = first + (int)(S(420f) / height) + 4;
            for (var k = 0; k < _audit.Count; k++)
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.None, height);
                if (k >= first && k <= last)
                    AuditRow(_audit[k], k);
            }

            ImGui.PopStyleVar();
            ImGui.EndTable();
        }

        ImGui.End();
        if (!apply)
            return;
        BeginChange();
        // (The map's speeds over ones set last, on track whose type may've changed.)
        foreach (var fill in _audit.Where(AuditTicked).OrderBy(f => f.Override))
            Fill(fill);
        EndChange();
        _auditTicks.Clear();
    }

    /// A row of the audit: its tick; its run, clicked to go to it; and what it'd be filled in with, in the accent, or what's missing.
    private void AuditRow(TrackFill fill, int k)
    {
        var c = CultureInfo.InvariantCulture;
        var run = fill.Run;
        ImGui.TableNextColumn();
        if (fill.Fills)
        {
            var on = AuditTicked(fill);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
            ImGui.PushStyleColor(ImGuiCol.Border, TextDim.Float4);
            if (ImGui.Checkbox($"##tick{k}", ref on))
                _auditTicks[(run[0].Id, fill.Override)] = on;
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
        }

        ImGui.TableNextColumn();
        var (_, a, b) = TrackNetwork.RunOf(run[0]);
        ImGui.AlignTextToFramePadding();
        if (ImGui.Selectable($"{EndName(a)} to {EndName(b)}##run{k}", _selectedRun is { } selected && selected.Contains(run[0])))
        {
            ClearSelection();
            _selectedRun = TrackNetwork.RunOf(run[0]).Segments;
            var middle = run[run.Count / 2];
            GoTo(middle.Part.At(0.5));
        }

        void Cell(string? has, string? wanted, string? missing = null)
        {
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (wanted is not null)
                ImGui.TextColored(Accent.Float4, has is null ? wanted : $"{has} > {wanted}");
            else
                ImGui.TextColored(missing is null ? TextDim.Float4 : Rgba.Hex(0xF5A524).Float4, missing ?? has ?? "");
        }

        string? Mph(double? v) => v is { } mph ? string.Create(c, $"{mph:0.##} mph") : null;
        Cell(run[0].TrackType, fill.Type);
        if (fill.Flag && ImGui.GetContentRegionAvail().X > 0f)
        {
            ImGui.SameLine();
            ImGui.TextColored(Rgba.Hex(0xF5A524).Float4, "Signal");
        }

        Cell(Mph((fill.Override ? run.First(s => s.SpeedLimit != fill.Speed) : run[0]).SpeedLimit), Mph(fill.Speed), fill.NoSpeed ? "None found" : null);
        Cell(run[0].Name, fill.Name, fill.NoName ? "None found" : null);
        Cell(run[0].RuleSet, fill.Rules);
    }
}
