namespace Highball.World;

/// What a gate in a chain link fence is for: track (both leaves over every track there), a road, or people on foot (one leaf).
public enum GateKind { Track, Road, Walk }

/// A gate in a fence: its number (its own as long as it's there, whatever's done to the rest of the fence); the stretch of the fence it
/// takes the place of (from that point to the next); what it's for; whether its leaves swing to the fence's left; whether it stands open.
public sealed record FenceGate(int Number, int Stretch, GateKind Kind, bool Left, bool Open)
{
    public int Leaves => Kind == GateKind.Walk ? 1 : 2;
}

/// How a gate stands in the game: shut, open (swung to its own side), or knocked open by a train going to the fence's left or right.
public enum GateStands { Shut, Open, KnockedLeft, KnockedRight }

/// The sign on a gate's leaves: "PRIVATE PROPERTY, NO TRESPASSING, STAY OFF THE TRACKS", or the strip, "RAILROAD PROPERTY, NO TRESPASSING".
public enum GateSign { Tracks, Strip }

/// What's built of a gate: how thick its posts are, how wide it can be, and its leaves with what they hang and shut by. Posts: CLFMI's CLFS
/// 2445, its table to ASTM F900, for a fence to 6 ft high and for a higher one; frames 1.900 in, no more than 8 ft between members.
public static class GateLine
{
    private const double Inch = FenceLine.Inch, Foot = FenceLine.Foot;

    /// The widest a leaf can be for a post so thick (outside), in a fence to 6 ft high and a higher one.
    private static readonly (double Leaf, double Post)[] Low = [(4.0 * Foot, 2.375 * Inch), (10.0 * Foot, 2.875 * Inch), (18.0 * Foot, 4.0 * Inch)],
        High = [(6.0 * Foot, 2.875 * Inch), (12.0 * Foot, 4.0 * Inch), (18.0 * Foot, 6.625 * Inch), (24.0 * Foot, 8.625 * Inch)];

    private static (double Leaf, double Post)[] Posts(int feet) => feet <= 6 ? Low : High;

    /// How wide the way through one can be: with two leaves (WidestTwo), and with one.
    public static double WidestTwo(int feet) => Posts(feet)[^1].Leaf * 2.0;
    public const double NarrowestTwo = 6.0 * Foot, WidestOne = 6.0 * Foot, NarrowestOne = 2.5 * Foot;

    /// How far a track gate's posts are laid from the outer tracks' middles, and the least they can be; how far a road's past its paving; how
    /// wide one's laid for a road where none crosses, and one to walk through.
    public const double TrackSide = 10.0 * Foot, TrackClear = 8.0 * Foot, RoadSide = 2.0 * Foot, RoadWidth = 20.0 * Foot, WalkWidth = 4.0 * Foot;

    /// How far its leaves are over the rails and the ground; the gap from a leaf to its hinge post, and to what it shuts against; the least
    /// a leaf's height is, where the rails are so high over the ground by the posts that its top is over the fence's.
    public const double Under = 3.0 * Inch, HingeGap = 2.75 * Inch, LatchGap = 2.0 * Inch;
    private const double LeastUnder = 1.0 * Foot;

    /// How far round its leaves are swung, open, and knocked open (the first, and the other), in radians.
    private const double OpenTurn = Math.PI * 0.5, KnockedFirst = 1.85, KnockedOther = 1.35;

    /// Its frame's radius; how far apart the uprights in it are at most; how long and how high one with a rail along its middle is.
    internal const double Frame = 1.9 * Inch * 0.5;
    private const double SignWide = 0.63, MeshOff = Frame + FenceLine.WireRadius, RailedHigh = 4.5 * Foot, MemberMost = 8.0 * Foot, MiddleFrom = 6.0 * Foot;

    /// The post for a gate whose posts' middles are so far apart (its radius), and the way through it.
    public static (double Post, double Width) Sized(double apart, int leaves, int feet)
    {
        foreach (var (leaf, post) in Posts(feet))
            if ((apart - post) / leaves <= leaf + 1e-3)
                return (post * 0.5, apart - post);
        return (Posts(feet)[^1].Post * 0.5, apart - Posts(feet)[^1].Post);
    }

    /// How far apart its posts' middles are for a way through so wide.
    public static double Apart(double width, int leaves, int feet) => width + Posts(feet).FirstOrDefault(p => width / leaves <= p.Leaf + 1e-3, Posts(feet)[^1]).Post;

    public static bool Fits(double apart, int leaves, int feet) => Sized(apart, leaves, feet).Width is var width &&
        (leaves == 1 ? width is >= NarrowestOne - 1e-3 and <= WidestOne + 1e-3 : width >= NarrowestTwo - 1e-3 && width <= WidestTwo(feet) + 1e-3);

    /// A leaf's height: up to the fence's top, or more where that'd leave it too low.
    public static double Height(FencePiece gate) => new FenceSize(gate.Feet).MeshHeight is var tall ?
        Math.Max(gate.Posts.Max(p => p.Y) + FenceLine.Gap + tall - gate.Foot, tall - LeastUnder) : 0.0;

    /// How far round from shut a leaf (its hand: BuiltLeaf) is as a gate stands (radians: to its left as its hinges are seen from above).
    public static double Turned(GateStands stands, bool left, double hand) => stands switch
    {
        GateStands.Shut => 0.0,
        GateStands.Open => (left ? hand : -hand) * OpenTurn,
        _ => (stands == GateStands.KnockedLeft ? hand : -hand) * (hand > 0.0 ? KnockedFirst : KnockedOther),
    };

    /// A gate built: its two posts (those not drawn with another gate), with their halves of its hinges, into the parts given; and its leaves.
    internal static BuiltLeaf[] Build(FencePiece piece, FenceParts round, FenceParts thin, FenceCopies fittings)
    {
        var (a, b, gate) = (piece.Posts[0], piece.Posts[1], piece.Gate!);
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var apart = Math.Max(Math.Sqrt(dx * dx + dz * dz), 1e-6);
        var way = new double3(dx / apart, 0.0, dz / apart);
        var left = new double3(way.Z, 0.0, -way.X);
        var height = Height(piece);
        foreach (var post in piece.Posts)
        {
            if (post.Shared)
                continue;
            var top = Math.Max(post.Y + new FenceSize(piece.Feet).ThickTop, piece.Foot + height + FenceLine.PostOver);
            round.Round(new double3(post.X, post.Y - FenceLine.Buried, post.Z), new double3(post.X, top, post.Z), post.Radius, true);
            thin.Ribbon(new double3(post.X, post.Y - FenceLine.Buried, post.Z), new double3(post.X, top, post.Z), post.Radius);
            fittings.Add(FenceFitting.EndCap, post.Radius, new double3(post.X, top, post.Z), way, 1.0);
        }

        var clear = apart - a.Radius - b.Radius;
        var long_ = gate.Leaves == 1 ? clear - HingeGap - LatchGap : (clear - HingeGap * 2.0 - LatchGap) * 0.5;
        if (long_ < Frame * 4.0)
            return [];
        return gate.Leaves == 2 ? [Leaf(a, 1.0), Leaf(b, -1.0)] : [Leaf(a, 1.0)];

        // (A leaf on its post, the way it hangs from there the fence's or back along it: x along it from its hinges, y up from its foot, z to the
        // side its mesh is on.)
        BuiltLeaf Leaf(FencePost post, double hand)
        {
            var (along, out_) = (way * hand, left);
            var hinge = new double3(post.X, piece.Foot, post.Z) + along * (post.Radius + HingeGap * 0.5);
            var corner = (hinge.X, hinge.Z);
            var (pipes, ribbons, fitted) = (new FenceParts(corner), new FenceParts(corner), new FenceCopies(corner));
            double3 At(double x, double y, double z = 0.0) => hinge + along * x + out_ * z + new double3(0.0, y, 0.0);

            var (x0, x1) = (HingeGap * 0.5 + Frame, HingeGap * 0.5 + long_ - Frame);
            var (y0, y1, middle) = (Frame, height - Frame, height * 0.5);
            var panels = Math.Max(1, (int)Math.Ceiling((x1 - x0) / MemberMost - 1e-6));
            var railed = x1 - x0 > MiddleFrom && height > RailedHigh;
            // (With barbed wire, its uprights carry on up to hold it.)
            var over = piece.Barbed ? FenceLine.Strands[^1] + 0.02 : 0.0;

            // Its frame: round corners, uprights, a rail along its middle on a long one, and a rod across each panel up to its hinges' side.
            foreach (var x in new[] { x0, x1 })
                foreach (var y in new[] { y0, y1 })
                    fitted.Add(FenceFitting.Corner, Frame, At(x, y), along, hand);
            foreach (var y in new[] { y0, y1 })
                Pipe(At(x0, y), At(x1, y), Frame, false);
            for (var k = 0; k <= panels; k++)
                Pipe(At(x0 + (x1 - x0) * k / panels, y0), At(x0 + (x1 - x0) * k / panels, y1 + over), Frame, piece.Barbed);
            if (piece.Barbed)
                foreach (var strand in FenceLine.Strands)
                    ribbons.Barbed(At(x0, y1 + strand, Frame), At(x1, y1 + strand, Frame), 0.0, x1 - x0);
            if (railed)
                Pipe(At(x0, middle), At(x1, middle), FenceLine.RailRadius, false);
            for (var k = 0; k < panels; k++)
                Pipe(At(x0 + (x1 - x0) * k / panels, y1 - 0.06, -Frame * 0.95), At(x0 + (x1 - x0) * (k + 1) / panels, y0 + 0.06, -Frame * 0.95), FenceLine.RodRadius, false);

            // Its mesh, between the bars on its first and last uprights; tied to the rest of the frame.
            var tall = Math.Floor(height / (FenceLine.Diamond * 0.5)) * FenceLine.Diamond * 0.5;
            var (foot, bar) = ((height - tall) * 0.5, FenceFittings.BarAlong(Frame));
            var (from, end) = (At(x0 + bar, foot, MeshOff), At(x1 - bar, foot, MeshOff));
            ribbons.Sheet(hand > 0.0 ? from : end, hand > 0.0 ? end : from, tall, out_, 0.0, x1 - x0 - bar * 2.0);
            foreach (var (x, turned, side) in new[] { (x0, along, hand), (x1, along * -1.0, -hand) })
            {
                fitted.Add(FenceFitting.Bar, Frame, At(x, foot + 0.01), turned, side, tall - 0.02);
                for (var y = FenceLine.PostTies * 0.5; y < tall; y += FenceLine.PostTies)
                    if (!railed || Math.Abs(foot + y - middle) > 0.05)
                        fitted.Add(FenceFitting.BarBand, Frame, At(x, foot + y), turned, side);
            }

            for (var k = 1; k < panels; k++)
                for (var y = FenceLine.PostTies * 0.5; y < tall; y += FenceLine.PostTies)
                    fitted.Add(FenceFitting.PostTie, Frame, At(x0 + (x1 - x0) * k / panels, foot + y), along, hand);
            var ties = Math.Max(1, (int)Math.Round((x1 - x0) / FenceLine.RailTies));
            for (var n = 0; n < ties; n++)
            {
                var x = x0 + (x1 - x0) * (n + 0.5) / ties;
                fitted.Add(FenceFitting.RailTie, Frame, At(x, y0), along, hand);
                fitted.Add(FenceFitting.RailTie, Frame, At(x, y1), along, hand);
                if (railed)
                    fitted.Add(FenceFitting.RailTie, FenceLine.RailRadius, At(x, middle), along, hand);
            }

            // Its hinges: the post's half, and its own.
            foreach (var y in new[] { 0.2, height - 0.2 })
            {
                fittings.Add(FenceFitting.PostHinge, post.Radius, new double3(post.X, piece.Foot + y, post.Z), along, 1.0);
                fitted.Add(FenceFitting.LeafHinge, Frame, At(x0, y), along * -1.0, -hand);
            }

            // Its signs: one on each side of its mesh, back to back, over its middle rail and clear of its uprights.
            var sign = gate.Kind == GateKind.Track ? GateSign.Tracks : GateSign.Strip;
            var sx = x1 - (x1 - x0) / panels * 0.5;
            var sy = railed ? (middle + y1) * 0.5 : height * 0.5;
            var facing = Math.Atan2(out_.X, out_.Z);
            (GateSign, double3, double)[] signs = [(sign, At(sx, sy, MeshOff + FenceLine.WireRadius) - hinge + new double3(0.0, hinge.Y, 0.0), facing),
                (sign, At(sx, sy, MeshOff - FenceLine.WireRadius) - hinge + new double3(0.0, hinge.Y, 0.0), facing + Math.PI)];
            // (One wider than the way between its uprights only goes on the front.)
            if ((x1 - x0) / panels - Frame * 2.0 < SignWide)
                signs = [signs[0]];
            // (A house's yard isn't the railroad's: none on a road or walk gate 4 ft high.)
            if (gate.Kind != GateKind.Track && piece.Feet <= 4)
                signs = [];

            // What it shuts by: the first leaf's (or the only one's) bar across the back of what it shuts against; the other's rod to the ground,
            // drawn up while it's open.
            var swung = fitted;
            if (hand > 0.0)
                fitted.Add(FenceFitting.Latch, gate.Leaves == 1 ? b.Radius : Frame, At(x1, middle + 0.12), along, hand);
            else
            {
                foreach (var y in new[] { 0.11, 0.43 })
                    fitted.Add(FenceFitting.RodGuide, Frame, At(x1, y), along * -1.0, -hand);
                swung = fitted.Copy();
                var low = Math.Min(piece.Sill - piece.Foot, 0.0) - 0.05;
                var most = Math.Max(36.0 * Inch, 24.0 * Inch - low);
                foreach (var (copies, foot_) in new[] { (fitted, low), (swung, 0.03) })
                {
                    copies.Add(FenceFitting.DropRod, Frame, At(x1, foot_), along * -1.0, -hand, most);
                    copies.Add(FenceFitting.RodHandle, Frame, At(x1, foot_ + most), along * -1.0, -hand);
                }
            }

            return new BuiltLeaf(hinge, hand, along, HingeGap * 0.5 + long_, piece.Foot, piece.Foot + height + over,
                new BuiltFence(pipes.Vertices(), pipes.Indices(), ribbons.Vertices(), ribbons.Indices(), fitted.All(), []), swung.All(), signs);

            void Pipe(double3 from, double3 to, double radius, bool capped)
            {
                pipes.Round(from, to, radius, capped);
                ribbons.Ribbon(from, to, radius);
            }
        }
    }
}
