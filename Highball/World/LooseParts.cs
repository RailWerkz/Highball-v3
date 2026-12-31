using System.Collections.Concurrent;
using Brutal.VulkanApi;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// Loose track parts (spikes, plates, joint bars lying about, or in a heap with a few rolled off it: Tools/Buildings/track_gear.py): the props
/// whose kind says Lies="Ground" (ModelKinds). Each thing in the model (a top node of its file) is laid on what's under it where it
/// is: the ground, the ballast's top or its slope, or a tie, tipped as that is; what would lie on a rail, or in the air (past a bridge's
/// side), is left out; but a prop that's one thing (a rail) always lies somewhere, on the rails too. Drawn with the track's pipeline, all of them the track's own materials (ModelFile.TrackName).
///
/// Built only round the camera (Reach), a prop at a time, and again when it, or what it lies on, has changed.
public sealed class LooseParts : IDisposable
{
    /// How near the camera one's built and drawn, and how far off it's let go (metres).
    private const double Reach = 200.0, Release = 240.0;

    /// How many are built, and how many built are looked at again for the ground's having changed, each frame.
    private const int BuildsAFrame = 2, LooksAFrame = 2;

    /// How far from a prop's middle track's looked for (metres): its own reach and a bed's.
    private const double TrackReach = 9.0;

    /// The furthest over or under where the prop was put that a part's laid (metres), and how high over the ground track is where it's taken
    /// to be on a bridge, its parts lying only on its ties.
    private const double Furthest = 2.5, OnBridge = 1.3;

    /// How long half a thing is that's laid as a beam (metres): on the two places under it that hold it up, not as the ground slopes at its middle.
    private const double Beam = 0.5;

    /// Half a rail's foot (metres), and the room by it.
    private const double RailFoot = 0.0762, RailRoom = 0.012;

    /// A thing in a model: its shape, its middle over the ground (x, z), where along it it's looked at what's under it (from its middle), and
    /// half how wide it is across that.
    private sealed record Thing(ModelFile.Shape Shape, (double X, double Z) Middle, (double X, double Z)[] Under, double Half);

    private sealed class Held
    {
        public required RouteObject Placed;
        public Mesh? Mesh;
        public int Stamp;
        public bool Built;
    }

    private readonly Dictionary<Tile, List<Held>> _tiles = [];
    private readonly ConcurrentDictionary<string, Task<Thing[]>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Held> _built = [];
    private int _next;

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The props in the tiles given, in place of those there before; those that haven't changed kept as they're built.
    public void Set(IEnumerable<RouteObject> placed, IReadOnlySet<Tile> only)
    {
        var byTile = placed.Where(o => only.Contains(o.Tile)).ToLookup(o => o.Tile);
        foreach (var tile in only)
        {
            var was = _tiles.GetValueOrDefault(tile) ?? [];
            var now = byTile[tile].Select(o => was.Find(h => h.Placed == o) ?? new Held { Placed = o }).ToList();
            foreach (var gone in was.Except(now))
                LetGo(gone);
            if (now.Count > 0)
                _tiles[tile] = now;
            else
                _tiles.Remove(tile);
        }
    }

    private void LetGo(Held held)
    {
        if (!held.Built)
            return;
        held.Mesh?.Dispose();
        (held.Mesh, held.Built) = (null, false);
        _built.Remove(held);
        Version++;
    }

    /// Once a frame: those round the camera (route metres) built, and kept as what they lie on is.
    public void Update(TerrainSource source, TrackNetwork track, double cx, double cz)
    {
        if (_tiles.Count == 0)
            return;
        static double Off(Held h, double cx, double cz) => Math.Sqrt((h.Placed.X - cx) * (h.Placed.X - cx) + (h.Placed.Z - cz) * (h.Placed.Z - cz));
        for (var k = _built.Count - 1; k >= 0; k--)
            if (Off(_built[k], cx, cz) > Release)
                LetGo(_built[k]);

        var under = Tiles.Under((cx, cz));
        var due = new List<(double Off, Held Held)>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
                if (_tiles.TryGetValue(new Tile(under.I + di, under.J + dj), out var here))
                    foreach (var held in here)
                        if (!held.Built && Off(held, cx, cz) is var off && off < Reach)
                            due.Add((off, held));
        due.Sort((a, b) => a.Off.CompareTo(b.Off));
        foreach (var (_, held) in due.Take(BuildsAFrame))
            Build(held, source, track);
        for (var k = 0; k < Math.Min(LooksAFrame, _built.Count); k++)
        {
            _next = (_next + 1) % _built.Count;
            Build(_built[_next], source, track);
        }
    }

    /// One laid as things are now, if that's any other than it was; not yet, where its model or the ground isn't in.
    private void Build(Held held, TerrainSource source, TrackNetwork track)
    {
        var o = held.Placed;
        var reading = _models.GetOrAdd(o.Whole, static whole => Task.Run(() => Read(whole)));
        if (!reading.IsCompletedSuccessfully)
            return;
        var ground = new Ground(source, track, o);
        var (sin, cos) = Math.SinCos(o.Heading * Math.PI / 180.0);
        // (Its axes as PlacedModels has them: z the way it faces, x across.)
        (double X, double Z) Turned(double x, double z) => (-cos * x + sin * z, -sin * x - cos * z);
        var laid = new (double Y, double SlopeX, double SlopeZ)?[reading.Result.Length];
        var stamp = new HashCode();
        for (var k = 0; k < laid.Length; k++)
        {
            var thing = reading.Result[k];
            var (mx, mz) = Turned(thing.Middle.X, thing.Middle.Z);
            if (!ground.Lay((o.X + mx, o.Z + mz), [.. thing.Under.Select(u => Turned(u.X, u.Z))], thing.Half, laid.Length == 1, out laid[k]))
                return;
            if (laid[k] is not var (y, sx, sz))
                stamp.Add(-1);
            else
                stamp.Add(HashCode.Combine((int)Math.Round(y * 200.0), (int)Math.Round(sx * 100.0), (int)Math.Round(sz * 100.0)));
        }

        var now = stamp.ToHashCode();
        if (held.Built && held.Stamp == now)
            return;
        var corner = (X: o.Tile.I * Tiles.Size, Z: -o.Tile.J * Tiles.Size);
        var (vertices, indices) = (new List<TrackVertex>(), new List<uint>());
        for (var k = 0; k < laid.Length; k++)
        {
            if (laid[k] is not var (y, sx, sz))
                continue;
            var (shape, middle, _, _) = reading.Result[k];
            var (mx, mz) = Turned(middle.X, middle.Z);
            var up = Normal(new float3((float)-sx, 1f, (float)-sz));
            var (turn, tip) = (new float3((float)-cos, 0f, (float)-sin), new float3((float)sin, 0f, (float)-cos));
            var across = Normal(turn - up * float3.Dot(turn, up));
            var ahead = Normal(tip - up * float3.Dot(tip, up) - across * float3.Dot(tip, across));
            var foot = new float3((float)(o.X + mx - corner.X), (float)y, (float)(o.Z + mz - corner.Z));
            var first = (uint)vertices.Count;
            for (var v = 0; v < shape.Positions.Length; v++)
            {
                var (p, n) = (shape.Positions[v] - new float3((float)middle.X, 0f, (float)middle.Z), shape.Normals[v]);
                vertices.Add(new TrackVertex(foot + across * p.X + up * p.Y + ahead * p.Z, across * n.X + up * n.Y + ahead * n.Z, shape.Uvs[v], shape.Worn![v]));
            }

            foreach (var index in shape.Indices)
                indices.Add(first + index);
        }

        held.Mesh?.Dispose();
        held.Mesh = indices.Count == 0 ? null : Mesh.Create<TrackVertex>(vertices.ToArray(), TrackVertex.Layout, indices.ToArray(), later: true, name: "loose.parts");
        if (!held.Built)
            _built.Add(held);
        (held.Built, held.Stamp) = (true, now);
        Version++;
    }

    private static float3 Normal(float3 v) => v * (1f / MathF.Max(MathF.Sqrt(float3.Dot(v, v)), 1e-6f));

    /// A prop's things, out of its models' files (in the background); none where there's no such file, or it won't read.
    private static Thing[] Read(string whole)
    {
        var things = new List<Thing>();
        foreach (var part in ModelKinds.Of(whole)?.Parts ?? [])
            try
            {
                if (PlacedFiles.Find(part.Model) is { } path)
                    things.AddRange(ModelFile.ReadParts(path).OrderBy(p => p.Key, StringComparer.Ordinal).Where(p => p.Value.Worn is not null).Select(p => ThingOf(p.Value)));
                else
                    Log.Warn($"Loose parts: there's no {part.Model}");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
            {
                Log.Warn($"Loose parts: {part.Model}: {e.Message}");
            }

        return [.. things];
    }

    /// A thing's middle, its long way over the ground, and the places along that it's looked at what's under it.
    private static Thing ThingOf(ModelFile.Shape shape)
    {
        var points = shape.Positions;
        var (mx, mz) = ((points.Min(p => (double)p.X) + points.Max(p => (double)p.X)) * 0.5, (points.Min(p => (double)p.Z) + points.Max(p => (double)p.Z)) * 0.5);
        double xx = 0.0, xz = 0.0, zz = 0.0;
        foreach (var p in points)
        {
            var (x, z) = (p.X - mx, p.Z - mz);
            (xx, xz, zz) = (xx + x * x, xz + x * z, zz + z * z);
        }

        var way = 0.5 * Math.Atan2(2.0 * xz, xx - zz);
        var (dz, dx) = Math.SinCos(way);
        var half = points.Max(p => Math.Abs((p.X - mx) * dx + (p.Z - mz) * dz));
        var wide = points.Max(p => Math.Abs((p.Z - mz) * dx - (p.X - mx) * dz));
        var count = Math.Max(1, (int)Math.Ceiling(half * 0.9 / 0.12));
        return new Thing(shape, (mx, mz), [.. Enumerable.Range(-count, 2 * count + 1).Select(k => (dx * half * 0.9 * k / count, dz * half * 0.9 * k / count))], wide);
    }

    /// What's under a prop: the ground, and the track near it.
    private readonly struct Ground
    {
        private readonly TerrainSource _source;
        private readonly double _level;
        private readonly List<(TrackSegment Segment, SegmentProfile Profile, double Start, double Spacing, double TieHalf, double TieWide)> _near = [];

        public Ground(TerrainSource source, TrackNetwork track, RouteObject o)
        {
            (_source, _level) = (source, o.Y);
            foreach (var segment in track.SegmentsNear((o.X, o.Z), TrackReach))
            {
                var profile = track.ProfileOf(segment);
                var cast = TrackMesh.Cast(segment.TiesAre, segment.Look);
                var (start, spacing, _) = TrackMesh.TiesAlong(profile, cast);
                _near.Add((segment, profile, start, spacing, TrackMesh.TieLength * 0.5, TrackMesh.TieWidth * 0.5));
            }
        }

        /// How high what's under a place is (a tie's top, the ballast or the ground), that but for its ties, and whether something as wide there
        /// (half) is clear of the rails and has anything under it, and which side of each track's rails it is; false where the ground isn't in.
        private bool At((double X, double Z) p, double half, List<int> sides, out double top, out double smooth, out bool clear, bool overRails = false)
        {
            (top, smooth, clear) = (0.0, 0.0, true);
            var (wx, wz) = _source.FromRoute(p);
            if (!_source.TryHeightAt(wx, wz, out var ground))
                return false;
            (top, smooth) = (ground, ground);
            foreach (var (segment, profile, start, spacing, tieHalf, tieWide) in _near)
            {
                var t = segment.Part.NearestShare(p);
                var (at, way) = (segment.Part.At(t), segment.Part.DirectionAt(t));
                var (ox, oz) = (p.X - at.X, p.Z - at.Z);
                // (Past its end: the next one's.)
                if (Math.Abs(ox * way.X + oz * way.Z) > 0.05)
                    continue;
                var off = oz * way.X - ox * way.Z;
                var side = Math.Abs(off);
                var sin = Math.Clamp(TrackCant.At(segment, t) * TrackCant.MetresPerInch / TrackCant.RailCentres, -1.0, 1.0);
                var level = profile.HeightAt(t) + Math.Abs(sin) * TrackCant.RailCentres * 0.5;
                sides.Add(off < -TrackMesh.RailCentre ? 0 : off < TrackMesh.RailCentre ? 1 : 2);
                if (Math.Abs(side - TrackMesh.RailCentre) < RailFoot + RailRoom + half)
                {
                    clear = false;
                    if (overRails && segment.Paved == Paving.None)
                        top = Math.Max(top, level + TrackMesh.RailTop + sin * off);
                }

                if (segment.Paved != Paving.None)
                {
                    if (side < TrackMesh.Shoulder)
                        (top, smooth) = (level + TrackMesh.RailTop, level + TrackMesh.RailTop);
                    continue;
                }

                // (Past the foot of its ballast: the ground's.)
                if (side > TrackMesh.Shoulder + 2.0 * TrackMesh.Crib)
                    continue;
                var bed = level + (side <= TrackMesh.Shoulder ? TrackMesh.Crib + sin * off : TrackMesh.Crib + sin * Math.Sign(off) * TrackMesh.Shoulder - (side - TrackMesh.Shoulder) * 0.5);
                var along = (profile.S0 + (profile.S1 - profile.S0) * t - start) / spacing;
                var onTie = side < tieHalf && Math.Abs(along - Math.Floor(along) - 0.5) * spacing < tieWide;
                if (side <= TrackMesh.Shoulder && level - ground > OnBridge && !onTie)
                    clear = false;
                if (bed > smooth)
                    smooth = bed;
                top = Math.Max(top, onTie ? level + TrackMesh.BallastUnder + TrackMesh.TieDepth + sin * off : bed);
            }

            return true;
        }

        /// A thing laid where its middle is: how high that is, and how what's under it slopes (metres up a metre, east and south); none where it can't
        /// lie. under: the places along it from its middle, half: how wide it is across; always: whatever's
        /// under it, rails too. False where the ground isn't in yet.
        public bool Lay((double X, double Z) middle, (double X, double Z)[] under, double half, bool always, out (double Y, double SlopeX, double SlopeZ)? laid)
        {
            laid = null;
            const double Beside = 0.15;
            var sides = new List<int>();
            List<int>? first = null;
            Span<double> round = stackalloc double[4];
            for (var k = 0; k < 4; k++)
                if (!At((middle.X + (k == 0 ? Beside : k == 1 ? -Beside : 0.0), middle.Z + (k == 2 ? Beside : k == 3 ? -Beside : 0.0)), 0.0, sides, out _, out round[k], out _))
                    return false;
            var (sx, sz) = (Math.Clamp((round[0] - round[1]) / (2.0 * Beside), -1.0, 1.0), Math.Clamp((round[2] - round[3]) / (2.0 * Beside), -1.0, 1.0));
            var (y, lies) = (double.MinValue, true);
            var beam = Math.Sqrt(under[^1].X * under[^1].X + under[^1].Z * under[^1].Z) > Beam ? new double[under.Length] : null;
            for (var k = 0; k < under.Length; k++)
            {
                var u = under[k];
                sides.Clear();
                if (!At((middle.X + u.X, middle.Z + u.Z), half, sides, out var top, out _, out var clear, always))
                    return false;
                // (Over a rail between one place along it and the next, the same.)
                first ??= [.. sides];
                lies &= clear && (sides.Count != first.Count || sides.SequenceEqual(first));
                y = Math.Max(y, top - sx * u.X - sz * u.Z);
                if (beam is not null)
                    beam[k] = top;
            }

            if (beam is not null)
                (y, sx, sz) = OnTwo(under, beam, sx, sz);
            if (always || lies && Math.Abs(y - _level) < Furthest)
                laid = (y, sx, sz);
            return true;
        }
    }

    /// A beam on what's under it (how high at each place along it, evenly either side of its middle): held up by the one place each side of its middle
    /// that has it highest there, or, on a hump at its middle, tipped halfway between what it could be. Across it, as the ground slopes (sx, sz).
    private static (double Y, double SlopeX, double SlopeZ) OnTwo((double X, double Z)[] along, double[] heights, double sx, double sz)
    {
        var middle = along.Length / 2;
        var end = along[^1];
        var length = Math.Sqrt(end.X * end.X + end.Z * end.Z);
        var (wx, wz, step) = (end.X / length, end.Z / length, length / middle);
        var (y, rise) = (double.MinValue, 0.0);
        for (var a = 0; a < middle; a++)
            for (var b = middle + 1; b < along.Length; b++)
                if ((heights[b] - heights[a]) / ((b - a) * step) is var r && heights[a] + r * (middle - a) * step is var at && at > y)
                    (y, rise) = (at, r);
        if (heights[middle] >= y)
        {
            var (least, most) = (double.MinValue, double.MaxValue);
            for (var k = 1; k <= middle; k++)
                (least, most) = (Math.Max(least, (heights[middle + k] - heights[middle]) / (k * step)), Math.Min(most, (heights[middle] - heights[middle - k]) / (k * step)));
            (y, rise) = (heights[middle], (least + most) * 0.5);
        }

        var across = -sx * wz + sz * wx;
        return (y, rise * wx - across * wz, rise * wz + across * wx);
    }

    private static float3 OffsetOf(Held held, Tile origin, double cx, double cy, double cz) =>
        new((float)((held.Placed.Tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(held.Placed.Tile.J - origin.J) * Tiles.Size - cz));

    /// How far from a prop's place any of it is (metres).
    private const float Radius = 6.5f;

    /// Draws them (with the track's pipeline and its materials bound), or into the sun's shadows; push each one's tile's offset.
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees, Action<float3> push)
    {
        foreach (var held in _built)
        {
            if (held.Mesh is not { } mesh)
                continue;
            var offset = OffsetOf(held, origin, cx, cy, cz);
            var (o, tile) = (held.Placed, held.Placed.Tile);
            if (!sees(offset + new float3((float)(o.X - tile.I * Tiles.Size), (float)o.Y, (float)(o.Z + tile.J * Tiles.Size)), Radius))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var held in _built)
            held.Mesh?.Dispose();
        _built.Clear();
        _tiles.Clear();
    }
}
