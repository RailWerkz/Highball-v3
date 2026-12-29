using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// Gates in the chain link fences (World.GateLine). With Gate, a click on a stretch of fence puts one there: over every track it crosses by the
/// click, over a road, or to walk through. A gate's the stretch between two of its fence's points: with Move either's dragged along the
/// fence to make it wider or narrower.
public sealed partial class EditorScreen
{
    /// Whether the Fence tool's putting in gates, what for, and the gate picked in the picked fence (its number).
    private bool _gateLay;
    private GateKind _gateKind = GateKind.Track;
    private int? _gatePicked;

    /// The gate a click would put in: its two posts.
    private ((double X, double Z) A, (double X, double Z) B)? _gateGhost;

    /// How near a gate's post is to a point already there to go on it (metres); how far off a road is still the one clicked at; how
    /// straight a fence is where a gate was to lose its posts' points with it (the cosine of the turn).
    private const double GateSnap = 0.5, GateRoadReach = 3.0, GateStraight = 0.9998;

    private void SetFenceMode(bool gate)
    {
        SetTool(Tool.Fence);
        _gateLay = gate;
        _fencePoints.Clear();
    }

    private static string GateName(GateKind kind) => kind switch { GateKind.Track => "Track gate", GateKind.Road => "Road gate", _ => "Walk gate" };

    private FenceGate? GatePicked() => _gatePicked is { } number ? FencePicked()?.Look.GateOf(number) : null;

    /// Where a gate goes on a stretch of fence clicked so far along it: how far along its two posts are; or why there can't be one.
    private (double From, double To)? GatePlace(FenceLook look, int stretch, double along, TerrainSource source, out string why)
    {
        var (a, b) = (look.Points[stretch], look.Points[stretch + 1]);
        var length = FenceGap(a, b);
        var leaves = _gateKind == GateKind.Walk ? 1 : 2;
        var (from, to) = (0.0, 0.0);
        why = "";
        if (_gateKind == GateKind.Track)
        {
            var tracks = _world.TracksAcross(a, b, source);
            if (tracks.Count == 0)
            {
                why = "This stretch of fence doesn't cross a track";
                return null;
            }

            // (The track nearest the click, and those so near it that gates of their own would overlap.)
            var (first, last) = (tracks.IndexOf(tracks.MinBy(t => Math.Abs(t.Along - along))), 0);
            double Side(int k, double clear) => clear / Math.Max(tracks[k].Sine, 0.05);
            for (last = first; last + 1 < tracks.Count && tracks[last + 1].Along - tracks[last].Along < Side(last, GateLine.TrackSide) + Side(last + 1, GateLine.TrackSide);)
                last++;
            while (first > 0 && tracks[first].Along - tracks[first - 1].Along < Side(first, GateLine.TrackSide) + Side(first - 1, GateLine.TrackSide))
                first--;
            // (Its posts nearer than they'd be, but still clear, where that lets it be narrow enough.)
            var spare = GateLine.Apart(GateLine.WidestTwo(look.Height), leaves, look.Height) - (tracks[last].Along - tracks[first].Along);
            var clear = Math.Min(GateLine.TrackSide, spare / (Side(first, 1.0) + Side(last, 1.0)));
            if (clear < GateLine.TrackClear)
            {
                why = $"The tracks here need a gate wider than {Units.Length(GateLine.WidestTwo(look.Height))}";
                return null;
            }

            (from, to) = (tracks[first].Along - Side(first, clear), tracks[last].Along + Side(last, clear));
            var (least, most) = (tracks[first].Along - Side(first, GateLine.TrackClear), tracks[last].Along + Side(last, GateLine.TrackClear));
            if (least < 0.0 || most > length)
            {
                why = "The fence turns too near the track for a gate";
                return null;
            }

            (from, to) = (Math.Max(from, 0.0), Math.Min(to, length));
            (from, to) = (from < GateSnap ? 0.0 : from, length - to < GateSnap ? length : to);
        }
        else
        {
            var width = _gateKind == GateKind.Walk ? GateLine.WalkWidth : GateLine.RoadWidth;
            if (_gateKind == GateKind.Road && _world.RoadsAcross(a, b) is { Count: > 0 } roads && roads.MinBy(r => Math.Abs(r.Along - along)) is var road &&
                Math.Max(road.Sine, 0.05) is var sine && Math.Abs(road.Along - along) < road.Half / sine + GateRoadReach)
                (along, width) = (road.Along, (road.Half + GateLine.RoadSide) * 2.0 / sine);
            if (leaves == 2 && width > GateLine.WidestTwo(look.Height))
            {
                why = $"The road here needs a gate wider than {Units.Length(GateLine.WidestTwo(look.Height))}";
                return null;
            }

            var half = GateLine.Apart(width, leaves, look.Height) * 0.5;
            if (length >= half * 2.0)
                along = Math.Clamp(along, half, length - half);
            (from, to) = (along - half, along + half);
            // (One that'd leave too short a bit of fence beside it slid up to the end of the stretch.)
            if (from < GateSnap)
                (from, to) = (0.0, half * 2.0);
            else if (length - to < GateSnap)
                (from, to) = (length - half * 2.0, length);
            if (length - to < GateSnap && length - to > -GateSnap)
                to = length;
            if (from < GateSnap)
                from = 0.0;
        }

        if (to > length + 1e-6 || !GateLine.Fits(to - from, leaves, look.Height))
        {
            why = "This stretch of fence is too short for the gate";
            return null;
        }

        return (from, to);
    }

    /// A gate put in a stretch of a fence, as one change to undo; then picked.
    private void LayGate(Fence fence, int stretch, (double From, double To) at)
    {
        var look = fence.Look;
        var (a, b) = (look.Points[stretch], look.Points[stretch + 1]);
        var length = FenceGap(a, b);
        (double X, double Z) Along(double s) => (a.X + (b.X - a.X) * s / length, a.Z + (b.Z - a.Z) * s / length);
        if (at.To < length)
            look = look.With(stretch, Along(at.To));
        if (at.From > 0.0)
            look = look.With(stretch++, Along(at.From));
        var number = look.Gates.Length == 0 ? 1 : look.Gates.Max(g => g.Number) + 1;
        look = look with { Gates = [.. look.Gates, new FenceGate(number, stretch, _gateKind, true, false)] };
        BeginChange();
        _world.Fences.Set(fence, look);
        EndChange();
        (_fencePicked, _gatePicked, _fencePoint) = (fence.Id, number, null);
    }

    /// Once a frame putting in gates: where one would go under the pointer; a click puts it there, or picks a gate already there.
    private void GateInput(TerrainSource source, float2 origin, float2 size)
    {
        var mouse = ImGui.GetIO().MousePos;
        var clicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        _structureClicked |= clicked;
        if (FenceUnderPointer(mouse, source, origin, size) is not var (fence, stretch, along))
            return;
        if (fence.Look.GateAt(stretch) is { } there)
        {
            if (clicked)
                (_fencePicked, _gatePicked, _fencePoint) = (fence.Id, there.Number, null);
            return;
        }

        if (GatePlace(fence.Look, stretch, along, source, out var why) is not { } place)
        {
            if (clicked)
                Say(why, Log.Level.Warn);
            return;
        }

        if (clicked)
        {
            ClearSelection();
            LayGate(fence, stretch, place);
            return;
        }

        var (a, b) = (fence.Look.Points[stretch], fence.Look.Points[stretch + 1]);
        var length = FenceGap(a, b);
        _gateGhost = ((a.X + (b.X - a.X) * place.From / length, a.Z + (b.Z - a.Z) * place.From / length), (a.X + (b.X - a.X) * place.To / length, a.Z + (b.Z - a.Z) * place.To / length));
    }

    /// Where a gate's post dragged to a place goes: along the fence, where it runs straight on from the gate, and no wider nor narrower than
    /// it can be. Any other point where it's dragged to.
    private static (double X, double Z) GatePostAt(FenceLook look, int point, (double X, double Z) to)
    {
        var last = look.Points.Length - 1;
        var closed = last >= 3 && look.Points[0] == look.Points[^1];
        foreach (var gate in look.Gates)
        {
            int here;
            if (gate.Stretch == point || closed && point == last && gate.Stretch == 0)
                here = gate.Stretch;
            else if (gate.Stretch + 1 == point || closed && point == 0 && gate.Stretch + 1 == last)
                here = gate.Stretch + 1;
            else
                continue;
            var other = here == gate.Stretch ? here + 1 : here - 1;
            var beyond = here * 2 - other;
            if (closed)
                beyond = beyond < 0 ? last - 1 : beyond > last ? 1 : beyond;
            if (beyond < 0 || beyond > last)
                continue;
            var (fixed_, was, on) = (look.Points[other], look.Points[here], look.Points[beyond]);
            var (length, whole) = (FenceGap(fixed_, was), FenceGap(fixed_, on));
            var way = ((on.X - fixed_.X) / whole, (on.Z - fixed_.Z) / whole);
            if (((was.X - fixed_.X) * way.Item1 + (was.Z - fixed_.Z) * way.Item2) / length < GateStraight)
                continue;
            var (least, most) = gate.Leaves == 1 ? (GateLine.NarrowestOne, GateLine.WidestOne) : (GateLine.NarrowestTwo, GateLine.WidestTwo(look.Height));
            var apart = Math.Clamp((to.X - fixed_.X) * way.Item1 + (to.Z - fixed_.Z) * way.Item2, GateLine.Apart(least, gate.Leaves, look.Height),
                Math.Min(GateLine.Apart(most, gate.Leaves, look.Height), whole - FenceApart));
            return (fixed_.X + way.Item1 * apart, fixed_.Z + way.Item2 * apart);
        }

        return to;
    }

    /// Whether the track gates with a post at a place moved are still clear of the tracks there, and over as many as they were.
    private bool GatesClear(FenceLook before, FenceLook after, (double X, double Z) moved, TerrainSource source)
    {
        foreach (var gate in after.Gates.Where(g => g.Kind == GateKind.Track))
        {
            var (a, b) = (after.Points[gate.Stretch], after.Points[gate.Stretch + 1]);
            if (FenceGap(a, moved) > FenceSame && FenceGap(b, moved) > FenceSame)
                continue;
            if (_world.Track.SegmentsNear(moved, GateLine.TrackClear).Any(s => s.Part.DistanceTo(moved) < GateLine.TrackClear - 0.001) ||
                before.GateOf(gate.Number) is { } was && _world.TracksAcross(a, b, source).Count < _world.TracksAcross(before.Points[was.Stretch], before.Points[was.Stretch + 1], source).Count)
                return false;
        }

        return true;
    }

    private void SetGate(Fence fence, FenceGate gate)
    {
        BeginChange();
        _world.Fences.Set(fence, fence.Look with { Gates = [.. fence.Look.Gates.Select(g => g.Number == gate.Number ? gate : g)] });
        EndChange();
    }

    /// A gate taken away, plain fence in its place; the points its posts were with it, where the fence runs straight through them and nothing
    /// else is at them.
    private void DeleteGate(Fence fence, FenceGate gate)
    {
        var look = fence.Look with { Gates = [.. fence.Look.Gates.Where(g => g != gate)] };
        foreach (var k in new[] { gate.Stretch + 1, gate.Stretch })
        {
            var p = look.Points;
            if (k == 0 || k == p.Length - 1 || look.GateAt(k) is not null || look.GateAt(k - 1) is not null || FencesSharing(p[k]).Count > 1)
                continue;
            var (before, after) = (FenceGap(p[k - 1], p[k]), FenceGap(p[k], p[k + 1]));
            if (((p[k].X - p[k - 1].X) * (p[k + 1].X - p[k].X) + (p[k].Z - p[k - 1].Z) * (p[k + 1].Z - p[k].Z)) / (before * after) > GateStraight &&
                !(p.Length == 4 && p[0] == p[^1]))
                look = look.Without(k);
        }

        BeginChange();
        _world.Fences.Set(fence, look);
        EndChange();
        (_gatePicked, _fencePoint) = (null, null);
        Sfx.Back();
    }

    /// The picked gate in the Inspector: how wide the way through it is, the side it opens to, how it stands when the route starts; and it
    /// taken away.
    private void GateSection(float width)
    {
        if (FencePicked() is not { } fence || GatePicked() is not { } gate)
            return;
        Section(GateName(gate.Kind));
        ImGui.TextWrapped(Units.Length(GateLine.Sized(FenceGap(fence.Look.Points[gate.Stretch], fence.Look.Points[gate.Stretch + 1]), gate.Leaves, fence.Look.Height).Width));
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        ImGui.Text("Opens to");
        if (Segment("Left##gateside", gate.Left, half, Accent) && !gate.Left)
            SetGate(fence, gate with { Left = true });
        ImGui.SameLine();
        if (Segment("Right##gateside", !gate.Left, half, Accent) && gate.Left)
            SetGate(fence, gate with { Left = false });
        ImGui.Text("When the route starts");
        if (Segment("Shut##gatestands", !gate.Open, half, Accent) && gate.Open)
            SetGate(fence, gate with { Open = false });
        ImGui.SameLine();
        if (Segment("Open##gatestands", gate.Open, half, Accent) && !gate.Open)
            SetGate(fence, gate with { Open = true });
        if (Segment("Delete gate##gate", false, half, Accent))
            DeleteGate(fence, gate);
    }

    private static readonly (GateKind, string)[] GateKinds = [(GateKind.Track, "Track"), (GateKind.Road, "Road"), (GateKind.Walk, "Walk")];

    /// What the gates put in are for, or how the fences laid are: on EDITOR_V4's settings line, and in the old editor's band.
    private void FenceSettings()
    {
        if (_gateLay)
        {
            LineChoice("Gate", GateKinds, _gateKind, kind => _gateKind = kind);
            return;
        }

        LineChoice("Height", FenceHeights, _fenceHeight, height => _fenceHeight = height);
        LineChoice("Barbed wire", FenceTops, _fenceBarbed, barbed => _fenceBarbed = barbed);
        LineChoice("Color", FenceColors, _fenceColor, color => _fenceColor = color);
    }

    private void DrawFenceWindow()
    {
        if (_selectMode)
            return;
        var width = S(340f);
        if (!BeginToolWindow(_gateLay ? "Gate" : "Fence", ref width))
            return;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(5f), S(5f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(7f), S(3f)));
        var third = new float2((width - S(16f)) / 3f, 0f);
        if (!_gateLay)
            FenceOptions(width, new FenceLook([]) { Height = _fenceHeight, Barbed = _fenceBarbed, Color = _fenceColor }, look => (_fenceHeight, _fenceBarbed, _fenceColor) = (look.Height, look.Barbed, look.Color));
        foreach (var (kind, name) in _gateLay ? GateKinds : [])
        {
            if (kind != GateKind.Track)
                ImGui.SameLine();
            if (Segment($"{name}##gatekind", _gateKind == kind, third, Accent))
                _gateKind = kind;
        }

        ImGui.PopStyleVar(2);
        EndToolWindow();
    }

    // --- Problems. ---

    /// The fences as the checks last saw them, by their ids, and which change to them that was.
    private readonly Dictionary<int, (Fence Fence, FenceLook Look)> _fencesChecked = [];
    private int _fencesCheckedOf = -1;

    /// The tiles any fence read in, let go or changed since runs through, to be checked again.
    private void QueueFenceProblems(HashSet<Tile> loaded)
    {
        if (_world.Fences.Version == _fencesCheckedOf)
            return;
        _fencesCheckedOf = _world.Fences.Version;
        foreach (var (id, (_, look)) in _fencesChecked.ToList())
            if (!_world.Fences.Items.TryGetValue(id, out var now) || now.Look != look)
            {
                Queue(look);
                _fencesChecked.Remove(id);
            }

        foreach (var (id, fence) in _world.Fences.Items)
            if (_fencesChecked.TryAdd(id, (fence, fence.Look)))
                Queue(fence.Look);

        void Queue(FenceLook look)
        {
            foreach (var tile in loaded)
                if (Enumerable.Range(0, look.Points.Length - 1).Any(k => FenceIn(tile, look.Points[k], look.Points[k + 1])))
                    QueueProblems(tile);
        }
    }

    /// Whether a stretch of fence may run through a tile.
    private static bool FenceIn(Tile tile, (double X, double Z) a, (double X, double Z) b) =>
        Tiles.Under(a) is var p && Tiles.Under(b) is var q && tile.I >= Math.Min(p.I, q.I) && tile.I <= Math.Max(p.I, q.I) && tile.J >= Math.Min(p.J, q.J) && tile.J <= Math.Max(p.J, q.J);

    /// Fences across a tile's track with no gate there: one for each place, however many tracks.
    private void FenceChecks(Tile tile, List<Problem> found)
    {
        if (_world.Terrain is not { } terrain)
            return;
        foreach (var fence in _world.Fences.Items.Values)
            for (var k = 0; k + 1 < fence.Look.Points.Length; k++)
            {
                var (a, b) = (fence.Look.Points[k], fence.Look.Points[k + 1]);
                if (!FenceIn(tile, a, b) || fence.Look.GateAt(k) is not null)
                    continue;
                var (length, last) = (FenceGap(a, b), double.MinValue);
                foreach (var (along, _, _) in _world.TracksAcross(a, b, terrain.Source))
                {
                    var at = (a.X + (b.X - a.X) * along / length, a.Z + (b.Z - a.Z) * along / length);
                    if (along - last > GateLine.TrackSide * 2.0 && Tiles.Under(at) == tile)
                        found.Add(new Problem(Severity.Warning, "Fence across track", $"Fence {fence.Id} crosses the track with no gate", at, SelKind.None, fence));
                    last = along;
                }
            }
    }
}
