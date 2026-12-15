using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Bridges & Tunnels tool's Tunnels page, over the 3D view: the track on screen; where it lies deeper in the ground than a portal's
/// headwall stands (TunnelCandidates: a tunnel could be there), lit; where OpenStreetMap has a railway tunnel; each tunnel set from portal
/// to portal, red where the ground over it is too thin to cover it (built up over it), with a ring on each portal. A click on a lit
/// stretch makes a tunnel of it; a drag along any track makes one from where it was pressed to where it's let go, bored where its
/// portals are deep enough for a headwall, else a box (cut and cover) (not with Select, Move or Rotate on); a click on a portal's ring
/// picks it, a click on a tunnel's track the tunnel, its type switched in the Tunnel section. With Move, a press on a portal's ring drags
/// it along its track; with Rotate, a box's, its headwall turned from square to the track towards the pointer (TrackTunnel.MostSkew either
/// way), its line shown as it's turned; Line up with road turns each to the nearest road's way. Each a change to undo.
public sealed partial class EditorScreen
{
    /// The tunnel picked (its object); a portal of it being dragged (whether its far one) and how far along its track it's got; a tunnel
    /// being made by a drag (the track's run, where it was pressed, where it's got to).
    private RouteObject? _tunnelPicked;
    private (bool Far, double At)? _tunnelDrag;
    private (TrackBridge Run, double From, double To)? _tunnelMaking;

    /// A picked box's headwall being turned: which portal (whether its far one, Along's To) and how far from square (degrees).
    private (bool Far, double Degrees)? _tunnelTurn;

    /// The picked tunnel's portal picked (whether its far one, Along's To), if a portal's ring was clicked rather than its track.
    private bool? _tunnelPortal;

    /// How far from a portal's middle a road is looked for to line its headwall up with (metres).
    private const double RoadReach = 40.0;

    /// How far apart along the track the ground over it's looked at (metres), and how short a tunnel can be.
    private const double CoverStep = 4.0, TunnelShortest = 20.0;

    /// Each segment's stretches deep enough in the ground for a tunnel (shares of the way along it), kept till the track or the ground
    /// changes.
    private readonly Dictionary<TrackSegment, (int Stamp, List<(double From, double To)> Deep)> _tunnelCandidates = [];

    private void ClearTunnel() => (_tunnelPicked, _tunnelDrag, _tunnelMaking, _tunnelTurn, _tunnelPortal) = (null, null, null, null, null);

    /// How deep the track lies in the untouched ground at a place along a run (the ground over its formation, metres).
    private double CoverAt(TrackBridge run, double s, Func<double, double, double> groundAt)
    {
        var (at, _, height) = run.Point(_world.Track, s);
        var ground = groundAt(at.X, at.Z);
        return double.IsNaN(ground) ? 0.0 : ground - height;
    }

    /// How high over its formation a tunnel of a single track stands at its portal: what the ground over a portal has to be.
    private static double PortalCover => TrackNetwork.PortalCover;

    /// The stretches of a segment that lie deep enough for a portal (TrackNetwork.TunnelCandidates), kept till it or the ground changes.
    private List<(double From, double To)> TunnelCandidates(TrackSegment segment, Func<double, double, double> groundAt, int stamp)
    {
        if (_tunnelCandidates.TryGetValue(segment, out var kept) && kept.Stamp == stamp)
            return kept.Deep;
        var deep = _world.Track.TunnelCandidates(segment, groundAt);
        _tunnelCandidates[segment] = (stamp, deep);
        return deep;
    }

    /// The tunnels of the track on screen, each once.
    private List<TrackTunnel> TunnelsInView()
    {
        var tiles = _visibleSegments.Select(s => s.Tile).ToHashSet();
        var found = new Dictionary<int, TrackTunnel>();
        foreach (var tile in tiles)
            foreach (var tunnel in _world.Track.TunnelsNear(tile))
                found.TryAdd(tunnel.Object.Id, tunnel);
        return [.. found.Values];
    }

    /// Where a tunnel's portal's ring is: over its crown, in its bore's middle.
    private (double X, double Y, double Z) PortalRing(TerrainSource source, TrackTunnel tunnel, double s)
    {
        var (at, way, height) = tunnel.Along.Point(_world.Track, s);
        var left = JunctionGeometry.LeftOf(way);
        var ground = Ground(source, (at.X + left.X * tunnel.Middle, at.Z + left.Z * tunnel.Middle));
        return (ground.X, height + tunnel.Crown, ground.Z);
    }

    /// A place on a portal's headwall's line (its far one: Along's To), turned so far (how far along for each metre to the left), so far to
    /// the left of its bore's middle, at its top: the route's metres, and its height.
    private (double X, double Y, double Z) OnHeadwall(TerrainSource source, TrackTunnel tunnel, bool far, double skew, double x)
    {
        var (at, way, height) = tunnel.Along.Point(_world.Track, (far ? tunnel.Along.To : tunnel.Along.From) + x * skew);
        var left = JunctionGeometry.LeftOf(way);
        var ground = Ground(source, (at.X + left.X * (tunnel.Middle + x), at.Z + left.Z * (tunnel.Middle + x)));
        return (ground.X, height + tunnel.Head, ground.Z);
    }

    /// How far a box's headwall reaches to either side of its bore's middle (its turning ring at its left end).
    private static double HeadwallHalf(TrackTunnel tunnel) => tunnel.BoreHalf + Trackbed.Lining + Trackbed.Wing;

    /// How far from square (degrees, TrackTunnel.MostSkew at most either way) a portal's headwall stands to run through a place (the
    /// route's metres): so far along the track from its middle for so far across; null too near its middle across to tell.
    private double? SkewThrough(TrackTunnel tunnel, bool far, (double X, double Z) p)
    {
        var (at, way, _) = tunnel.Along.Point(_world.Track, far ? tunnel.Along.To : tunnel.Along.From);
        var left = JunctionGeometry.LeftOf(way);
        var (dx, dz) = (p.X - at.X - left.X * tunnel.Middle, p.Z - at.Z - left.Z * tunnel.Middle);
        var across = dx * left.X + dz * left.Z;
        if (Math.Abs(across) < 1.0)
            return null;
        return Math.Clamp(Math.Atan((dx * way.X + dz * way.Z) / across) * 180.0 / Math.PI, -TrackTunnel.MostSkew, TrackTunnel.MostSkew);
    }

    /// How far from square (degrees) a portal's headwall stands to run the way the nearest road to its middle runs (within RoadReach);
    /// null where there's none, or one running with the track.
    private double? SkewToRoad(TrackTunnel tunnel, bool far)
    {
        var (at, way, _) = tunnel.Along.Point(_world.Track, far ? tunnel.Along.To : tunnel.Along.From);
        var left = JunctionGeometry.LeftOf(way);
        var middle = (at.X + left.X * tunnel.Middle, at.Z + left.Z * tunnel.Middle);
        if (_world.Roads.SegmentsNear(middle, RoadReach).OrderBy(r => r.Part.DistanceTo(middle)).FirstOrDefault() is not { } road)
            return null;
        var runs = road.Part.DirectionAt(road.Part.NearestShare(middle));
        var across = runs.X * left.X + runs.Z * left.Z;
        if (Math.Abs(across) < 1e-6)
            return null;
        return Math.Clamp(Math.Atan((runs.X * way.X + runs.Z * way.Z) / across) * 180.0 / Math.PI, -TrackTunnel.MostSkew, TrackTunnel.MostSkew);
    }

    /// A tunnel's headwalls turned (degrees from square, at Along's From and at its To; null, left as it is), as one change to undo, the
    /// roads over it graded again and its track's trackbed and meshes due again.
    private void TurnTunnel(TrackTunnel tunnel, double? from, double? to)
    {
        var o = tunnel.Object;
        var (first, end) = tunnel.Turned ? (to, from) : (from, to);
        BeginChange();
        if (o.Id > 0)
            _world.Track.DeleteObject(o);
        var roads = _world.RoadBridges.RoadsOver(tunnel.Along, tunnel.Along.From, tunnel.Along.To);
        _tunnelPicked = _world.Track.PlaceObject(o with { Skew = first ?? o.Skew, EndSkew = end ?? o.EndSkew });
        RegradeOver(roads);
        EndChange();
        TunnelDue(tunnel.Along);
    }

    /// Whether a bored tunnel's portal can stand so far along a run: the ground over it's as deep as its headwall's high.
    private bool PortalCovered(TrackBridge run, double s, Func<double, double, double> groundAt) => CoverAt(run, s, groundAt) >= PortalCover;

    /// A tunnel set from one place along a run to another, as one change to undo (in place of one, if given: of its type; else bored
    /// where both portals are deep enough for a headwall, a box where not; or of the type given), its track's trackbed and meshes due
    /// again; nothing where it's too short.
    private RouteObject? SetTunnel(TrackBridge run, double from, double to, Func<double, double, double> groundAt, RouteObject? was = null, TunnelType? type = null)
    {
        (from, to) = (Math.Min(from, to), Math.Max(from, to));
        if (to - from < TunnelShortest)
            return null;
        var bore = type ?? was?.Bore ?? (PortalCovered(run, from, groundAt) && PortalCovered(run, to, groundAt) ? TunnelType.Bored : TunnelType.Box);
        var (a, _, height) = run.Point(_world.Track, from);
        var (b, _, _) = run.Point(_world.Track, to);
        // (Its headwalls' turns kept with the portals they were at.)
        var (skew, endSkew) = (0.0, 0.0);
        if (was is not null)
        {
            static double Apart((double X, double Z) p, double x, double z) => Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));
            var kept = Apart(a, was.X, was.Z) + Apart(b, was.EndX, was.EndZ) <= Apart(a, was.EndX, was.EndZ) + Apart(b, was.X, was.Z);
            (skew, endSkew) = kept ? (was.Skew, was.EndSkew) : (was.EndSkew, was.Skew);
        }

        BeginChange();
        // (One found, not set, is left: the one set in its place is kept over it.)
        if (was is { Id: > 0 })
            _world.Track.DeleteObject(was);
        var roads = _world.RoadBridges.RoadsOver(run, from, to);
        if (was is not null && _world.Track.TunnelOf(was) is { } before)
            roads.UnionWith(_world.RoadBridges.RoadsOver(before.Along, before.Along.From, before.Along.To));
        var placed = _world.Track.PlaceObject(new RouteObject
        {
            Kind = ObjectKind.Tunnel, Model = "tunnel", X = a.X, Y = height, Z = a.Z, EndX = b.X, EndZ = b.Z, Bore = bore, Skew = skew, EndSkew = endSkew,
        });
        RegradeOver(roads);
        EndChange();
        TunnelDue(run);
        return placed;
    }

    /// The roads over a tunnel graded again (up over it, or back down where it's gone), their trackbed due again.
    private void RegradeOver(HashSet<RoadSegment> roads)
    {
        if (roads.Count == 0 || _world.Terrain is not { } terrain)
            return;
        _world.Roads.Regrade(roads, terrain.Source.LoadedGroundAtRoute(), _world.CrossingHeightAt(terrain.Source), _world.RoadBridges.RoadLeast());
        _world.TrackbedDue(roads.Select(r => r.Tile).Distinct());
    }

    /// The trackbed and meshes of the tiles a run passes through (and round them) due again.
    private void TunnelDue(TrackBridge run) => _world.TrackbedDue(run.Run.Select(r => r.Segment.Tile).Distinct());

    /// Once a frame on the Tunnels page: a portal dragged, set once let go; a tunnel being made, made once let go; Delete takes the picked
    /// tunnel away; a press picks a portal's ring, a tunnel, a lit stretch (a tunnel made of it), or starts a drag along other track.
    private void TunnelInput(bool over, TerrainSource source, float2 origin, float2 size)
    {
        var io = ImGui.GetIO();
        var groundAt = source.LoadedGroundAtRoute();
        var tunnels = TunnelsInView();
        var picked = _tunnelPicked is { } p ? tunnels.Find(t => t.Object.Id == p.Id) : null;
        if (picked is null)
            (_tunnelPicked, _tunnelDrag, _tunnelTurn, _tunnelPortal) = (null, null, null, null);

        if (_tunnelTurn is { } turn && picked is { } turning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground && SkewThrough(turning, turn.Far, source.ToRoute(ground.X, ground.Z)) is { } degrees)
                    _tunnelTurn = turn with { Degrees = degrees };
                return;
            }

            _tunnelTurn = null;
            TurnTunnel(turning, turn.Far ? null : turn.Degrees, turn.Far ? turn.Degrees : null);
            return;
        }

        if (_tunnelDrag is { } drag && picked is { } dragged)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                    _tunnelDrag = drag with { At = dragged.Along.Nearest(source.ToRoute(ground.X, ground.Z)).S };
                return;
            }

            _tunnelDrag = null;
            var (from, to) = drag.Far ? (dragged.Along.From, drag.At) : (drag.At, dragged.Along.To);
            if (SetTunnel(dragged.Along, from, to, groundAt, dragged.Object) is { } moved)
                _tunnelPicked = moved;
            return;
        }

        if (_tunnelMaking is { } making)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (Pick(io.MousePos, origin, size, source) is { } ground)
                    _tunnelMaking = making with { To = making.Run.Nearest(source.ToRoute(ground.X, ground.Z)).S };
                return;
            }

            _tunnelMaking = null;
            _tunnelPicked = SetTunnel(making.Run, making.From, making.To, groundAt);
            return;
        }

        if (picked is not null && !io.WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
        {
            DeleteTunnel(picked);
            Sfx.Back();
            return;
        }

        if (!over || _fly.Looking || !ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            return;
        foreach (var tunnel in tunnels)
            foreach (var far in (ReadOnlySpan<bool>)[false, true])
                if (Project(PortalRing(source, tunnel, far ? tunnel.Along.To : tunnel.Along.From), origin, size) is { } ring && Distance(ring, io.MousePos) < S(SpotPixels))
                {
                    // (Picked; with Move dragged along its track, with Rotate a box's headwall turned towards the pointer.)
                    ClearSelection();
                    (_tunnelPicked, _tunnelPortal, _structureClicked) = (tunnel.Object, far, true);
                    if (PartsMove)
                        _tunnelDrag = (far, far ? tunnel.Along.To : tunnel.Along.From);
                    else if (PartsTurn && tunnel.Box)
                        _tunnelTurn = (far, Math.Atan(far ? tunnel.SkewTo : tunnel.SkewFrom) * 180.0 / Math.PI);
                    return;
                }

        (_tunnelPicked, _tunnelPortal) = (null, null);
        if (SegmentUnderPointer(io.MousePos, source, origin, size) is not { } segment || Pick(io.MousePos, origin, size, source) is not { } pressed)
            return;
        var pieces = _world.Track.RunPieces(segment);
        var run = new TrackBridge(pieces, 0.0, pieces.Max(r => Math.Max(r.S0, r.S1)));
        var at = source.ToRoute(pressed.X, pressed.Z);
        var s = run.Nearest(at).S;
        if (tunnels.Find(t => t.Members.Exists(m => m.Run[0].Segment == pieces[0].Segment && s >= m.From && s <= m.To)) is { } on)
        {
            ClearSelection();
            (_tunnelPicked, _structureClicked) = (on.Object, true);
            return;
        }

        // (Selecting, moving or turning, track off a tunnel makes none: the click's Select's.)
        if (_selectMode)
            return;
        ClearSelection();

        // (On a lit stretch: a tunnel of all of it, as far as it runs on along the run.)
        var t = segment.Part.NearestShare(at);
        var stamp = HashCode.Combine(_world.Track.Version, source.GroundVersion, source.FullVersion);
        if (TunnelCandidates(segment, groundAt, stamp).Exists(c => t >= c.From && t <= c.To))
        {
            var (from, to) = (s, s);
            while (from - CoverStep >= 0.0 && PortalCovered(run, from - CoverStep, groundAt))
                from -= CoverStep;
            while (to + CoverStep <= run.To && PortalCovered(run, to + CoverStep, groundAt))
                to += CoverStep;
            _tunnelPicked = SetTunnel(run, from, to, groundAt);
            return;
        }

        _tunnelMaking = (run, s, s);
    }

    private void DeleteTunnel(TrackTunnel tunnel)
    {
        BeginChange();
        var roads = _world.RoadBridges.RoadsOver(tunnel.Along, tunnel.Along.From, tunnel.Along.To);
        _world.Track.DeleteObject(tunnel.Object);
        RegradeOver(roads);
        EndChange();
        TunnelDue(tunnel.Along);
        _tunnelPicked = null;
    }

    /// The Tunnels page's Tunnel section, with one picked: how long it is and how many tracks run through it; take it away.
    private void TunnelSection(TerrainSource source, float width)
    {
        if (_tunnelPicked is not { } p || TunnelsInView().Find(t => t.Object.Id == p.Id) is not { } tunnel)
            return;
        Section("Tunnel");
        var half = new float2((width - S(8f)) * 0.5f, 0f);
        foreach (var (type, name) in (ReadOnlySpan<(TunnelType, string)>)[(TunnelType.Bored, "Bored"), (TunnelType.Box, "Box")])
        {
            if (type != TunnelType.Bored)
                ImGui.SameLine();
            if (Segment($"{name}##tunneltype", tunnel.Object.Bore == type, half, Accent) && tunnel.Object.Bore != type)
                _tunnelPicked = SetTunnel(tunnel.Along, tunnel.Along.From, tunnel.Along.To, source.LoadedGroundAtRoute(), tunnel.Object, type) ?? _tunnelPicked;
        }

        // (A box's headwalls each turned to the nearest road's way, where there's one.)
        if (tunnel.Box)
        {
            var (from, to) = (SkewToRoad(tunnel, false), SkewToRoad(tunnel, true));
            ImGui.BeginDisabled(from is null && to is null);
            if (ImGui.Button("Line up with road##tunnel", new float2(width - S(16f), 0f)))
                TurnTunnel(tunnel, from, to);
            ImGui.EndDisabled();
        }

        var tracks = tunnel.Members.Count == 1 ? "1 track" : $"{tunnel.Members.Count} tracks";
        ImGui.TextWrapped($"{Distance(tunnel.Along.To - tunnel.Along.From)} · {tracks}");
        // (One found can't be taken away, only set otherwise.)
        ImGui.BeginDisabled(tunnel.Object.Id <= 0);
        if (ImGui.Button("Delete##tunnel", new float2(width - S(16f), 0f)))
            DeleteTunnel(tunnel);
        ImGui.EndDisabled();
    }

    /// The Tunnels page over the 3D view.
    private void DrawTunnels(ImDrawListPtr draw, TerrainSource source, float2 origin, float2 size)
    {
        var groundAt = source.LoadedGroundAtRoute();
        var stamp = HashCode.Combine(_world.Track.Version, source.GroundVersion, source.FullVersion);
        var (lit, thin, osm) = (Rgba.Hex(0xF5A524), Rgba.Hex(0xE5484D), Rgba.Hex(0x3E8EF7));
        void Line(TrackPart part, double from, double to, Rgba color, float width) => DrawPart(draw, source, part.Between(from, to), origin, size, color, width);
        foreach (var segment in _visibleSegments)
        {
            DrawPart(draw, source, segment.Part, origin, size, Accent.WithAlpha(0.6f), S(2f));
            foreach (var (from, to) in TunnelCandidates(segment, groundAt, stamp))
                if (to > from)
                    Line(segment.Part, from, to, lit, S(4f));
        }

        // (OpenStreetMap's railways in tunnels, in the tiles on screen.)
        foreach (var tile in _visibleSegments.Select(s => s.Tile).ToHashSet())
        {
            var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
            foreach (var way in RailWaysOf(tile))
                if (way.Rail is { Tunnel: true })
                    for (var k = 0; k + 3 < way.Points.Length; k += 2)
                        DrawPart(draw, source, TrackPart.Straight((x0 + way.Points[k], z0 - way.Points[k + 1]), (x0 + way.Points[k + 2], z0 - way.Points[k + 3])),
                            origin, size, osm, S(3f));
        }

        foreach (var tunnel in TunnelsInView())
        {
            var picked = _tunnelPicked?.Id == tunnel.Object.Id;
            var (from, to) = (tunnel.Along.From, tunnel.Along.To);
            if (picked && _tunnelDrag is { } drag)
                (from, to) = drag.Far ? (from, drag.At) : (drag.At, to);
            (from, to) = (Math.Min(from, to), Math.Max(from, to));
            // (Its track white from portal to portal, red where the ground over its lining's too thin.)
            var steps = Math.Max(1, (int)Math.Ceiling((to - from) / CoverStep));
            var over = tunnel.Crown + Trackbed.Lining;
            for (var k = 0; k < steps; k++)
            {
                var (s0, s1) = (from + (to - from) * k / steps, from + (to - from) * (k + 1) / steps);
                var a = tunnel.Along.Point(_world.Track, s0);
                var b = tunnel.Along.Point(_world.Track, s1);
                var color = CoverAt(tunnel.Along, (s0 + s1) * 0.5, groundAt) < over ? thin : picked ? Rgba.White : Rgba.White.WithAlpha(0.8f);
                var (ga, gb) = (Ground(source, a.At), Ground(source, b.At));
                if (Project((ga.X, a.Height, ga.Z), origin, size) is { } pa && Project((gb.X, b.Height, gb.Z), origin, size) is { } pb)
                    draw.AddLine(pa, pb, color, S(picked ? 5f : 4f));
            }

            foreach (var far in (ReadOnlySpan<bool>)[false, true])
                if (Project(PortalRing(source, tunnel, far ? to : from), origin, size) is { } ring)
                    RingDot(draw, ring, picked && (_tunnelPortal is null || _tunnelPortal == far));

            // (A picked box's headwalls along their tops, as turned (as being turned with Rotate).)
            if (!picked || !tunnel.Box)
                continue;
            var reach = HeadwallHalf(tunnel);
            foreach (var far in (ReadOnlySpan<bool>)[false, true])
            {
                var skew = _tunnelTurn is { } turn && turn.Far == far ? Math.Tan(turn.Degrees * Math.PI / 180.0) : far ? tunnel.SkewTo : tunnel.SkewFrom;
                if (Project(OnHeadwall(source, tunnel, far, skew, -reach), origin, size) is { } a &&
                    Project(OnHeadwall(source, tunnel, far, skew, reach), origin, size) is { } b)
                {
                    draw.AddLine(a, b, Rgba.White, S(3f));
                }
            }
        }

        if (_tunnelMaking is not { } making)
            return;
        var (m0, m1) = (Math.Min(making.From, making.To), Math.Max(making.From, making.To));
        for (var k = 0; k < 32; k++)
        {
            var (s0, s1) = (m0 + (m1 - m0) * k / 32.0, m0 + (m1 - m0) * (k + 1) / 32.0);
            var a = making.Run.Point(_world.Track, s0);
            var b = making.Run.Point(_world.Track, s1);
            var (ga, gb) = (Ground(source, a.At), Ground(source, b.At));
            if (Project((ga.X, a.Height, ga.Z), origin, size) is { } pa && Project((gb.X, b.Height, gb.Z), origin, size) is { } pb)
                draw.AddLine(pa, pb, Rgba.White.WithAlpha(0.8f), S(3f));
        }

        foreach (var s in (ReadOnlySpan<double>)[making.From, making.To])
        {
            var (at, _, height) = making.Run.Point(_world.Track, s);
            var g = Ground(source, at);
            if (Project((g.X, height + TrackMesh.RailTop + TrackTunnel.Clear, g.Z), origin, size) is { } ring)
                RingDot(draw, ring, true);
        }
    }
}
