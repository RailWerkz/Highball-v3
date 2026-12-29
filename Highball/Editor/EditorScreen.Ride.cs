using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using static Highball.World.TrackNetwork;
using Part = Highball.World.TrackPart;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Inspector's rows for how a run of track's built: its cant (Auto: worked out from its speed, TrackCant; or Set, typed in inches),
/// the fastest its curve can be run at, its rail (welded or jointed) and its ties (wood or concrete), each set on all of it as
/// one change; and, on a curve between two straights that has none, Add spirals: the curve laid again with a spiral at each end
/// (TrackGeometry.WithSpirals), the straights either side cut back to them.
public sealed partial class EditorScreen
{
    private void RideRows(List<TrackSegment> run, float width)
    {
        var c = CultureInfo.InvariantCulture;
        var first = run[0];
        var curve = run.FirstOrDefault(s => s.Part.Curve);
        // (Auto: worked out from its speed, TrackCant; Set: the inches typed, on all of it.)
        Heading("Cant");
        var cant = first.Cant;
        var set = run.Any(s => s.Cant is not null);
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        if (Segment("Auto##cantmode", !set, half, Accent) && set)
            SetRide(run, s => new SegmentRide(null, s.Rail, s.Ties, s.Look));
        ImGui.SameLine();
        if (Segment("Set##cantmode", set, half, Accent) && !set)
        {
            // (Set starts from what it's laid with now.)
            var now = curve is not null ? Math.Round(TrackCant.Of(curve), 2) : 0.0;
            SetRide(run, s => new SegmentRide(now, s.Rail, s.Ties, s.Look));
        }

        if (set)
        {
            var written = run.All(s => s.Cant == cant) && cant is { } typedCant ? typedCant.ToString("0.##", c) : "";
            if (TextBox($"cant{first.Id}", written, width - S(40f), 8) is { } typed &&
                double.TryParse(typed, NumberStyles.Float, c, out var v) && v >= 0.0 && v <= TrackCant.MaxCant)
                SetRide(run, s => new SegmentRide(Math.Round(v, 2), s.Rail, s.Ties, s.Look));
            ImGui.SameLine();
            ImGui.TextColored(TextDim.Float4, "in"u8);
        }

        // (What it's laid with, and the fastest its curve can be run at with it (its cant and the unbalance allowed): in the Problems'
        // warning colour where its speed limit's above that.)
        if (curve is not null)
        {
            var now = TrackCant.Of(curve);
            var most = TrackCant.BalanceSpeed(curve.Part.Radius, now + TrackCant.Unbalance);
            var tooFast = curve.SpeedLimit is { } limit && limit > most + 0.5;
            var line = string.Create(c, $"Laid {now:0.#} in · good for ") + Units.Speed(Math.Floor(most) / Units.MphPerMetrePerSecond);
            ImGui.TextColored((tooFast ? ProblemColor(Severity.Warning) : TextDim).Float4, line);
        }

        Heading("Rail");
        foreach (var (kind, name) in (ReadOnlySpan<(RailKind, string)>)[(RailKind.Welded, "Welded"), (RailKind.Jointed, "Jointed")])
        {
            if (Segment($"{name}##rail", run.All(s => s.RailIs == kind), half, Accent) && run.Any(s => s.RailIs != kind))
                SetRide(run, s => new SegmentRide(s.Cant, kind, s.Ties, s.Look));
            if (kind == RailKind.Welded)
                ImGui.SameLine();
        }

        Heading("Ties");
        foreach (var (kind, name) in (ReadOnlySpan<(TieKind, string)>)[(TieKind.Wood, "Wood"), (TieKind.Concrete, "Concrete")])
        {
            if (Segment($"{name}##ties", run.All(s => s.TiesAre == kind), half, Accent) && run.Any(s => s.TiesAre != kind))
                SetRide(run, s => new SegmentRide(s.Cant, s.Rail, kind, s.Look));
            if (kind == TieKind.Wood)
                ImGui.SameLine();
        }

        if (_world.CanPave(run))
        {
            Heading("Paved");
            var quarter = new float2((width - S(24f)) / 4f, 0f);
            foreach (var (kind, name) in (ReadOnlySpan<(Paving, string)>)[(Paving.None, "Off"), (Paving.Concrete, "Concrete"), (Paving.Asphalt, "Asphalt"), (Paving.Dirt, "Dirt")])
            {
                if (Segment($"{name}##paved", run.All(s => s.Paved == kind), quarter, Accent) && run.Any(s => s.Paved != kind))
                {
                    BeginChange();
                    foreach (var segment in run)
                        _world.Track.SetPaved(segment, kind);
                    EndChange();
                }

                if (kind != Paving.Dirt)
                    ImGui.SameLine();
            }
        }

        // (EDITOR_V5 has it with what's done to its shape.)
        if (!_v5 && SpiralsFor(run) is { } spirals)
        {
            Heading("Spirals");
            if (Press("Add spirals##spirals", new float2(width, 0f)))
                AddSpirals(run, spirals);
        }

    }

    /// A curve being laid's cant and the speed it balances at, as the kind of track being laid has it (its spirals bring it in): "4.5 in
    /// cant, balances at 52 mph"; none where that kind isn't canted, or the curve's too gentle to need any.
    private string? CantLabel(Part curve)
    {
        var (radius, type) = (curve.Radius, LayType([curve]));
        if (!TrackCant.Canted(type))
            return null;
        var cant = TrackCant.Auto(radius, TrackCant.DesignSpeed(type, radius));
        return cant <= 0.0 ? null
            : string.Create(CultureInfo.InvariantCulture, $"{cant:0.#} in cant, balances at {Units.Speed(TrackCant.BalanceSpeed(radius, cant) / Units.MphPerMetrePerSecond)}");
    }

    /// What's set on how each of a run's segments is built changed, as one change.
    private void SetRide(List<TrackSegment> run, Func<TrackSegment, SegmentRide> ride)
    {
        BeginChange();
        foreach (var segment in run)
            _world.Track.SetRide(segment, ride(segment));
        EndChange();
    }

    /// A curve run with spirals put in at both ends: the straight runs either side, its far ends, and the parts laid between them;
    /// null where the run isn't a curve between two straights with no spirals yet, where a junction's on any of them, or where no spiral
    /// fits (too slow, or too short a straight either side). Two curves turning the same way (as a join lays them) are made one first
    /// (TrackGeometry.OneCurve), round the same point their straights meet at.
    private (List<TrackSegment> Taken, TrackNode From, TrackNode To, TrackNode[] Ends, List<Part> Parts, bool[] Inner)? SpiralsFor(List<TrackSegment> run)
    {
        // (Worked out once for the run as the track is, not every frame it's shown.)
        var key = (run[0].Id, _world.Track.Version, run[0].TrackType, run[0].SpeedLimit);
        if (_spiralsFor is { } known && known.Key == key)
            return known.Spirals;
        var spirals = SpiralsWorkedOut(run);
        _spiralsFor = (key, spirals);
        return spirals;
    }

    /// The spirals a run could have put in, and the run they were worked out for, as the track was then.
    private ((int Id, int Version, string Type, double? Speed) Key, (List<TrackSegment> Taken, TrackNode From, TrackNode To, TrackNode[] Ends, List<Part> Parts, bool[] Inner)? Spirals)? _spiralsFor;

    private (List<TrackSegment> Taken, TrackNode From, TrackNode To, TrackNode[] Ends, List<Part> Parts, bool[] Inner)? SpiralsWorkedOut(List<TrackSegment> run)
    {
        var (ordered, a, b) = RunOf(run[0]);
        var merged = TrackGeometry.Merged(Walked(ordered, a));
        if (merged is not ([{ Curve: true }] or [{ Curve: true }, { Curve: true }]) || a.Segments.Count != 2 || b.Segments.Count != 2 || _world.Track.JunctionAt(a) is not null ||
            _world.Track.JunctionAt(b) is not null)
            return null;
        // (Each straight's far end: the end not at the curve.)
        var (beforeRun, beforeA, beforeB) = RunOf(Beyond(a, ordered[0]));
        var (afterRun, afterA, afterB) = RunOf(Beyond(b, ordered[^1]));
        var (farA, farB) = (beforeA == a ? beforeB : beforeA, afterA == b ? afterB : afterA);
        if (farA == farB || farA == b || farB == a)
            return null;
        var before = TrackGeometry.Merged(Walked(OrderedFrom(beforeRun, farA), farA));
        var after = TrackGeometry.Merged(Walked(OrderedFrom(afterRun, b), b));
        if (before is not [{ IsStraight: true } straightIn] || after is not [{ IsStraight: true } straightOut])
            return null;
        var taken = beforeRun.Concat(ordered).Concat(afterRun).ToList();
        if (taken.Any(_world.Track.IsFixed))
            return null;
        var curve = merged[0];
        if (merged is [var first, var last])
        {
            if (TrackGeometry.OneCurve(straightIn, first, last, straightOut, c => TrackCant.SpiralLength(run[0].TrackType, c.Radius, run[0].SpeedLimit))
                is not [var shortIn, var one, var shortOut])
                return null;
            (straightIn, curve, straightOut) = (shortIn, one, shortOut);
        }

        var (parts, inner) = TrackGeometry.WithSpirals([straightIn, curve, straightOut],
            c => TrackCant.SpiralLength(run[0].TrackType, c.Radius, run[0].SpeedLimit));
        return parts.Count == 3 ? null : (taken, farA, farB, [a, b], parts, inner);
    }

    /// A run's segments in order from one of its ends.
    private static List<TrackSegment> OrderedFrom(List<TrackSegment> run, TrackNode end)
    {
        var (ordered, a, _) = RunOf(run[0]);
        if (a != end)
            ordered.Reverse();
        return ordered;
    }

    /// A run's parts the way it's walked from one of its ends.
    private static List<Part> Walked(List<TrackSegment> ordered, TrackNode from)
    {
        var parts = new List<Part>();
        var at = from;
        foreach (var segment in ordered)
        {
            parts.Add(segment.From == at ? segment.Part : segment.Part.Reversed());
            at = Other(segment, at);
        }

        return parts;
    }

    /// The curve and the straights either side taken up and laid again with spirals, as one change: keeping the curve's kind, speed
    /// limit, name, signal rules and how it's built on the curve and its spirals, and each straight's own on it.
    private void AddSpirals(List<TrackSegment> run, (List<TrackSegment> Taken, TrackNode From, TrackNode To, TrackNode[] Ends, List<Part> Parts, bool[] Inner) spirals)
    {
        if (_world.Terrain is not { } terrain)
            return;
        BeginChange();
        LaySpirals(run[0], spirals, terrain.Source);
        EndChange();
        _selectedRun = null;
    }

    /// AddSpirals' laying, inside a change already begun: the segments laid.
    private List<TrackSegment> LaySpirals(TrackSegment curve, (List<TrackSegment> Taken, TrackNode From, TrackNode To, TrackNode[] Ends, List<Part> Parts, bool[] Inner) spirals,
        TerrainSource source)
    {
        var (straightIn, straightOut) = (spirals.Taken[0], spirals.Taken[^1]);
        _world.Track.TakeUp(spirals.Taken, spirals.Ends);
        var laid = _world.Track.LayChain(HeightAt(source), spirals.Parts, spirals.From, spirals.To, curve.TrackType, spirals.Inner, curve.SpeedLimit,
            curve.Name, curve.RuleSet, curve.Number);
        // (The straights are the first and last parts laid: their pieces up to the first spiral, and from the last.)
        var firstSpiral = laid.FindIndex(s => s.Part.Spiral);
        var lastSpiral = laid.FindLastIndex(s => s.Part.Spiral);
        for (var k = 0; k < laid.Count; k++)
        {
            var like = k < firstSpiral ? straightIn : k > lastSpiral ? straightOut : curve;
            var segment = laid[k];
            if (like != curve)
            {
                _world.Track.SetSpeedLimit(segment, like.SpeedLimit);
                _world.Track.SetName(segment, like.Name);
                _world.Track.SetRuleSet(segment, like.RuleSet);
            }

            _world.Track.SetRide(segment, new SegmentRide(like.Cant, like.Rail, like.Ties, like.Look));
            _world.Track.SetPaved(segment, like.Paved);
        }

        return laid;
    }
}
