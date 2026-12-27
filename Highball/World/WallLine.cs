namespace Highball.World;

/// A run of retaining walls' line (one, or several joined end to end: WallNetwork.Runs) as the ground and their meshes are laid to it:
/// the line the ground's cut along (Cut: inside the walls, half the thinnest's thickness behind their faces), the high side always on its left; and, once the ground round it's in (Measured), so far along it
/// the ground's height at its foot (in front) and at its top (behind). In whatever metres its points are given in (x east, z south).
///
/// The ground within its reach is laid flat to it (Shape): in front, from the foot out to the ground as it is that far away; behind, from
/// the top back to the ground as it is that far away; so whatever slope the elevation data smears the wall into goes. Round its ends the
/// one runs into the other.
public sealed class WallLine
{
    /// How thick a new wall is, how far either side of it the ground's shaped, and how far apart its heights are measured along it
    /// (metres); and the least and most the first two can be set to.
    public const double Thick = 0.4, Reach = 4.0, Step = 1.0;
    public const double ThickLeast = 0.2, ThickMost = 1.5, ReachLeast = 1.0, ReachFurthest = 12.0;

    /// The least the ground's shaped each side, however near another wall is.
    private const double ReachHeld = 0.5;

    /// How far along it its foot's and top's heights are evened over, either way (metres).
    private const double Even = 4.0;

    /// The share of its reach over which the ground runs back into what it is past it.
    private const double Into = 0.25;

    /// The longest a corner's point is drawn out, of the offset either side of it (a sharp bend's).
    private const double MitreMost = 3.0;

    public (double X, double Z)[] Cut { get; }

    /// The walls in it, each as its high side's on its left; which of them each stretch is; and the height its top's set to at each
    /// point (NaN: not).
    private readonly IReadOnlyList<WallLook> _walls;
    private readonly int[] _wallOf;
    private readonly double[] _tops;

    /// How far behind the walls' faces it runs.
    private readonly double _inside;

    /// The furthest any of its walls shapes the ground.
    public double ReachMost { get; }

    /// Whether it's a ring, its last point its first: a turntable's pit's (Pit), low inside it.
    public bool Closed { get; }

    /// So far along it each of its points is.
    private readonly double[] _along;

    /// The way to its high side (its left) from each stretch of it, and from each of its points (the two stretches' there, evened).
    private readonly (double X, double Z)[] _left, _corner;

    /// Its heights, each at so far along it (Stations): the ground at its foot and top; and the ground as it is out in front and behind
    /// it, and how far out that was read (its reach, or half way to another wall).
    public double[] Stations { get; private init; } = [];
    public float[] Foot { get; private init; } = [];
    public float[] Top { get; private init; } = [];
    private float[] _front = [], _behind = [];
    private float[] _frontReach = [], _behindReach = [];

    /// Whether each stretch between its stations is under a bridge deck's end: topped off just under it, with nothing along it.
    private bool[] _decked = [];

    public bool Measured => Stations.Length > 0;
    public double Length => _along[^1];

    /// How far round it the ground's shaped.
    public (double X0, double Z0, double X1, double Z1) Bounds { get; }

    private WallLine((double X, double Z)[] cut, IReadOnlyList<WallLook> walls, int[] wallOf, double[] tops, double inside)
    {
        (Cut, _walls, _wallOf, _tops, _inside) = (cut, walls, wallOf, tops, inside);
        ReachMost = walls.Max(w => w.Reach);
        Closed = cut.Length > 3 && cut[0] == cut[^1];
        _along = new double[cut.Length];
        _left = new (double, double)[cut.Length - 1];
        for (var k = 0; k + 1 < cut.Length; k++)
        {
            var (dx, dz) = (cut[k + 1].X - cut[k].X, cut[k + 1].Z - cut[k].Z);
            var length = Math.Sqrt(dx * dx + dz * dz);
            _along[k + 1] = _along[k] + length;
            _left[k] = (dz / length, -dx / length);
        }

        _corner = Corners(_left);
        if (Closed)
        {
            var (x, z) = (_left[0].X + _left[^1].X, _left[0].Z + _left[^1].Z);
            var length = Math.Sqrt(x * x + z * z);
            _corner[0] = _corner[^1] = (x / length, z / length);
        }

        var round = ReachMost + 2.0;
        Bounds = (cut.Min(p => p.X) - round, cut.Min(p => p.Z) - round, cut.Max(p => p.X) + round, cut.Max(p => p.Z) + round);
    }

    private WallLine(WallLine of) : this(of.Cut, of._walls, of._wallOf, of._tops, of._inside)
    {
    }

    /// The way left from each point of a line: evened between the stretches either side of it (a unit vector).
    private static (double X, double Z)[] Corners((double X, double Z)[] left)
    {
        var corners = new (double X, double Z)[left.Length + 1];
        for (var k = 0; k < corners.Length; k++)
        {
            var (a, b) = (left[Math.Max(k - 1, 0)], left[Math.Min(k, left.Length - 1)]);
            var (x, z) = (a.X + b.X, a.Z + b.Z);
            var length = Math.Sqrt(x * x + z * z);
            corners[k] = length > 1e-6 ? (x / length, z / length) : a;
        }

        return corners;
    }

    /// A wall's line from its look, its points moved as place says (to the terrain's metres, or left the route's); null where it's too
    /// short to be one.
    public static WallLine? Of(WallLook look, Func<(double X, double Z), (double X, double Z)>? place = null) => Of([look], place);

    /// A run of walls' line (WallNetwork.Runs: each starting where the last ends).
    public static WallLine? Of(IReadOnlyList<WallLook> walls, Func<(double X, double Z), (double X, double Z)>? place = null)
    {
        var (points, tops, wallOf) = (new List<(double X, double Z)>(), new List<double>(), new List<int>());
        for (var w = 0; w < walls.Count; w++)
        {
            var look = walls[w];
            for (var n = 0; n < look.Points.Length; n++)
            {
                var k = look.HighLeft ? n : look.Points.Length - 1 - n;
                var at = place is null ? look.Points[k] : place(look.Points[k]);
                var top = look.Tops?[k] ?? double.NaN;
                if (points.Count > 0 && Math.Abs(at.X - points[^1].X) + Math.Abs(at.Z - points[^1].Z) <= 0.05)
                {
                    // (Where two meet, one height: the one that's set, the higher of two.)
                    tops[^1] = double.IsNaN(tops[^1]) ? top : double.IsNaN(top) ? tops[^1] : Math.Max(tops[^1], top);
                    continue;
                }

                if (points.Count > 0)
                    wallOf.Add(w);
                points.Add(at);
                tops.Add(top);
            }
        }

        if (points.Count < 2)
            return null;
        // (Inside them all, half the thinnest's thickness behind their faces, a corner's drawn out so each stretch stays so.)
        var inside = walls.Min(w => w.Thick) * 0.5;
        var face = new WallLine([.. points], walls, [.. wallOf], [.. tops], inside);
        if (face.Length < Shortest)
            return null;
        var cut = Enumerable.Range(0, points.Count).Select(k => face.Offset(k, inside)).ToArray();
        cut[0] = OffSides(cut[0], cut[1]);
        cut[^1] = OffSides(cut[^1], cut[^2]);
        return new WallLine(cut, walls, face._wallOf, face._tops, inside);
    }

    /// How many sides a pit's ring has, and how far round it outside the ground's brought to its rim (metres).
    private const int PitSides = 96;
    private const double PitReach = 6.0;

    /// A turntable's pit's line: a ring so far round its middle, the ground all over it inside at its floor, and outside brought from so
    /// high at the ring to as it is (natural) PitReach out. Natural none: only where it runs (what holds a track's bed back).
    public static WallLine Pit((double X, double Z) middle, double radius, double floor = 0.0, double top = 0.0, Func<double, double, float>? natural = null)
    {
        // (Clockwise: the high side, outside it, on its left. A sixteenth of a side round, so none of it's along the ground's triangles.)
        var ring = Enumerable.Range(0, PitSides + 1).Select(k => (k % PitSides + 0.0625) * Math.Tau / PitSides)
            .Select(a => (X: middle.X + Math.Sin(a) * radius, Z: middle.Z - Math.Cos(a) * radius)).ToArray();
        var look = new WallLook(ring, true) { Thick = 0.25, Reach = natural is null ? 1.0 : radius * 1.5 };
        var line = new WallLine(ring, [look], new int[PitSides], [.. ring.Select(_ => double.NaN)], 0.0);
        if (natural is null)
            return line;
        float[] All(double v) => [.. Enumerable.Repeat((float)v, PitSides + 1)];
        var behind = ring.Select(p => natural(middle.X + (p.X - middle.X) * (radius + PitReach) / radius, middle.Z + (p.Z - middle.Z) * (radius + PitReach) / radius)).ToArray();
        return new WallLine(line)
        {
            Stations = line._along, Foot = All(floor), Top = All(top), _front = All(floor), _behind = behind, _frontReach = All(look.Reach), _behindReach = All(PitReach),
            _decked = new bool[PitSides],
        };
    }

    /// How far off it the ground's shaped on a place's side of it.
    public double ReachAt(in Place place) => Closed && Measured && place.High ? PitReach : ReachMost;

    /// How far a wall itself reaches out from the line, on a place's side of it.
    public double Stands(in Place place) => place.High ? _walls[_wallOf[place.Stretch]].Thick - _inside : _inside;

    /// An end of a line a hair's breadth back along it where it's just on a side of the ground's triangles (a whole metre across or
    /// along, or their diagonals), so it's always in one of them.
    private static (double X, double Z) OffSides((double X, double Z) end, (double X, double Z) next)
    {
        static bool Whole(double v) => Math.Abs(v - Math.Round(v)) < 1e-4;
        var (dx, dz) = (next.X - end.X, next.Z - end.Z);
        var length = Math.Sqrt(dx * dx + dz * dz);
        var at = end;
        for (var n = 1; n <= 8 && length > 0.05 && (Whole(at.X) || Whole(at.Z) || Whole(at.X + at.Z)); n++)
            at = (end.X + dx / length * n * 0.0013, end.Z + dz / length * n * 0.0013);
        return at;
    }

    /// The shortest a wall can be (metres: always across the side of a square of the ground's samples).
    public const double Shortest = 2.0;

    /// A point of the line moved so far to its left (right: less than nothing), at a corner so each stretch either side is moved so far.
    private (double X, double Z) Offset(int k, double by)
    {
        var (c, l) = (_corner[k], _left[Math.Min(k, _left.Length - 1)]);
        var draw = Math.Min(1.0 / Math.Max(c.X * l.X + c.Z * l.Z, 1e-6), MitreMost);
        return (Cut[k].X + c.X * by * draw, Cut[k].Z + c.Z * by * draw);
    }

    // --- Where a place is from it. ---

    /// The nearest place on it to a point: which stretch, how far along the line, how far off it is, whether it's on the high side, and
    /// whether it's past one of its ends (and not beside it).
    public readonly record struct Place(int Stretch, double Along, double Off, bool High, bool Past);

    public Place Nearest(double x, double z)
    {
        var (best, share, least) = (0, 0.0, double.MaxValue);
        for (var k = 0; k + 1 < Cut.Length; k++)
        {
            var (a, b) = (Cut[k], Cut[k + 1]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var t = Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / (dx * dx + dz * dz), 0.0, 1.0);
            var (ox, oz) = (x - a.X - dx * t, z - a.Z - dz * t);
            var d = ox * ox + oz * oz;
            if (d < least)
                (best, share, least) = (k, t, d);
        }

        var p = Cut[best];
        // (At a corner, by the way left evened between the stretches there: by either's alone, a place past the corner could be taken for
        // the other side.)
        var (at, left) = share <= 0.0 ? (p, _corner[best]) : share >= 1.0 ? (Cut[best + 1], _corner[best + 1]) : (p, _left[best]);
        var side = (x - at.X) * left.X + (z - at.Z) * left.Z;
        var (first, last) = (best == 0 && share <= 0.0, best == _left.Length - 1 && share >= 1.0);
        var past = first && (x - p.X) * -_left[0].Z + (z - p.Z) * _left[0].X < -1e-9 ||
                   last && (x - at.X) * -_left[^1].Z + (z - at.Z) * _left[^1].X > 1e-9;
        past &= !Closed;
        return new Place(best, _along[best] + (_along[best + 1] - _along[best]) * share, Math.Sqrt(least), side > 0.0, past);
    }

    /// A place so far along it, and the way to its high side there.
    public ((double X, double Z) At, (double X, double Z) Left) Point(double along)
    {
        var k = Array.BinarySearch(_along, along);
        if (k >= 0)
            return (Cut[k], _corner[k]);
        k = Math.Clamp(~k - 1, 0, _left.Length - 1);
        var t = Math.Clamp((along - _along[k]) / (_along[k + 1] - _along[k]), 0.0, 1.0);
        return ((Cut[k].X + (Cut[k + 1].X - Cut[k].X) * t, Cut[k].Z + (Cut[k + 1].Z - Cut[k].Z) * t), _left[k]);
    }

    public double AlongOf(int point) => _along[point];

    /// Which side of a line from a to b a point's on: over nothing on its left, less on its right.
    public static double SideOf((double X, double Z) a, (double X, double Z) b, double x, double z) => (x - a.X) * (b.Z - a.Z) - (z - a.Z) * (b.X - a.X);

    /// Where a stretch from u to v crosses a stretch of it (a share of the way along each), if it does. Which side of the other a point
    /// that's on it counts as is always the same (its right), so of two stretches sharing a point, one crosses there, not both or neither.
    public (double OnIt, double OnOther)? Crossing(int stretch, (double X, double Z) u, (double X, double Z) v)
    {
        var (a, b) = (Cut[stretch], Cut[stretch + 1]);
        var (su, sv) = (SideOf(a, b, u.X, u.Z), SideOf(a, b, v.X, v.Z));
        if (su > 0.0 == sv > 0.0)
            return null;
        var (sa, sb) = (SideOf(u, v, a.X, a.Z), SideOf(u, v, b.X, b.Z));
        return sa > 0.0 == sb > 0.0 ? null : (sa / (sa - sb), su / (su - sv));
    }

    /// Whether the ground from u to v is cut by it (crossed any number of times).
    public bool Crosses((double X, double Z) u, (double X, double Z) v)
    {
        for (var k = 0; k + 1 < Cut.Length; k++)
            if (Crossing(k, u, v) is not null)
                return true;
        return false;
    }

    /// How much further it is from u to v round the nearer end of it than straight across it: nothing where it isn't between them.
    /// Round an end the two come to the same, so what falls away with this runs round a wall's ends with no step.
    public double Round((double X, double Z) u, (double X, double Z) v)
    {
        var (crossed, along, share) = (0, 0.0, 0.0);
        for (var k = 0; k + 1 < Cut.Length; k++)
            if (Crossing(k, u, v) is var (on, other))
            {
                crossed++;
                (along, share) = (_along[k] + (_along[k + 1] - _along[k]) * on, other);
            }

        // (Crossed twice: on the same side of it after all.)
        if (crossed % 2 == 0)
            return 0.0;
        // (There's no way round a ring.)
        if (Closed)
            return 1e4;
        static double Between((double X, double Z) p, (double X, double Z) q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
        var straight = Between(u, v);
        return Math.Max(straight * share + Math.Min(along + Between(Cut[0], v), Length - along + Between(Cut[^1], v)) - straight, 0.0);
    }

    // --- Its heights. ---

    /// It with its heights measured: the ground as it is without any wall (natural), as far out from it each side as each wall reaches, or
    /// half way to another wall there (others, itself among them); its foot and top those evened along it, or its top as it's set; its top
    /// never under its foot. Under a bridge deck's end (decks, in its own metres), its top's the deck.
    public WallLine Measure(Func<double, double, float> natural, IReadOnlyList<WallLine> others, IReadOnlyList<DeckEnd>? decks = null)
    {
        // (A station where each deck's end begins and stops along it.)
        var breaks = new List<double>();
        foreach (var deck in decks ?? [])
            foreach (var corner in (ReadOnlySpan<(double X, double Z)>)[deck.A, deck.B])
                if (Nearest(corner.X, corner.Z) is { Off: <= 1.0, Past: false } place)
                    breaks.Add(place.Along);

        var (stations, stretches) = (new List<double>(), new List<int>());
        for (var k = 0; k + 1 < Cut.Length; k++)
        {
            var steps = Math.Max(1, (int)Math.Ceiling((_along[k + 1] - _along[k]) / Step));
            var along = Enumerable.Range(0, steps).Select(n => _along[k] + (_along[k + 1] - _along[k]) * n / steps).ToList();
            foreach (var at in breaks.Where(b => b > _along[k] + 0.1 && b < _along[k + 1] - 0.1 && !along.Exists(a => Math.Abs(a - b) < 0.01)))
                along.Add(at);
            foreach (var at in along.Order())
            {
                stations.Add(at);
                stretches.Add(k);
            }
        }

        stations.Add(Length);
        stretches.Add(_wallOf.Length - 1);
        var count = stations.Count;
        var (front, behind, frontReach, behindReach) = (new float[count], new float[count], new float[count], new float[count]);
        for (var n = 0; n < count; n++)
        {
            var (at, left) = Point(stations[n]);
            foreach (var side in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                (double X, double Z) Out(double d) => (at.X + left.X * side * d, at.Z + left.Z * side * d);
                var most = _walls[_wallOf[stretches[n]]].Reach;
                var reach = most;
                foreach (var other in others)
                    for (var k = 0; k + 1 < other.Cut.Length; k++)
                        // (From just off it, so its own line there isn't taken for another's.)
                        if (other.Crossing(k, Out(0.05), Out(most * 2.0)) is var (_, share))
                            reach = Math.Min(reach, Math.Max((0.05 + (most * 2.0 - 0.05) * share) * 0.5, ReachHeld));
                var p = Out(reach);
                var height = natural(p.X, p.Z);
                if (side < 0.0)
                    (front[n], frontReach[n]) = (height, (float)reach);
                else
                    (behind[n], behindReach[n]) = (height, (float)reach);
            }
        }

        float[] Evened(float[] heights)
        {
            var evened = new float[count];
            for (var n = 0; n < count; n++)
            {
                // (As far each way as there's wall both ways, so a grade along it stays as it is at its ends.)
                var within = Math.Min(Even, Math.Min(stations[n], Length - stations[n])) + 1e-6;
                var (sum, weight) = (0.0, 0.0);
                for (var m = 0; m < count; m++)
                    if (Math.Abs(stations[m] - stations[n]) <= within)
                    {
                        var w = 1.0 - Math.Abs(stations[m] - stations[n]) / (within + Step);
                        (sum, weight) = (sum + heights[m] * w, weight + w);
                    }

                evened[n] = (float)(sum / weight);
            }

            return evened;
        }

        var foot = Evened(front);
        var top = Evened(behind);
        for (var n = 0; n < count; n++)
        {
            // (Set at a wall's points: straight between them.)
            var k = stretches[n];
            var last = n == count - 1;
            var share = last ? 1.0 : (stations[n] - _along[k]) / (_along[k + 1] - _along[k]);
            if (share is 0.0 or 1.0 && _tops[last ? k + 1 : k] is var at && !double.IsNaN(at))
                top[n] = (float)at;
            else if (_walls[_wallOf[k]].Tops is not null)
                top[n] = (float)(_tops[k] + (_tops[k + 1] - _tops[k]) * share);
            top[n] = MathF.Max(top[n], foot[n]);
        }

        // (Under a deck's end, the deck's height there.)
        var decked = new bool[count - 1];
        foreach (var deck in decks ?? [])
            for (var n = 0; n + 1 < count; n++)
            {
                var (at, left) = Point((stations[n] + stations[n + 1]) * 0.5);
                if (!deck.Over(at, (-left.Z, left.X)))
                    continue;
                decked[n] = true;
                foreach (var m in (ReadOnlySpan<int>)[n, n + 1])
                    top[m] = MathF.Max((float)deck.Height(Point(stations[m]).At.X, Point(stations[m]).At.Z), foot[m]);
            }

        return new WallLine(this)
        {
            _decked = decked,
            Stations = [.. stations], Foot = foot, Top = top, _front = front, _behind = behind, _frontReach = frontReach, _behindReach = behindReach,
        };
    }

    /// The same wall's line in other metres (moved, not turned), with another's heights.
    public WallLine With(WallLine measured) => new(this)
    {
        // (Its own corners' places along it exactly, the two lines' lengths a rounding apart.)
        Stations = [.. measured.Stations.Select(s => Array.Find(_along, a => Math.Abs(a - s) < 1e-6) is var own && Math.Abs(own - s) < 1e-6 ? own : s)],
        _decked = measured._decked, Foot = measured.Foot, Top = measured.Top, _front = measured._front, _behind = measured._behind,
        _frontReach = measured._frontReach, _behindReach = measured._behindReach,
    };

    private float At(float[] heights, double along)
    {
        var k = Array.BinarySearch(Stations, along);
        if (k >= 0)
            return heights[k];
        k = Math.Clamp(~k - 1, 0, Stations.Length - 2);
        var t = Math.Clamp((along - Stations[k]) / (Stations[k + 1] - Stations[k]), 0.0, 1.0);
        return heights[k] + (heights[k + 1] - heights[k]) * (float)t;
    }

    /// The ground's height right against it so far along: at its foot, or its top.
    public float Edge(double along, bool high) => At(high ? Top : Foot, along);

    /// The ground's height where its cut ends (at an end of it): between its foot and top there.
    public float EndHeight(bool last) => last ? (Foot[^1] + Top[^1]) * 0.5f : (Foot[0] + Top[0]) * 0.5f;

    /// The ground's height near it: as it is (natural) past its reach; nearer, as it's laid to it.
    public float Shape(double x, double z, in Place place, float natural)
    {
        if (place.Past)
        {
            // (Past an end: from its foot in front round to its top behind.)
            var last = place.Stretch > 0 || place.Along > 0.0;
            var far = EndReach(last);
            if (place.Off >= far)
                return natural;
            var (end, left) = last ? (Cut[^1], _left[^1]) : (Cut[0], _left[0]);
            var (px, pz) = (x - end.X, z - end.Z);
            var across = px * left.X + pz * left.Z;
            var on = Math.Abs(px * -left.Z + pz * left.X);
            var round = Smooth(Math.Atan2(across, on) / Math.PI + 0.5);
            var (foot, top) = last ? (Foot[^1], Top[^1]) : (Foot[0], Top[0]);
            return Lerp(Lerp(foot, top, round), natural, Smooth(place.Off / far));
        }

        var reach = At(place.High ? _behindReach : _frontReach, place.Along);
        if (place.Off >= reach)
            return natural;
        var share = place.Off / reach;
        var laid = Lerp(Edge(place.Along, place.High), At(place.High ? _behind : _front, place.Along), Smooth(share));
        return Lerp(laid, natural, Smooth((share - (1.0 - Into)) / Into));
    }

    /// How far the ground's shaped past an end of it.
    private double EndReach(bool last) => _walls[_wallOf[last ? ^1 : 0]].Reach;

    private static float Lerp(float a, float b, double t) => (float)(a + (b - a) * t);

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    /// Whether it lays the ground just as another does.
    public bool Same(WallLine other) =>
        Cut.AsSpan().SequenceEqual(other.Cut) && EndReach(false) == other.EndReach(false) && EndReach(true) == other.EndReach(true) && Foot.AsSpan().SequenceEqual(other.Foot) && Top.AsSpan().SequenceEqual(other.Top) &&
        _decked.AsSpan().SequenceEqual(other._decked) && _front.AsSpan().SequenceEqual(other._front) && _behind.AsSpan().SequenceEqual(other._behind) &&
        _frontReach.AsSpan().SequenceEqual(other._frontReach) && _behindReach.AsSpan().SequenceEqual(other._behindReach);

    // --- Its mesh. ---

    /// How far its foot goes into the ground in front, and its back into the ground behind; and how far it stands over the ground at its
    /// top (metres).
    private const double Footing = 1.0, BackDown = 0.5, Lip = 0.15;

    /// How far under a bridge deck it stops where it's the deck's abutment; and the least drop an abutment's own wing wall stands over the
    /// ground at, and how far over it it is with less (metres).
    private const double UnderDeck = 0.03, LeastDrop = 0.3, Flush = 0.01;

    /// What stands along a top: a parapet's height and thickness; a railing's height, how far apart its posts are at least, and their and
    /// its rails' half thickness (metres).
    private const double ParapetHigh = 0.9, ParapetThick = 0.25, RailingHigh = 1.07, PostsApart = 2.0, PostHalf = 0.03, RailHalf = 0.022;

    /// One of its walls laid out (the line in the route's metres, measured): its face, its top, its back and its ends, textured in
    /// metres; and the parapet or the railing along its top.
    public void Lay(MeshBuilder b, float2 material, float2 railing = default, int wall = 0)
    {
        var look = _walls[wall];
        var (first, end) = (Array.IndexOf(_wallOf, wall), Array.LastIndexOf(_wallOf, wall));
        if (first < 0)
            return;
        var (s0All, s1All) = (_along[first], _along[end + 1]);
        var (from, to) = (Array.FindIndex(Stations, s => s >= s0All - 1e-6), Array.FindLastIndex(Stations, s => s <= s1All + 1e-6));

        // (Its corners as its line's, drawn out so its faces stay parallel to it.)
        (double X, double Z) Behind(double along, double by)
        {
            var k = Array.BinarySearch(_along, along);
            if (k >= 0)
                return Offset(k, by - _inside);
            var (at, left) = Point(along);
            return (at.X + left.X * (by - _inside), at.Z + left.Z * (by - _inside));
        }

        static double3 P((double X, double Z) p, double y) => new(p.X, y, p.Z);

        // How far over its top a stretch of it goes: a wing wall flush with the ground where there's hardly a drop.
        double Over(int n) => _decked[n] ? -UnderDeck : look.Abutment && Top[n] - Foot[n] < LeastDrop && Top[n + 1] - Foot[n + 1] < LeastDrop ? Flush : Lip;

        // A block all along it: from its face to so far behind it, from its foot's and its back's bottoms (so far under or over the ground
        // at the wall's foot and top) to so far over its top, a stretch at a time (none where that's null).
        void Block(double thick, Func<int, double> frontLow, Func<int, double> backLow, Func<int, double?> overAt)
        {
            for (var n = from; n < to; n++)
            {
                if (overAt(n) is not { } over)
                    continue;
                var (s0, s1) = (Stations[n], Stations[n + 1]);
                var (f0, r0, f1, r1) = (Behind(s0, 0.0), Behind(s0, thick), Behind(s1, 0.0), Behind(s1, thick));
                var (_, left) = Point((s0 + s1) * 0.5);
                var (t0, t1) = (Top[n] + over, Top[n + 1] + over);
                void Side((double X, double Z) p, (double X, double Z) q, double y0, double y1, double sign) =>
                    b.Quad(P(p, y0), P(q, y1), P(q, t1), P(p, t0), new double3(left.X * sign, 0.0, left.Z * sign),
                        new float2((float)s0, (float)y0), new float2((float)s1, (float)y1), new float2((float)s1, (float)t1), new float2((float)s0, (float)t0), material);
                Side(f0, f1, frontLow(n), frontLow(n + 1), -1.0);
                Side(r0, r1, backLow(n), backLow(n + 1), 1.0);
                b.Quad(P(f0, t0), P(f1, t1), P(r1, t1), P(r0, t0), MeshBuilder.Up,
                    new float2((float)s0, 0f), new float2((float)s1, 0f), new float2((float)s1, (float)thick), new float2((float)s0, (float)thick), material);
            }

            // (Its ends, and where it steps: what of the higher stretch's end shows past the other.)
            for (var n = from; n <= to; n++)
            {
                var (before, after) = (n > from ? overAt(n - 1) : null, n < to ? overAt(n) : null);
                if (before == after)
                    continue;
                var last = after is null || before > after;
                var (f, r) = (Behind(Stations[n], 0.0), Behind(Stations[n], thick));
                var (low, high) = ((last ? after : before) is { } under ? Top[n] + under : frontLow(n), Top[n] + (last ? before : after)!.Value);
                var l = Point(Math.Clamp(Stations[n] + (last ? -0.01 : 0.01), s0All, s1All)).Left;
                // (Out from its end: along it, the way it runs at its last and back at its first.)
                var out_ = last ? new double3(-l.Z, 0.0, l.X) : new double3(l.Z, 0.0, -l.X);
                b.Quad(P(f, low), P(r, low), P(r, high), P(f, high), out_, new float2(0f, (float)low), new float2((float)thick, (float)low),
                    new float2((float)thick, (float)high), new float2(0f, (float)high), material);
            }
        }

        // (A parapet flush with its face.)
        Block(look.Thick, n => Foot[n] - Footing, n => Top[n] - BackDown, n => Over(n));
        if (look.Edge == WallEdge.Parapet)
            Block(Math.Min(ParapetThick, look.Thick), n => Top[n] + Lip, n => Top[n] + Lip, n => Over(n) is Lip ? Lip + ParapetHigh : null);
        if (look.Edge != WallEdge.Railing)
            return;
        double3 On(int n, double over) => P(Behind(Stations[n], look.Thick * 0.5), Top[n] + Lip + over);
        var post = double.MinValue;
        for (var n = from; n <= to; n++)
        {
            // (None under a deck's end.)
            var (before, after) = (n > from && !_decked[n - 1], n < to && !_decked[n]);
            if (!before && !after)
                continue;
            var corner = !before || !after || Array.BinarySearch(_along, Stations[n]) >= 0;
            if (corner || Stations[n] - post >= PostsApart - 1e-6)
            {
                b.Beam(On(n, -0.05), On(n, RailingHigh), new double3(_left[first].X, 0.0, _left[first].Z), PostHalf, PostHalf, railing);
                post = Stations[n];
            }

            if (!after)
                continue;
            foreach (var over in (ReadOnlySpan<double>)[RailingHigh * 0.5, RailingHigh])
                b.Beam(On(n, over), On(n + 1, over), MeshBuilder.Up, RailHalf, RailHalf, railing);
        }
    }
}
