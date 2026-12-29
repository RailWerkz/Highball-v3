namespace Highball.World;

/// A post of a chain link fence: where it stands (the route's metres, Y the ground there), how far along the fence, its radius
/// (thicker than the line's at an end, a corner or a gate), whether it's one of those thick ones, and whether it's drawn with another piece of the fence (the one two pieces share).
public readonly record struct FencePost(double X, double Y, double Z, double Along, double Radius, bool Shared, bool Thick = false);

/// A piece of a fence: its posts; or a gate and its two, with (once it's stood) the height its leaves' feet are at, and that of what's under
/// where they meet. How high it is (feet), its barbed wire and its colour; and where the fence runs on past its ends, the next post there.
public sealed record FencePiece(FencePost[] Posts, FenceGate? Gate = null, double Foot = 0.0, double Sill = 0.0)
{
    public int Feet { get; init; } = 6;
    public bool Barbed { get; init; }
    public FenceColor Color { get; init; }
    public (double X, double Z)? Before { get; init; }
    public (double X, double Z)? After { get; init; }

    public bool Same(FencePiece other) => Gate == other.Gate && Foot == other.Foot && Sill == other.Sill && Feet == other.Feet && Barbed == other.Barbed &&
        Color == other.Color && Before == other.Before && After == other.After && Posts.AsSpan().SequenceEqual(other.Posts);
}

/// The sizes that go with how high a fence is (feet: Heights): CLFMI's CLFS 2445, its line posts and, a size thicker, its end and corner posts;
/// and what follows from those. (4 ft: as 6.)
public readonly record struct FenceSize(int Feet)
{
    public static readonly int[] Heights = [4, 6, 8, 10];

    private static readonly double[] Line = [1.9, 2.375, 2.875], Thicker = [2.375, 2.875, 3.5];

    /// Which of the three sizes of post it has.
    public int Step => Feet <= 6 ? 0 : Feet <= 8 ? 1 : 2;

    public double PostRadius => Line[Step] * FenceLine.Inch * 0.5;
    public double ThickRadius => Thicker[Step] * FenceLine.Inch * 0.5;

    /// The mesh's height, to a whole half diamond, so its top and bottom run through their corners; how far off the posts' middles it hangs.
    public double MeshHeight => Math.Round(Feet * FenceLine.Foot / (FenceLine.Diamond * 0.5)) * FenceLine.Diamond * 0.5;
    public double MeshOff => OffOf(Step);
    public static double OffOf(int step) => Line[step] * FenceLine.Inch * 0.5 + FenceLine.WireRadius;

    /// The top rail's middle over the ground (its top level with the mesh's), the brace rail's, and a thick post's top.
    public double RailHeight => FenceLine.Gap + MeshHeight - FenceLine.RailRadius;
    public double BraceHeight => FenceLine.Gap + MeshHeight * 0.5;
    public double ThickTop => FenceLine.Gap + MeshHeight + FenceLine.PostOver;
}

/// Where a chain link fence's posts stand and what's built on them, a piece of it at a time (PieceMost long or less, two pieces sharing
/// the post where they meet), so a change to the ground builds only what's near it again.
public static class FenceLine
{
    /// Where a straight stretch of fence crosses a track or a road, and the angle between them there (degrees, 90 at most): JunctionGeometry's,
    /// and over a spiral, which that hasn't: walked along, a crossing where it goes from one side of the fence to the other.
    public static List<((double X, double Z) At, double Angle)> Crossings(TrackPart fence, TrackPart part)
    {
        if (!part.Spiral)
            return JunctionGeometry.Crossings(fence, part);
        var found = new List<((double X, double Z), double)>();
        var (way, length) = (fence.DirectionAt(0.0), fence.Length);
        double Side(double t) => part.At(t) is var p ? (p.X - fence.From.X) * way.Z - (p.Z - fence.From.Z) * way.X : 0.0;
        var steps = Math.Max(1, (int)Math.Ceiling(part.Length / 5.0));
        var before = Side(0.0);
        for (var k = 1; k <= steps; k++)
        {
            var side = Side(k / (double)steps);
            if (before < 0.0 != side < 0.0)
            {
                var (lo, hi) = ((k - 1) / (double)steps, k / (double)steps);
                for (var n = 0; n < 30; n++)
                    if (Side((lo + hi) * 0.5) < 0.0 == before < 0.0)
                        lo = (lo + hi) * 0.5;
                    else
                        hi = (lo + hi) * 0.5;
                var (at, going) = (part.At(hi), part.DirectionAt(hi));
                var along = (at.X - fence.From.X) * way.X + (at.Z - fence.From.Z) * way.Z;
                var angle = Math.Acos(Math.Clamp(Math.Abs(going.X * way.X + going.Z * way.Z), 0.0, 1.0)) * 180.0 / Math.PI;
                if (along > 0.01 && along < length - 0.01 && angle > 0.5)
                    found.Add((at, angle));
            }

            before = side;
        }

        return found;
    }

    public const double Inch = 0.0254, Foot = 0.3048;

    /// The shortest a fence is laid, the furthest its posts stand apart, and the longest a piece of it is.
    public const double Shortest = 1.0, SpanMost = 10.0 * Foot, PieceMost = 1000.0 * Foot;

    /// The least the fence turns at a point for a thick post (the cosine of 15 degrees).
    private const double Bend = 0.9659258;

    /// The mesh: from corner to corner of one of its diamonds (2 in between its wires: fence.frag's Diamond, kept the same), its wire's radius, and
    /// how high off the ground it starts.
    public const double Diamond = 2.0 * Inch * 1.41421356237, WireRadius = 0.148 * Inch * 0.5, Gap = 2.0 * Inch;

    /// The radius of its top and brace rails; how far a post goes into the ground, and an end or corner post over the mesh.
    public const double RailRadius = 1.66 * Inch * 0.5;
    internal const double Buried = 0.3, PostOver = 2.0 * Inch;

    /// The barbed wire: how far out from the posts' middles, and up from the top rail's, each strand is (the last a foot, on arms at 45
    /// degrees: RR-F-191/4); how far apart its barbs are (fence.frag's Barbs, kept the same) and how far out they reach.
    internal static readonly double[] Strands = [4.0 * Inch, 8.0 * Inch, 12.0 * Inch];
    internal const double Barbs = 5.0 * Inch, BarbReach = 0.014;

    /// How high a fence is braced beside its thick posts from (feet).
    private const int BracedFrom = 6;

    /// The 3/8 in truss rod from under a brace rail's far end down to the thick post's foot; the 7 gauge wire along the mesh's foot, 4 in up it.
    internal const double RodRadius = 3.0 / 8.0 * Inch * 0.5;
    private const double RodFoot = 0.15, RodUnder = 0.05, FootWireRadius = 0.177 * Inch * 0.5, FootWireUp = 4.0 * Inch;

    /// How far apart the mesh's ties are on posts and on rails, and the bands on its end bars.
    internal const double PostTies = 12.0 * Inch, RailTies = 18.0 * Inch;

    /// How far the ground may be from straight between two posts before one goes in between, how near one another they may then stand, and
    /// how often it's looked at.
    private const double Uneven = 6.0 * Inch, SpanLeast = 0.6, Look = 0.5;

    /// A fence's posts in its pieces, on the flat: each stretch between its points shared out evenly; each gate a piece of its own, which its
    /// two posts are drawn with.
    public static List<FencePiece> Plan(FenceLook look)
    {
        var p = look.Points;
        var size = new FenceSize(look.Height);
        var round = p.Length > 3 && p[0] == p[^1];
        (double X, double Z) Way(int k)
        {
            var (dx, dz) = (p[k + 1].X - p[k].X, p[k + 1].Z - p[k].Z);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
            return (dx / length, dz / length);
        }

        bool Turns(int before, int after) => Way(before) is var a && Way(after) is var b && a.X * b.X + a.Z * b.Z < Bend;
        // (How thick each point's post is: a gate's as its leaves need.)
        var gated = new double[p.Length];
        foreach (var gate in look.Gates)
        {
            var (dx, dz) = (p[gate.Stretch + 1].X - p[gate.Stretch].X, p[gate.Stretch + 1].Z - p[gate.Stretch].Z);
            var post = GateLine.Sized(Math.Sqrt(dx * dx + dz * dz), gate.Leaves, look.Height).Post;
            foreach (var k in new[] { gate.Stretch, gate.Stretch + 1 })
                gated[k] = Math.Max(gated[k], post);
        }

        if (round)
            gated[0] = gated[^1] = Math.Max(gated[0], gated[^1]);
        (double Radius, bool Thick) Post(int point, bool thick) => (Math.Max(gated[point], thick ? size.ThickRadius : size.PostRadius), thick || gated[point] > 0.0);

        var (posts, gates) = (new List<FencePost>(), new Dictionary<int, FenceGate>());
        var along = 0.0;
        for (var k = 0; k + 1 < p.Length; k++)
        {
            var (dx, dz) = (p[k + 1].X - p[k].X, p[k + 1].Z - p[k].Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            var spans = Math.Max(1, (int)Math.Ceiling(length / SpanMost - 1e-6));
            if (look.GateAt(k) is { } gate)
                (gates[posts.Count], spans) = (gate, 1);
            var (radius, thick) = Post(k, k == 0 ? !round || Turns(p.Length - 2, 0) : Turns(k - 1, k));
            for (var n = 0; n < spans; n++)
                posts.Add(new FencePost(p[k].X + dx * n / spans, 0.0, p[k].Z + dz * n / spans, along + length * n / spans, n > 0 ? size.PostRadius : radius, false, n == 0 && thick));
            along += length;
        }

        var end = Post(p.Length - 1, !round || Turns(p.Length - 2, 0));
        posts.Add(new FencePost(p[^1].X, 0.0, p[^1].Z, along, end.Radius, round, end.Thick));

        var pieces = new List<FencePiece>();
        for (var first = 0; first < posts.Count - 1;)
        {
            var last = first + 1;
            var gate = gates.GetValueOrDefault(first);
            while (gate is null && last + 1 < posts.Count && !gates.ContainsKey(last) && posts[last + 1].Along - posts[first].Along <= PieceMost)
                last++;
            var piece = posts.GetRange(first, last - first + 1).ToArray();
            // (Two gates' one post is the first's; a gate's otherwise its own, and a post between two pieces the first's.)
            var before = first > 0 ? gates.ContainsKey(first - 1) : round && gates.ContainsKey(posts.Count - 2);
            piece[0] = piece[0] with { Shared = gate is not null ? before : before || first > 0 };
            piece[^1] = piece[^1] with { Shared = gate is not null ? false : piece[^1].Shared || gates.ContainsKey(last) };
            // (Where it runs on past an end of the piece, and not into a gate: the next post.)
            (double X, double Z)? before_ = null, after = null;
            if (gate is null && !before && (first > 0 || round))
                before_ = posts[first > 0 ? first - 1 : posts.Count - 2] is var b ? (b.X, b.Z) : null;
            if (gate is null && !gates.ContainsKey(last < posts.Count - 1 ? last : round ? 0 : -1) && (last < posts.Count - 1 || round))
                after = posts[last < posts.Count - 1 ? last + 1 : 1] is var a ? (a.X, a.Z) : null;
            pieces.Add(new FencePiece(piece, gate) { Feet = look.Height, Barbed = look.Barbed, Color = look.Color, Before = before_, After = after });
            first = last;
        }

        return pieces;
    }

    /// A piece's posts stood on the ground (its height at the route's metres), with more between two where it's too uneven for one stretch; a
    /// gate's leaves level, clear of the ground and of the rails under it (each how far along from its first post, and its top's height).
    public static FencePiece Stand(FencePiece flat, Func<double, double, double> ground, Func<FencePost, FencePost, List<(double Along, double Top)>>? rails = null)
    {
        var piece = flat.Posts;
        if (flat.Gate is not null)
        {
            var (a, b) = (piece[0] with { Y = ground(piece[0].X, piece[0].Z) }, piece[1] with { Y = ground(piece[1].X, piece[1].Z) });
            var length = b.Along - a.Along;
            var steps = Math.Max(2, (int)Math.Ceiling(length / Look));
            var (highest, middle) = (Math.Max(a.Y, b.Y), ground((a.X + b.X) * 0.5, (a.Z + b.Z) * 0.5));
            for (var n = 1; n < steps; n++)
                highest = Math.Max(highest, ground(a.X + (b.X - a.X) * n / steps, a.Z + (b.Z - a.Z) * n / steps));
            foreach (var (along, top) in rails?.Invoke(a, b) ?? [])
            {
                highest = Math.Max(highest, top);
                // (Where they meet between a track's rails, or beside one: its ties' tops.)
                if (Math.Abs(along - length * 0.5) < 1.3)
                    middle = Math.Max(middle, top - 0.19);
            }

            return flat with { Posts = [a, b], Foot = highest + GateLine.Under, Sill = middle };
        }

        var stood = new List<FencePost> { piece[0] with { Y = ground(piece[0].X, piece[0].Z) } };
        for (var k = 1; k < piece.Length; k++)
        {
            var next = piece[k] with { Y = ground(piece[k].X, piece[k].Z) };
            Between(stood[^1], next, 0);
            stood.Add(next);
        }

        return flat with { Posts = [.. stood] };

        void Between(FencePost a, FencePost b, int depth)
        {
            var length = b.Along - a.Along;
            if (depth == 3 || length < SpanLeast * 2.0)
                return;
            var (most, at) = (Uneven, -1.0);
            var steps = Math.Max(2, (int)Math.Ceiling(length / Look));
            for (var n = 1; n < steps; n++)
            {
                var t = (double)n / steps;
                var off = Math.Abs(ground(a.X + (b.X - a.X) * t, a.Z + (b.Z - a.Z) * t) - (a.Y + (b.Y - a.Y) * t));
                if (off > most)
                    (most, at) = (off, t);
            }

            if (at < 0.0)
                return;
            at = Math.Clamp(at, SpanLeast / length, 1.0 - SpanLeast / length);
            var (x, z) = (a.X + (b.X - a.X) * at, a.Z + (b.Z - a.Z) * at);
            var post = new FencePost(x, ground(x, z), z, a.Along + length * at, new FenceSize(flat.Feet).PostRadius, false);
            Between(a, post, depth + 1);
            stood.Add(post);
            Between(post, b, depth + 1);
        }
    }

    /// A piece built, in its tile's metres (from the corner given): its pipes round, for near by and for its shadows; its pipes as
    /// ribbons with its mesh, a sheet hung on the left of its posts, and its barbed wire (fence.vert, fence.frag); its fittings (FenceFittings);
    /// and a gate's leaves.
    public static BuiltFence Build(FencePiece piece, (double X, double Z) corner)
    {
        var posts = piece.Posts;
        var size = new FenceSize(piece.Feet);
        var (railHeight, braceHeight, meshHeight, meshOff) = (size.RailHeight, size.BraceHeight, size.MeshHeight, size.MeshOff);
        // (With barbed wire, a thick post's top is just over the rail's, for its arm to stand as high as the rest.)
        var thickTop = piece.Barbed ? railHeight + RailRadius + 0.01 : size.ThickTop;
        var (round, thin, fittings) = (new FenceParts(corner), new FenceParts(corner), new FenceCopies(corner));
        if (piece.Gate is not null)
        {
            var leaves = GateLine.Build(piece, round, thin, fittings);
            return new BuiltFence(round.Vertices(), round.Indices(), thin.Vertices(), thin.Indices(), fittings.All(), leaves);
        }

        for (var k = 0; k < posts.Length; k++)
        {
            var post = posts[k];
            if (!post.Shared)
            {
                var foot = new double3(post.X, post.Y - Buried, post.Z);
                var top = new double3(post.X, post.Y + (post.Thick ? thickTop : railHeight), post.Z);
                Pipe(foot, top, post.Radius, true);
                Fit(k);
            }

            if (k + 1 < posts.Length)
                Pipe(new double3(post.X, post.Y + railHeight, post.Z), new double3(posts[k + 1].X, posts[k + 1].Y + railHeight, posts[k + 1].Z), RailRadius, false);
        }

        for (var k = 0; k + 1 < posts.Length; k++)
            Stretch(posts[k], posts[k + 1]);

        // (Its texture from a whole number of diamonds before the piece, so its wires run on from the last piece's.)
        var from = Math.Floor(posts[0].Along / Diamond) * Diamond;
        for (var k = 0; k + 1 < posts.Length; k++)
        {
            var (a, b) = (posts[k], posts[k + 1]);
            var left = Left(a, b);
            var (oa, ob) = (Out(k, meshOff), Out(k + 1, meshOff));
            // (At a thick post it ends on its bar, a little way along.)
            var way = Way(a, b);
            var (ia, ib) = (a.Thick ? FenceFittings.BarAlong(a.Radius) : 0.0, b.Thick ? FenceFittings.BarAlong(b.Radius) : 0.0);
            if (a.Thick)
                oa = (left.X * meshOff, left.Z * meshOff);
            if (b.Thick)
                ob = (left.X * meshOff, left.Z * meshOff);
            thin.Sheet(new double3(a.X + oa.X + way.X * ia, a.Y + Gap + way.Y * ia, a.Z + oa.Z + way.Z * ia),
                new double3(b.X + ob.X - way.X * ib, b.Y + Gap - way.Y * ib, b.Z + ob.Z - way.Z * ib), meshHeight,
                new double3(left.X, 0.0, left.Z), a.Along + ia - from, b.Along - ib - from);
        }

        // (The barbed wire, from arm to arm: one on every post but where the piece before has it, turned to lean out between the stretches either side.)
        if (piece.Barbed)
        {
            var started = Math.Floor(posts[0].Along / Barbs) * Barbs;
            for (var k = 0; k < posts.Length; k++)
            {
                if (k > 0 || piece.Before is null)
                {
                    var (ox, oz) = Out(k, 1.0);
                    var far = Math.Sqrt(ox * ox + oz * oz);
                    fittings.Add(FenceFitting.BarbArm, RailRadius, Up(posts[k], railHeight), new double3(-oz / far, 0.0, ox / far), far);
                }

                if (k + 1 < posts.Length)
                    foreach (var strand in Strands)
                        thin.Barbed(Up(posts[k], railHeight + strand) + Beside(k, strand), Up(posts[k + 1], railHeight + strand) + Beside(k + 1, strand), posts[k].Along - started, posts[k + 1].Along - started);
            }
        }

        return new BuiltFence(round.Vertices(), round.Indices(), thin.Vertices(), thin.Indices(), fittings.All(), []);

        double3 Beside(int k, double off) => Out(k, off) is var o ? new double3(o.X, 0.0, o.Z) : default;

        // (How far out from a post what hangs so far off both its stretches is.)
        (double X, double Z) Out(int k, double off)
        {
            var (before, after) = (k > 0 ? Left(posts[k - 1], posts[k]) : piece.Before is var (bx, bz) ? Left(new FencePost(bx, 0, bz, 0, 0, false), posts[k]) : default,
                k + 1 < posts.Length ? Left(posts[k], posts[k + 1]) : piece.After is var (ax, az) ? Left(posts[k], new FencePost(ax, 0, az, 0, 0, false)) : default);
            if (before == default)
                before = after;
            if (after == default)
                after = before;
            var (x, z) = (before.X + after.X, before.Z + after.Z);
            var share = off / Math.Max((x * x + z * z) * 0.5, 0.5);
            return (x * share, z * share);
        }

        void Pipe(double3 a, double3 b, double radius, bool capped)
        {
            round.Round(a, b, radius, capped);
            thin.Ribbon(a, b, radius);
        }

        // (A post's own fittings: its cap; and a line post's ties.)
        void Fit(int k)
        {
            var post = posts[k];
            var before = k > 0 ? Way(posts[k - 1], post) : Way(post, posts[k + 1]);
            var after = k + 1 < posts.Length ? Way(post, posts[k + 1]) : before;
            var way = before + after;
            var level = new double3(way.X, 0.0, way.Z);
            if (post.Thick)
            {
                fittings.Add(FenceFitting.EndCap, post.Radius, Up(post, thickTop), level, 1.0);
                return;
            }

            fittings.Add(FenceFitting.LineCap, post.Radius, Up(post, railHeight), level, 1.0);
            fittings.Add(FenceFitting.Sleeve, post.Radius, Up(post, railHeight), way, 1.0);
            for (var up = PostTies * 0.5; up < meshHeight - PostTies * 0.5; up += PostTies)
                fittings.Add(FenceFitting.PostTie, post.Radius, Up(post, Gap + up), level, 1.0, step: size.Step);
        }

        // (Between two posts: the wire along the mesh's foot, the brace beside a thick post, how each end's held, and the rails' ties.)
        void Stretch(FencePost a, FencePost b)
        {
            var (way, left) = (Way(a, b), Left(a, b));
            var behind = meshOff - WireRadius - FootWireRadius;
            var over = new double3(left.X * behind, 0.0, left.Z * behind);
            Pipe(Up(a, Gap + FootWireUp) + over, Up(b, Gap + FootWireUp) + over, FootWireRadius, false);
            var braced = (a.Thick || b.Thick) && piece.Feet >= BracedFrom;
            if (braced)
            {
                Pipe(Up(a, braceHeight), Up(b, braceHeight), RailRadius, false);
                var (foot, head) = a.Thick ? (a, b) : (b, a);
                Pipe(Up(foot, RodFoot), Up(head, braceHeight - RodUnder), RodRadius, false);
            }

            End(a, way, 1.0);
            End(b, way * -1.0, -1.0);
            var length = b.Along - a.Along;
            var ties = Math.Max(1, (int)Math.Round(length / RailTies));
            for (var n = 0; n < ties; n++)
                foreach (var height in braced ? new[] { railHeight, braceHeight } : [railHeight])
                    fittings.Add(FenceFitting.RailTie, RailRadius, Up(a, height) + (Up(b, height) - Up(a, height)) * ((n + 0.5) / ties), way, 1.0, step: size.Step);

            // (The two ends that meet at a corner have their bands one above the other.)
            void End(FencePost post, double3 out_, double side)
            {
                var (level, apart) = (new double3(out_.X, 0.0, out_.Z), side * 0.014);
                if (braced)
                {
                    fittings.Add(FenceFitting.EndCup, post.Radius, Up(post, braceHeight), out_, side);
                    fittings.Add(FenceFitting.EndBand, post.Radius, Up(post, braceHeight + apart), level, side);
                }

                if (!post.Thick)
                    return;
                fittings.Add(FenceFitting.EndCup, post.Radius, Up(post, railHeight), out_, side);
                fittings.Add(FenceFitting.EndBand, post.Radius, Up(post, railHeight + apart), level, side);
                // (The mesh's foot is on the slope the stretch runs up.)
                var foot = Gap + out_.Y * FenceFittings.BarAlong(post.Radius);
                fittings.Add(FenceFitting.Bar, post.Radius, Up(post, foot + 0.01), level, side, meshHeight - 0.02, size.Step);
                for (var up = PostTies * 0.5; up < meshHeight; up += PostTies)
                    if (Math.Abs(Gap + up - braceHeight) > 0.05)
                        fittings.Add(FenceFitting.BarBand, post.Radius, Up(post, foot + up + apart), level, side, step: size.Step);
            }
        }

        static double3 Up(FencePost post, double height) => new(post.X, post.Y + height, post.Z);

        static double3 Way(FencePost a, FencePost b)
        {
            var d = new double3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            return d * (1.0 / Math.Max(Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z), 1e-9));
        }

        static (double X, double Z) Left(FencePost a, FencePost b)
        {
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var length = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-9);
            return (dz / length, -dx / length);
        }
    }
}

/// A piece of fence built: its round pipes; its ribbons and mesh; its fittings' copies, a kind after another, with which kinds there are and how
/// many of each; and a gate's leaves.
public sealed record BuiltFence(TrackVertex[] Round, uint[] RoundIndices, TrackVertex[] Thin, uint[] ThinIndices, (FenceCopy[] Copies, (int Kind, int Count)[] Counts) Fittings,
    BuiltLeaf[] Leaves);

/// A gate's leaf built as it hangs shut, across from where its hinges turn (Pivot: the route's metres, its heights as they are): which way
/// round it swings to the fence's left (Hand: 1 or -1), the way it runs from its hinges, how long it is, its foot and its top; its fittings
/// shut, and swung (its rod drawn up); and its signs.
public sealed record BuiltLeaf(double3 Pivot, double Hand, double3 Way, double Long, double Foot, double Top, BuiltFence Built, (FenceCopy[] Copies, (int Kind, int Count)[] Counts) Swung,
    (GateSign Sign, double3 At, double Turn)[] Signs);

/// What a piece of fence is put together from (in a tile's metres): each vertex's material what it's of (fence.vert's kinds) and its pipe's radius.
internal sealed class FenceParts((double X, double Z) corner)
{
    private const float Sheeted = 0f, Ribboned = 1f, Rounded = 2f, Tied = 3f, Barbs = 4f;
    private const int Sides = 10;

    private readonly List<TrackVertex> _vertices = [];
    private readonly List<uint> _indices = [];

    public TrackVertex[] Vertices() => [.. _vertices];
    public uint[] Indices() => [.. _indices];
    public int IndexCount => _indices.Count;

    private float3 Local(double3 p) => new((float)(p.X - corner.X), (float)p.Y, (float)(p.Z - corner.Z));

    /// A round pipe from one place to another, its far end shut or not.
    public void Round(double3 a, double3 b, double radius, bool capped)
    {
        var (from, to) = (Local(a), Local(b));
        var way = float3.Normalize(to - from);
        var side = float3.Normalize(float3.Cross(way, MathF.Abs(way.Y) > 0.9f ? new float3(1f, 0f, 0f) : new float3(0f, 1f, 0f)));
        var other = float3.Cross(way, side);
        var (first, material) = ((uint)_vertices.Count, new float2(Rounded, (float)radius));
        // (The steel's texture round it and along it, in metres, from somewhere else on each pipe.)
        var (u, v, length) = (from.X * 0.37f + from.Z * 0.61f, from.Y * 0.53f + from.X * 0.29f, (to - from).Length());
        (u, v) = (u - MathF.Floor(u), v - MathF.Floor(v));
        for (var k = 0; k <= Sides; k++)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * k / Sides);
            var (out_, round) = (side * cos + other * sin, u + MathF.Tau * (float)radius * k / Sides);
            _vertices.Add(new TrackVertex(from + out_ * (float)radius, out_, new float2(round, v), material));
            _vertices.Add(new TrackVertex(to + out_ * (float)radius, out_, new float2(round, v + length), material));
        }

        for (var k = 0u; k < Sides; k++)
        {
            var (p, q) = (first + k * 2, first + (k + 1) * 2);
            _indices.AddRange([p, q, q + 1, p, q + 1, p + 1]);
        }

        if (!capped)
            return;
        var rim = (uint)_vertices.Count;
        for (var k = 0; k < Sides; k++)
            _vertices.Add(new TrackVertex(_vertices[(int)first + k * 2 + 1].Position, way, new float2(MathF.Cos(MathF.Tau * k / Sides), MathF.Sin(MathF.Tau * k / Sides)) * (float)radius, material));
        for (var k = 1u; k + 1 < Sides; k++)
            _indices.AddRange([rim, rim + k, rim + k + 1]);
    }

    /// A pipe as a ribbon along its middle (its normal the way it runs), turned to the eye where it's drawn.
    public void Ribbon(double3 a, double3 b, double radius)
    {
        var (from, to) = (Local(a), Local(b));
        var (way, material) = (float3.Normalize(to - from), new float2(Ribboned, (float)radius));
        Quad(new TrackVertex(from, way, new float2(0f, -1f), material), new TrackVertex(to, way, new float2(1f, -1f), material),
            new TrackVertex(to, way, new float2(1f, 1f), material), new TrackVertex(from, way, new float2(0f, 1f), material));
    }

    /// A strand of barbed wire, drawn as a ribbon is: along it, in metres from a barb.
    public void Barbed(double3 a, double3 b, double u0, double u1)
    {
        var (from, to) = (Local(a), Local(b));
        var (way, material) = (float3.Normalize(to - from), new float2(Barbs, (float)FenceLine.BarbReach));
        Quad(new TrackVertex(from, way, new float2((float)u0, -1f), material), new TrackVertex(to, way, new float2((float)u1, -1f), material),
            new TrackVertex(to, way, new float2((float)u1, 1f), material), new TrackVertex(from, way, new float2((float)u0, 1f), material));
    }

    /// A sheet of mesh between two places at its foot, so high, its texture along it and up it in metres.
    public void Sheet(double3 a, double3 b, double height, double3 normal, double u0, double u1)
    {
        var up = new double3(0.0, height, 0.0);
        var (n, material) = (new float3((float)normal.X, (float)normal.Y, (float)normal.Z), new float2(Sheeted, 0f));
        Quad(new TrackVertex(Local(a), n, new float2((float)u0, 0f), material), new TrackVertex(Local(b), n, new float2((float)u1, 0f), material),
            new TrackVertex(Local(b + up), n, new float2((float)u1, (float)height), material), new TrackVertex(Local(a + up), n, new float2((float)u0, (float)height), material));
    }

    /// A shape turned about a line through a place: its outline's radius and how far along the line, in order; on a pipe of the radius given;
    /// smooth over the outline's corners or not.
    public void Turned(double3 at, float3 way, (double Radius, double Along)[] outline, double pipe, bool smooth)
    {
        const int Around = 16;
        var side = float3.Normalize(float3.Cross(way, MathF.Abs(way.Y) > 0.9f ? new float3(1f, 0f, 0f) : new float3(0f, 1f, 0f)));
        var (other, material) = (float3.Cross(way, side), new float2(Rounded, (float)pipe));
        (float Out, float Along) Facing(int k) => ((float)(outline[k + 1].Along - outline[k].Along), (float)(outline[k].Radius - outline[k + 1].Radius));
        for (var k = 0; k + 1 < outline.Length; k++)
        {
            var (face, first) = (Facing(k), (uint)_vertices.Count);
            foreach (var end in new[] { k, k + 1 })
            {
                var n = face;
                if (smooth && (end == k ? k - 1 : k + 1) is var next && next >= 0 && next + 1 < outline.Length && Facing(next) is var beside)
                    n = (n.Out + beside.Out, n.Along + beside.Along);
                for (var s = 0; s <= Around; s++)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * s / Around);
                    var out_ = side * cos + other * sin;
                    _vertices.Add(new TrackVertex(Local(at) + out_ * (float)outline[end].Radius + way * (float)outline[end].Along, float3.Normalize(out_ * n.Out + way * n.Along),
                        new float2(MathF.Tau * (float)pipe * s / Around, (float)(outline[end].Along + outline[end].Radius)), material));
                }
            }

            const uint Ring = Around + 1;
            for (var s = 0u; s < Around; s++)
                _indices.AddRange([first + s, first + s + 1, first + Ring + s + 1, first + s, first + Ring + s + 1, first + Ring + s]);
        }
    }

    /// A loop of wire about a line through the middle, along a path round it: how far across and out to the mesh (z) each place on it is.
    public void Tie(float3 way, List<(double Across, double Out)> path, double wire)
    {
        const int Across = 4;
        var around = (uint)path.Count;
        var out_ = new float3(0f, 0f, 1f);
        var (side, material, first) = (float3.Cross(way, out_), new float2(Tied, (float)wire), (uint)_vertices.Count);
        foreach (var (across, outward) in path)
        {
            var place = side * (float)across + out_ * (float)outward;
            var from = float3.Normalize(place);
            for (var t = 0; t < Across; t++)
            {
                var (up, over) = MathF.SinCos(MathF.Tau * t / Across);
                var n = from * over + way * up;
                _vertices.Add(new TrackVertex(place + n * (float)wire, n, default, material));
            }
        }

        for (var s = 0u; s < around; s++)
            for (var t = 0u; t < Across; t++)
            {
                var (a, b, c, d) = (s * Across + t, (s + 1) % around * Across + t, (s + 1) % around * Across + (t + 1) % Across, s * Across + (t + 1) % Across);
                _indices.AddRange([first + a, first + b, first + c, first + a, first + c, first + d]);
            }
    }

    /// A box between two corners, on a pipe of the radius given.
    public void Box(double3 least, double3 most, double pipe)
    {
        var (a, b, material) = (Local(least), Local(most), new float2(Rounded, (float)pipe));
        void Face(float3 n, float3 p, float3 q, float3 r, float3 s) =>
            Quad(On(p, n), On(q, n), On(r, n), On(s, n));
        TrackVertex On(float3 p, float3 n) => new(p, n, n.X != 0f ? new float2(p.Z, p.Y) : n.Y != 0f ? new float2(p.X, p.Z) : new float2(p.X, p.Y), material);
        foreach (var (x, n) in new[] { (a.X, -1f), (b.X, 1f) })
            Face(new float3(n, 0f, 0f), new float3(x, a.Y, a.Z), new float3(x, b.Y, a.Z), new float3(x, b.Y, b.Z), new float3(x, a.Y, b.Z));
        foreach (var (y, n) in new[] { (a.Y, -1f), (b.Y, 1f) })
            Face(new float3(0f, n, 0f), new float3(a.X, y, a.Z), new float3(b.X, y, a.Z), new float3(b.X, y, b.Z), new float3(a.X, y, b.Z));
        foreach (var (z, n) in new[] { (a.Z, -1f), (b.Z, 1f) })
            Face(new float3(0f, 0f, n), new float3(a.X, a.Y, z), new float3(b.X, a.Y, z), new float3(b.X, b.Y, z), new float3(a.X, b.Y, z));
    }

    /// A tapering bar of channel from one place to another, along the plane its width (x) isn't in: how wide at each end, how thick its metal is
    /// and how deep its sides, which are on its back.
    public void Channel(double3 from, double3 to, double wideFrom, double wideTo, double thick, double deep, double pipe)
    {
        var way = to - from;
        way *= 1.0 / Math.Sqrt(way.X * way.X + way.Y * way.Y + way.Z * way.Z);
        var back = new double3(0.0, -way.Z, way.Y);
        var across = new double3(1.0, 0.0, 0.0);
        Plate(-1.0, 1.0, 0.0, thick);
        foreach (var side in new[] { -1.0, 1.0 })
            Plate(side, side, 0.0, deep);

        // (Between two shares of its half width, the sides' own thickness in from them.)
        void Plate(double x0, double x1, double d0, double d1)
        {
            var corners = new float3[8];
            for (var k = 0; k < 8; k++)
            {
                var (end, half) = (k & 4) == 0 ? (from, wideFrom * 0.5) : (to, wideTo * 0.5);
                var x = (k & 1) == 0 ? x0 * half - (x0 == x1 ? thick * 0.5 : 0.0) : x1 * half + (x0 == x1 ? thick * 0.5 : 0.0);
                corners[k] = Local(end + across * x + back * ((k & 2) == 0 ? d0 : d1));
            }

            var middle = float3.Zero;
            foreach (var c in corners)
                middle += c * 0.125f;
            foreach (var (a, b, c, d) in new[] { (0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3) })
            {
                var n = float3.Normalize(float3.Cross(corners[b] - corners[a], corners[d] - corners[a]));
                if (float3.Dot(n, corners[a] - middle) < 0f)
                    n = -n;
                var material = new float2(Rounded, (float)pipe);
                TrackVertex On(int k) => new(corners[k], n, new float2(corners[k].X, corners[k].Y + corners[k].Z), material);
                Quad(On(a), On(b), On(c), On(d));
            }
        }
    }

    private void Quad(TrackVertex a, TrackVertex b, TrackVertex c, TrackVertex d)
    {
        var first = (uint)_vertices.Count;
        _vertices.AddRange([a, b, c, d]);
        _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }
}
