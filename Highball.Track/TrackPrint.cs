namespace Highball.Track;

/// The finished track summed up, to compare two builds place by place and to carry what a local rebuild changed (LocalTrack): every
/// line by name, its points (plan and height) each with a hash of everything built from the line there, and every other thing built as
/// its canonical text (TrackCanon.Things). Two builds agree at a point exactly when its hashes do.
public sealed class TrackPrint
{
    public sealed class Line
    {
        public required long Name { get; init; }
        public required double[] X { get; init; }
        public required double[] Z { get; init; }
        public required float[] Y { get; init; }
        /// Of every value of the line at the point, its segment on, what's anchored there, and the line's own measures.
        public required ulong[] Hash { get; init; }
        /// Half its top's width (the ballast, or the road), for drawing it picked.
        public required float Half { get; init; }
        public required (long Node, int Point)[] Nodes { get; init; }

        public int Count => X.Length;
    }

    public Dictionary<long, Line> Lines { get; } = [];

    /// By text.
    public Dictionary<string, TrackCanon.Thing> Things { get; } = new(StringComparer.Ordinal);

    public static TrackPrint Of(NetworkLines lines)
    {
        var print = new TrackPrint();
        var made = new Line[lines.Lines.Count];
        Parallel.For(0, made.Length, i => made[i] = LineOf(lines.Lines[i]));
        foreach (var line in made)
            print.Lines[line.Name] = line;
        foreach (var thing in TrackCanon.Things(lines))
            print.Things.TryAdd(thing.Text, thing);
        return print;
    }

    private static Line LineOf(NetworkLine line)
    {
        var n = line.Count;
        var own = new StableHash();
        own.Add(line.Rail ? 1L : 0L);
        own.Add(line.Class);
        own.Add(n);
        own.Add(line.Key);
        own.Add(line.Chain);
        own.Add(line.Tracks);
        own.Add(line.Gauge);
        own.Add((line.Disused ? 1L : 0) | (line.Embedded ? 2L : 0) | (line.Exact ? 4L : 0) | (line.Mark ? 8L : 0) | (line.Oneway ? 16L : 0) | (line.Unpaved ? 32L : 0));
        own.Add(line.Width);
        own.Add(line.Lanes);
        own.Add(line.Formation);
        own.Add((long)line.Bed);
        own.Add(line.BedHeight);

        var hashes = new StableHash[n];
        for (var p = 0; p < n; p++)
        {
            ref var h = ref hashes[p];
            h = own;
            h.Add(line.X[p]);
            h.Add(line.Z[p]);
            h.Add(line.Y[p]);
            h.Add(line.Ground[p]);
            h.Add(line.S[p]);
            h.Add(line.SinkOf(p));
            if (p < line.Shift.Length)
                h.Add(line.Shift[p]);
            if (p < line.Junction.Length)
                h.Add(line.Junction[p]);
            if (p < line.Structures.Length)
                h.Add((long)line.Structures[p]);
            if (p < line.Layers.Length)
                h.Add(line.Layers[p]);
            if (p < line.MappedX.Length)
            {
                h.Add(line.MappedX[p]);
                h.Add(line.MappedZ[p]);
            }

            if (line.Alignment is { } alignment && p < alignment.U.Length)
                h.Add(alignment.U[p]);
        }

        // What's anchored along the line goes to the point it starts at (or the first point at or past it).
        int PointAt(double s)
        {
            var at = Array.BinarySearch(line.S, (float)s);
            return Math.Clamp(at >= 0 ? at : ~at, 0, n - 1);
        }

        foreach (var (node, point) in line.Nodes)
            hashes[Math.Clamp(point, 0, n - 1)].Add(node);
        foreach (var z in line.TurnoutZones)
        {
            ref var h = ref hashes[PointAt(Math.Min(Math.Min(z.Rails.From, z.Timbers.From), z.Ballast.From))];
            h.Add(z.Turnout.Node);
            h.Add(z.Normal ? 1L : 0L);
            h.Add(z.Rails.From);
            h.Add(z.Rails.To);
            h.Add(z.Timbers.From);
            h.Add(z.Timbers.To);
            h.Add(z.RailSide);
            h.Add(z.Ballast.From);
            h.Add(z.Ballast.To);
        }

        foreach (var (from, to, side) in line.RailCuts)
        {
            ref var h = ref hashes[PointAt(from)];
            h.Add(from);
            h.Add(to);
            h.Add(side);
        }

        foreach (var (from, to) in line.TieCuts.Concat(line.BedDrops))
        {
            ref var h = ref hashes[PointAt(from)];
            h.Add(from);
            h.Add(to);
        }

        if (line.Alignment is { Pieces.Count: > 0 } shape && shape.U.Length == n)
        {
            var u = 0.0;
            var p = 0;
            foreach (var piece in shape.Pieces)
            {
                while (p + 1 < n && shape.U[p + 1] <= u)
                    p++;
                ref var h = ref hashes[p];
                h.Add(piece.X);
                h.Add(piece.Z);
                h.Add(piece.Heading);
                h.Add(piece.Length);
                h.Add(piece.Curvature);
                h.Add(piece.Fitted ? 1L : 0L);
                u += piece.Length;
            }
        }

        return new Line
        {
            Name = line.Name, X = (double[])line.X.Clone(), Z = (double[])line.Z.Clone(), Y = (float[])line.Y.Clone(),
            Hash = [.. hashes.Select(h => h.Value)], Half = line.Rail ? line.BallastHalfTop : Math.Max(line.Width * 0.5f, 2f), Nodes = [.. line.Nodes],
        };
    }

    /// The lines each way became: those through two or more of its nodes (or both, for a way of two), so the lines it only touches at a
    /// junction aren't counted.
    public Dictionary<long, long[]> WayLines(IEnumerable<Way> ways)
    {
        var byNode = new Dictionary<long, List<long>>();
        foreach (var line in Lines.Values)
            foreach (var (node, _) in line.Nodes)
                (byNode.TryGetValue(node, out var list) ? list : byNode[node] = []).Add(line.Name);

        var map = new Dictionary<long, long[]>();
        foreach (var way in ways)
        {
            var counts = new Dictionary<long, int>();
            foreach (var node in way.Nodes.Distinct())
                if (byNode.TryGetValue(node, out var on))
                    foreach (var line in on)
                        counts[line] = counts.GetValueOrDefault(line) + 1;
            var found = counts.Where(c => c.Value >= Math.Min(2, way.Nodes.Length)).Select(c => c.Key).Order().ToArray();
            if (found.Length > 0)
                map[way.Id] = found;
        }

        return map;
    }

    // --- Kept: a line a record, the things one record. ---

    public static byte[] Write(Line line)
    {
        using var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes))
        {
            w.Write(line.Name);
            w.Write(line.Half);
            w.Write(line.Count);
            for (var i = 0; i < line.Count; i++)
            {
                w.Write(line.X[i]);
                w.Write(line.Z[i]);
                w.Write(line.Y[i]);
                w.Write(line.Hash[i]);
            }

            w.Write(line.Nodes.Length);
            foreach (var (node, point) in line.Nodes)
            {
                w.Write(node);
                w.Write(point);
            }
        }

        return bytes.ToArray();
    }

    public static Line ReadLine(byte[] raw)
    {
        using var r = new BinaryReader(new MemoryStream(raw));
        var name = r.ReadInt64();
        var half = r.ReadSingle();
        var n = r.ReadInt32();
        var (x, z, y, hash) = (new double[n], new double[n], new float[n], new ulong[n]);
        for (var i = 0; i < n; i++)
            (x[i], z[i], y[i], hash[i]) = (r.ReadDouble(), r.ReadDouble(), r.ReadSingle(), r.ReadUInt64());
        var nodes = new (long, int)[r.ReadInt32()];
        for (var i = 0; i < nodes.Length; i++)
            nodes[i] = (r.ReadInt64(), r.ReadInt32());
        return new Line { Name = name, Half = half, X = x, Z = z, Y = y, Hash = hash, Nodes = nodes };
    }

    public byte[] WriteThings()
    {
        using var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes))
        {
            w.Write(Things.Count);
            foreach (var t in Things.Values)
            {
                w.Write(t.Text);
                w.Write(t.X0);
                w.Write(t.Z0);
                w.Write(t.X1);
                w.Write(t.Z1);
            }
        }

        return bytes.ToArray();
    }

    public void ReadThings(byte[] raw)
    {
        using var r = new BinaryReader(new MemoryStream(raw));
        for (var n = r.ReadInt32(); n > 0; n--)
        {
            var thing = new TrackCanon.Thing(r.ReadString(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble(), r.ReadDouble());
            Things[thing.Text] = thing;
        }
    }
}
