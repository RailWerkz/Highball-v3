using System.Collections.Concurrent;
using System.Diagnostics;
using Highball.App;

namespace Highball.World;

/// The chain link fences (World.FenceNetwork) kept in step with the ground: each piece's posts stood on it once it's in, near enough to be
/// drawn, and again whenever it changes there; its meshes then built in the background. Only the pieces something's changed at are built
/// again.
public sealed partial class RouteWorld
{
    /// A fence held as it's laid now: its look, and each piece's posts on the flat, where they stand (once they do) and its bounds.
    private sealed class FenceHeld(FenceLook look, List<FencePiece> pieces)
    {
        public readonly FenceLook Look = look;
        public readonly List<FencePiece> Pieces = pieces;
        public readonly FencePiece?[] Stood = new FencePiece?[pieces.Count];
        public readonly (double X0, double Z0, double X1, double Z1)[] Bounds =
            [.. pieces.Select(p => p.Posts).Select(p => (p.Min(q => q.X), p.Min(q => q.Z), p.Max(q => q.X), p.Max(q => q.Z)))];
    }

    private readonly Dictionary<int, FenceHeld> _fences = [];
    private readonly HashSet<(int Id, int Part)> _fencesDue = [];
    private int _fencesVersion = -1;

    /// The pieces to be built, and those that have been.
    private readonly Queue<(int Id, int Part, FencePiece Piece)> _fencesToBuild = [];
    private readonly ConcurrentQueue<(int Id, int Part, FencePiece Piece, Tile Tile, BuiltFence Built)> _fencesBuilt = new();
    private static readonly Lazy<JobStream> FenceJobs = new(() => new JobStream("Fences", 0.1));

    /// The most of a frame standing posts on the ground takes (milliseconds).
    private const double FenceBudget = 1.0;

    /// The tiles track's changed in since the gates over it were last looked at (Track.Changed).
    private readonly HashSet<Tile> _gateTrackWatch;

    /// How far over or under the ground track is to be on a bridge or in a tunnel, and not across a fence there.
    private const double TrackApart = 3.0;

    /// The tracks a straight stretch of fence crosses, in order along it: how far along, the sine of the angle they cross at, and how high
    /// the higher of their rails is there. Those well over or under the ground there left out.
    public List<(double Along, double Sine, double RailTop)> TracksAcross((double X, double Z) a, (double X, double Z) b, TerrainSource source)
    {
        var found = new List<(double Along, double Sine, double RailTop)>();
        foreach (var (from, part) in Lengths(a, b))
            foreach (var segment in Track.SegmentsNear(part.At(0.5), part.Length * 0.5 + 1.0))
                foreach (var (at, angle) in FenceLine.Crossings(part, segment.Part))
                {
                    var t = segment.Part.ShareOf(at);
                    var top = Track.ProfileOf(segment).HeightAt(t) + Crossings.RailTop + Math.Abs(TrackCant.At(segment, t)) * FenceLine.Inch * 0.5;
                    var g = source.FromRoute(at);
                    if (Math.Abs(top - source.HeightAt(g.X, g.Z)) < TrackApart)
                        found.Add((from + part.Length * part.ShareOf(at), Math.Sin(angle * Math.PI / 180.0), top));
                }

        return [.. found.OrderBy(f => f.Along)];
    }

    /// The roads one crosses, the same: how far along, the angle's sine, and how far the road's paved from its middle.
    public List<(double Along, double Sine, double Half)> RoadsAcross((double X, double Z) a, (double X, double Z) b) =>
        [.. Lengths(a, b).SelectMany(l => Roads.SegmentsNear(l.Part.At(0.5), l.Part.Length * 0.5 + 1.0).SelectMany(s => FenceLine.Crossings(l.Part, s.Part)
            .Select(x => (l.From + l.Part.Length * l.Part.ShareOf(x.At), Math.Sin(x.Angle * Math.PI / 180.0), s.Section.Outer)))).OrderBy(f => f.Item1)];

    /// A stretch in lengths short enough for what's near each to be looked up.
    private static IEnumerable<(double From, TrackPart Part)> Lengths((double X, double Z) a, (double X, double Z) b)
    {
        var length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
        var count = Math.Max(1, (int)Math.Ceiling(length / 1000.0));
        for (var k = 0; k < count && length > 0.01; k++)
            yield return (length * k / count, TrackPart.Straight((a.X + (b.X - a.X) * k / count, a.Z + (b.Z - a.Z) * k / count),
                (a.X + (b.X - a.X) * (k + 1) / count, a.Z + (b.Z - a.Z) * (k + 1) / count)));
    }

    /// The posts of the fences near a place (the route's metres) as they're shared out along them, with each one's fence.
    public IEnumerable<(int Fence, FencePost Post)> FencePostsNear((double X, double Z) at, double reach)
    {
        foreach (var (id, held) in _fences)
            for (var part = 0; part < held.Pieces.Count; part++)
                if (Meet(held.Bounds[part], (at.X, at.Z, at.X, at.Z), reach))
                    foreach (var post in held.Pieces[part].Posts)
                        if (Math.Abs(post.X - at.X) <= reach && Math.Abs(post.Z - at.Z) <= reach)
                            yield return (id, post);
    }

    /// Once a frame.
    private void UpdateFences(TerrainSource source, WorldRenderer renderer, double east, double south, float seconds)
    {
        renderer.Fences.Swing(seconds);
        if (_fencesVersion != Fences.Version)
        {
            _fencesVersion = Fences.Version;
            foreach (var (id, held) in _fences.ToList())
                if (!Fences.Items.TryGetValue(id, out var fence))
                {
                    for (var part = 0; part < held.Pieces.Count; part++)
                        renderer.Fences.Remove(id, part);
                    _fences.Remove(id);
                }
                else if (!ReferenceEquals(fence.Look, held.Look))
                    Hold(id, fence.Look, held.Pieces.Count);
            foreach (var (id, fence) in Fences.Items)
                if (!_fences.ContainsKey(id))
                    Hold(id, fence.Look, 0);
            _fencesDue.RemoveWhere(d => !_fences.TryGetValue(d.Id, out var held) || d.Part >= held.Pieces.Count);
            source.WatchFences = _fences.Count > 0;
        }

        foreach (var (x0, z0, x1, z1) in source.TakeFenceChanges())
        {
            var (a, b) = (source.ToRoute(x0, z0), source.ToRoute(x1, z1));
            foreach (var (id, held) in _fences)
                for (var part = 0; part < held.Bounds.Length; part++)
                    if (Meet(held.Bounds[part], (a.X, a.Z, b.X, b.Z), 1.0))
                        _fencesDue.Add((id, part));
        }

        // (Track moved or graded again under a gate.)
        if (_gateTrackWatch.Count > 0)
        {
            foreach (var (id, held) in _fences)
                for (var part = 0; part < held.Pieces.Count; part++)
                    if (held.Pieces[part] is { Gate: not null, Posts: [var a, var b] } && (_gateTrackWatch.Contains(Tiles.Under((a.X, a.Z))) || _gateTrackWatch.Contains(Tiles.Under((b.X, b.Z)))))
                        _fencesDue.Add((id, part));
            _gateTrackWatch.Clear();
        }

        if (_fencesDue.Count > 0)
            StandFences(source, east, south);

        if (_fencesToBuild.Count > 0 && !FenceJobs.Value.Busy)
        {
            var jobs = new List<(Brutal.Concurrency.Jobs.IJob, int)>();
            while (jobs.Count < FenceJobs.Value.BatchSize && _fencesToBuild.TryDequeue(out var next))
            {
                var (id, part, piece) = next;
                jobs.Add((new Job("Fence", () =>
                {
                    renderer.Fences.Prepare();
                    var tile = Tiles.Under((piece.Posts[0].X, piece.Posts[0].Z));
                    _fencesBuilt.Enqueue((id, part, piece, tile, FenceLine.Build(piece, (tile.I * Tiles.Size, -tile.J * Tiles.Size))));
                }), piece.Posts.Length));
            }

            FenceJobs.Value.TryRun(jobs);
        }

        // (One stood again or taken away since it was asked for: left out.)
        while (_fencesBuilt.TryDequeue(out var built))
            if (_fences.TryGetValue(built.Id, out var held) && built.Part < held.Stood.Length && ReferenceEquals(held.Stood[built.Part], built.Piece))
                renderer.Fences.Set(built.Id, built.Part, built.Piece, built.Tile, built.Built);

        void Hold(int id, FenceLook look, int were)
        {
            var held = _fences[id] = new FenceHeld(look, FenceLine.Plan(look));
            for (var part = held.Pieces.Count; part < were; part++)
                renderer.Fences.Remove(id, part);
            for (var part = 0; part < held.Pieces.Count; part++)
                _fencesDue.Add((id, part));
        }
    }

    /// The pieces due stood on the ground, those near enough whose ground's in at its full detail (the rest as they were till it is), as many
    /// as there's time for.
    private void StandFences(TerrainSource source, double east, double south)
    {
        var started = Stopwatch.GetTimestamp();
        foreach (var due in _fencesDue.ToList())
        {
            var held = _fences[due.Id];
            var b = held.Bounds[due.Part];
            var (dx, dz) = (Math.Max(Math.Max(b.X0 - east, east - b.X1), 0.0), Math.Max(Math.Max(b.Z0 - south, south - b.Z1), 0.0));
            if (dx * dx + dz * dz > (double)FenceMeshes.DrawReach * FenceMeshes.DrawReach)
                continue;
            var (from, to) = (source.FromRoute((b.X0, b.Z0)), source.FromRoute((b.X1, b.Z1)));
            var (gx0, gz0, gx1, gz1) = ((int)Math.Floor(from.X) - 1, (int)Math.Floor(from.Z) - 1, (int)Math.Ceiling(to.X) + 1, (int)Math.Ceiling(to.Z) + 1);
            if (!source.CoarseReady(gx0, gz0, gx1, gz1) || !source.FullReady(gx0, gz0, gx1, gz1) || !source.HasGround(from.X, from.Z))
                continue;
            _fencesDue.Remove(due);
            var stood = FenceLine.Stand(held.Pieces[due.Part], (x, z) => source.FromRoute((x, z)) is var p ? source.HeightAt(p.X, p.Z) : 0.0,
                (a, b) => [.. TracksAcross((a.X, a.Z), (b.X, b.Z), source).Select(t => (t.Along, t.RailTop))]);
            if (held.Stood[due.Part] is { } was && was.Same(stood))
                continue;
            held.Stood[due.Part] = stood;
            _fencesToBuild.Enqueue((due.Id, due.Part, stood));
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > FenceBudget)
                break;
        }
    }
}
