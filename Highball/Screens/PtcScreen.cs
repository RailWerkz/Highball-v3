using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// The PTC's screen (I-ETMS, as the ES44AH's cab has it), drawn live on the cab ridden in's (VehicleMeshes.Ptc), laid out as our art
/// has it (ES44AH/CSX/Source/PTC/ptc_layout_4k.png: its pixels a quarter of the art's), from the engine ridden in looking ahead from
/// its cab:
///   the top: the time of day (the sky's clock), its speed, PTC's state, and its reporting mark and number;
///   the track strip: Behind to Ahead along the track (the way on as its turnouts are set), the cab a fifth of the way across under a
///   grey bar, its height as a filled profile, the train as a bar its own length on the line, every turnout on it (facing or
///   trailing: its two ways arrowed, the one it's set to lit) and the tracks off them beside the line (a siding's between its two
///   turnouts), where the train would stop braking now (a red line: SD ahead) and where the next target's zone begins (yellow dashes);
///   the speed limit along its top (Ptc.Read: lower for a lower limit), each lower one ahead than the train's under marked off in red;
///   SD and WD (Ptc.StoppingDistance, Ptc.WarningDistance: feet, or miles from a mile on);
///   the next target (that lower limit: how far ahead), and the message band telling of it; PTC's warning (braking in so many
///   seconds) or its penalty, where it's the PTC on the engine this player drives;
///   the softkeys along the bottom.
///   the mileposts along the profile's foot (each whole mile, from the milepost signs by the track: Ptc.Look.WholeMiles), and the
///   milepost the train's front is at and the track it's on (MILEPOST 349.6 on MAIN: the words the screen's own).
/// Signals and authority aren't drawn: there's nothing for them yet.
public static class PtcScreen
{
    /// How often it's drawn afresh (seconds).
    public const float Redraw = 0.25f;

    /// Its size in the layout's units (our art's pixels over four), and its image's pixels to a unit: drawn at twice the layout's size,
    /// so it's sharp in the cab (its text rasterized at that size).
    private static readonly int2 Size = new(1024, 768);
    private const float K = 2f;

    /// Its image's size (pixels).
    public static readonly int2 Pixels = new((int)(1024 * K), (int)(768 * K));

    /// A place in the layout's units, in the image's pixels.
    private static float2 P(float x, float y) => new(x * K, y * K);

    /// How far the strip shows behind the cab and ahead of it (metres: three quarters of a mile, three miles).
    private const double Behind = Ptc.Behind, Ahead = Ptc.Ahead;

    private static readonly Rgba Green = Rgba.Hex(0x169323), Cyan = Rgba.Hex(0x00F0F0), Ours = Rgba.Hex(0xF2E600), Rule = Rgba.Hex(0x232323),
        Band = Rgba.Hex(0x121212), KeyFill = Rgba.Hex(0x363636), KeyEdge = Rgba.Hex(0x585858), Dim = Rgba.Hex(0x6E6E6E),
        Alert = Rgba.Hex(0xF5EC00), Red = Rgba.Hex(0xE00000), Grey = Rgba.Hex(0x707070);

    /// Where the strip's parts are (pixels down): the profile's foot, its lowest and highest point's places, and the line.
    private const float ProfileFoot = 304.5f, ProfileLow = 272f, ProfileHigh = 172f, Line = 383f;

    /// Where each whole mile's tick under the profile ends, and its number's baseline (pixels down).
    private const float MileTick = 314.75f, MileBase = 330.25f;

    /// The least height the profile spans top to bottom (metres): flat track drawn flat.
    private const double LeastRise = 20.0;

    /// The speed limit line's place (pixels down) for the highest limit shown and the lowest place it's drawn at (a limit half that, or
    /// less); a lower limit's stretch marked off from its top to the strip's foot, a line across it at the limit line's lowest.
    private const float LimitTop = 130.4f, LimitLow = 168.75f, ZoneTop = 123.75f, ZoneFoot = 421.4f;

    /// Draws it for an engine (a train's car), looking ahead from its cab; its warning or penalty a PTC's (the one on the engine this
    /// player drives) where that's on this train.
    public static void Draw(ImDrawListPtr d, Railway railway, Sim.Train train, int car, Ptc? ptc)
    {
        var unit = train.Cars[car];
        var font = Style.Heavy;
        var look = Ptc.Read(railway, train, car);
        Frame(d, look.Next is not null);

        // (The top: the time, the speed, the state, the engine.)
        var hour = World.SkyClock.Now.SkyHour;
        var seconds = (int)(((double)hour * 3600.0 % 86400.0 + 86400.0) % 86400.0);
        Text(d, font, 29f, 17.75f, 89.75f, Rgba.White, $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}");
        var mph = (int)Math.Round(Math.Abs(train.Velocity[car]) * RailWerkz.Core.Settings.Units.MphPerMetrePerSecond);
        Text(d, font, 51f, 511.75f, 54f, Green, mph.ToString(System.Globalization.CultureInfo.InvariantCulture), Align.Right);
        Text(d, font, 21f, 526.25f, 53.5f, Green, "MPH");
        var mark = unit.Livery.Mark;
        Text(d, font, 19f, 847.5f, 51.25f, Rgba.White, mark.Length > 0 ? $"{mark} {unit.RoadNumber}" : unit.RoadNumber);
        Text(d, font, 32f, 847.5f, 92.25f, Rgba.White, "ACTIVE");

        // (The strip, from the cab: its own front, the way it faces.)
        var (ahead, behind) = (look.Ahead, look.Behind);
        Profile(d, railway, ahead, behind);
        var (from, to) = (behind.Count > 0 ? -behind[^1].End : 0.0, ahead.Count > 0 ? ahead[^1].End : 0.0);
        d.AddLine(P(X(from), Line), P(X(to), Line), Rgba.White, 3f * K);
        Limits(d, look);

        // (The grey bar the train's front is at, where it'd stop braking now, and where the next target's zone begins.)
        var head = X(look.Front);
        d.AddRectFilled(P(head - 15.36f, ZoneTop), P(head, ZoneFoot), Grey, 0f, ImDrawFlags.None);
        var v = Math.Abs(train.Velocity[car]);
        var sd = Ptc.StoppingDistance(v);
        var stop = X(look.Front + sd);
        if (stop <= Size.X)
            d.AddLine(P(stop, ZoneTop), P(stop, ZoneFoot), Red, 2.5f * K);
        if (look.Next is { } target && X(look.Front + target.Distance) is var zone && zone <= Size.X)
            Dashed(d, zone, ZoneTop, ZoneFoot, Ours, 2f, 7.68f, 6.4f);

        Tracks(d, railway, look, from, to);

        // (The train: its front and rear from the cab, along the way the cab faces.)
        var (bar0, bar1) = (Math.Max(X(look.Rear), 0f), Math.Min(X(look.Front), Size.X));
        if (bar1 > bar0)
            d.AddRectFilled(P(bar0, Line - 5f), P(bar1, Line + 5f), Ours, 0f, ImDrawFlags.None);

        // (The whole miles under the profile, and where the train's front is.)
        var c0 = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var (at, number) in look.WholeMiles(-Behind, Ahead))
        {
            var x = X(at);
            d.AddLine(P(x, ProfileFoot), P(x, MileTick), Rgba.White, 1f * K);
            Text(d, font, 23f, x, MileBase, Rgba.White, number.ToString(c0), Align.Center);
        }

        // (SD and WD, the milepost and track: their labels always there.)
        Text(d, font, 22f, 297f, 476.25f, Rgba.White, "SD:", Align.Right);
        Text(d, font, 22f, 297f, 509.5f, Rgba.White, "WD:", Align.Right);
        Text(d, font, 22f, 309.75f, 476.25f, Rgba.White, Distance(sd));
        if (Ptc.WarningDistance(look, v) is { } wd)
            Text(d, font, 22f, 309.75f, 509.5f, Rgba.White, Distance(wd));
        Text(d, font, 22f, 274.75f, 555.5f, Rgba.White, "MILEPOST");
        Text(d, font, 22f, 363.5f, 586.25f, Rgba.White, "on", Align.Center);
        if (look.MilepostAt(look.Front) is { } milepost)
            Text(d, font, 22f, 274.75f, 586.25f, Rgba.White, milepost.ToString("0.0", c0));
        if (look.Track is { } track)
            Text(d, font, 22f, 392.5f, 586.25f, Rgba.White, track.ToUpperInvariant());

        // (The next target, and the message band telling of it.)
        var c = System.Globalization.CultureInfo.InvariantCulture;
        Text(d, font, 22f, 495.75f, 571f, Rgba.White, "NEXT TARGET:");
        if (look.Next is { } next)
        {
            Text(d, font, 22f, 679.25f, 571f, Rgba.White, "SPEED");
            Text(d, font, 22f, 818f, 571f, Rgba.White, string.Create(c, $"{next.Mph:0.#} mph"));
            Text(d, font, 22f, 1010.75f, 571f, Rgba.White, string.Create(c, $"{Math.Round(next.Distance * 3.280839895):0} ft"), Align.Right);
            Text(d, font, 22f, 511.6f, 658f, Rgba.Black, string.Create(c, $"SPEED REDUCTION TO {next.Mph:0.#} MPH"), Align.Center);
        }

        // (PTC's warning, or its penalty.)
        if (ptc is { } on && on.TrainId == train.Id && (on.Penalty || on.Warning is not null))
        {
            d.AddRectFilled(P(233f, 64f), P(783.25f, 107f), Alert, 0f, ImDrawFlags.None);
            Text(d, font, 28.5f, 508.1f, 96.25f, Rgba.Black, on.Penalty ? "PENALTY BRAKE APPLIED" : string.Create(c, $"WARNING: BRAKING IN {on.Warning} SEC"),
                Align.Center);
        }
    }

    /// The speed limits along the strip's top: each at a height for how fast it is (the highest shown at the top, half that or less at
    /// the lowest), joined where one runs into the next; each lower one ahead of the train than the one it's under (or any, where it's
    /// under none) marked off in red, hatched, to the strip's foot, the line under it red.
    private static void Limits(ImDrawListPtr d, Ptc.Look look)
    {
        if (look.Limits.Count == 0)
            return;
        var top = look.Limits.Max(l => l.Mph);
        float Y(double mph) => LimitTop + (float)Math.Clamp(1.0 - mph / top, 0.0, 0.5) * 2f * (LimitLow - LimitTop);
        Ptc.Limit? last = null;
        foreach (var limit in look.Limits)
        {
            var (x0, x1) = (Math.Clamp(X(limit.Start), 0f, Size.X), Math.Clamp(X(limit.End), 0f, Size.X));
            if (limit.Start > look.Front && limit.Mph < (look.Current ?? double.MaxValue) && x1 > x0)
                Zone(d, x0, x1);
            if (x1 > x0)
                d.AddLine(P(x0, Y(limit.Mph)), P(x1, Y(limit.Mph)), Rgba.White, 2.5f * K);
            if (last is { } before && Math.Abs(before.End - limit.Start) < 1e-6 && x0 > 0f && x0 < Size.X)
                d.AddLine(P(x0, Y(before.Mph)), P(x0, Y(limit.Mph)), Rgba.White, 2.5f * K);
            last = limit;
        }
    }

    /// A lower limit's stretch (pixels across) marked off: outlined and hatched in red from the zone's top to the strip's foot, a line
    /// across it at the limit line's lowest, the line under it red.
    private static void Zone(ImDrawListPtr d, float x0, float x1)
    {
        const float every = 14f;
        d.PushClipRect(P(x0, ZoneTop), P(x1, ZoneFoot), true);
        for (var x = x0 - (ZoneFoot - ZoneTop); x < x1; x += every)
            d.AddLine(P(x, ZoneFoot), P(x + (ZoneFoot - ZoneTop), ZoneTop), Red, 1.25f * K);
        d.PopClipRect();
        d.AddLine(P(x0, Line), P(x1, Line), Red, 3f * K);
        d.AddRect(P(x0 + 0.75f, ZoneTop), P(x1 - 0.75f, ZoneFoot), Red, 0f, ImDrawFlags.None, 1.5f * K);
        d.AddLine(P(x0, LimitLow), P(x1, LimitLow), Red, 1.5f * K);
    }

    /// The layout's fixed parts: the rules either side of the track strip, the message band (lit, telling of something), the softkeys.
    private static void Frame(ImDrawListPtr d, bool telling)
    {
        d.AddRectFilled(P(0f, 0f), P(Size.X, Size.Y), Rgba.Black, 0f, ImDrawFlags.None);
        foreach (var y in (ReadOnlySpan<float>)[335.5f, 430f])
            d.AddRectFilled(P(0f, y - 0.625f), P(Size.X, y + 0.625f), Rule, 0f, ImDrawFlags.None);
        d.AddRectFilled(P(0f, 611.75f), P(Size.X, 688.75f), telling ? Alert : Band, 0f, ImDrawFlags.None);
        for (var k = 0; k < 8; k++)
        {
            var x = 3.75f + k * 127.5f;
            d.AddRectFilled(P(x, 695f), P(x + 123.75f, 764.25f), KeyFill, 0f, ImDrawFlags.None);
            d.AddRect(P(x + 0.75f, 695.75f), P(x + 123f, 763.5f), KeyEdge, 0f, ImDrawFlags.None, 1.5f * K);
        }
    }

    /// Text with its baseline at y, from x (or ending at it, or centred on it).
    private static void Text(ImDrawListPtr d, ImFontPtr font, float size, float x, float y, Rgba colour, string text, Align align = Align.Left) =>
        Canvas.Text(d, font, size * K, P(x, y) - new float2(0f, font.GetFontBaked(size * K, -1f).Ascent), colour, text, align);

    /// Where a place so far ahead of the cab is across the screen (metres; behind it, less than nought).
    private static float X(double metres) => (float)((metres + Behind) / (Behind + Ahead) * Size.X);


    /// The track's height along the strip, filled down to the profile's foot, its lowest and highest points as far apart as they are
    /// (at least LeastRise).
    private static void Profile(ImDrawListPtr d, Railway railway, List<Ptc.Step> ahead, List<Ptc.Step> behind)
    {
        const float every = 4f;
        var points = new List<(float X, double Height)>();
        for (var x = 0f; x <= Size.X; x += every)
        {
            var metres = x / Size.X * (Behind + Ahead) - Behind;
            var (steps, far) = metres < 0.0 ? (behind, -metres) : (ahead, metres);
            var k = steps.FindIndex(s => s.End >= far);
            if (k < 0)
                continue;
            var s = steps[k];
            points.Add((x, railway.ProfileOf(s.Leg.Segment).HeightAt(s.Leg.ShareAt(s.From + Math.Max(far - s.Start, 0.0)))));
        }

        if (points.Count < 2)
            return;
        var low = points.Min(p => p.Height);
        var rise = Math.Max(points.Max(p => p.Height) - low, LeastRise);
        var outline = new float2[points.Count + 2];
        for (var i = 0; i < points.Count; i++)
            outline[i] = P(points[i].X, ProfileLow - (float)((points[i].Height - low) / rise) * (ProfileLow - ProfileHigh));
        outline[^2] = P(points[^1].X, ProfileFoot);
        outline[^1] = P(points[0].X, ProfileFoot);
        d.AddConcavePolyFilled(outline, Cyan);
    }

    /// A distance as the screen gives it (metres): in feet, or in miles (to a tenth) from a mile on.
    private static string Distance(double metres)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var feet = metres * 3.280839895;
        return feet < 5280.0 ? string.Create(c, $"{Math.Round(feet):0} ft") : string.Create(c, $"{feet / 5280.0:0.0} mi");
    }

    /// A dashed line down the strip (pixels across; from and to, pixels down), its width, dashes and gaps (pixels).
    private static void Dashed(ImDrawListPtr d, float x, float y0, float y1, Rgba colour, float width, float dash, float gap)
    {
        for (var y = y0; y < y1; y += dash + gap)
            d.AddLine(P(x, y), P(x, Math.Min(y + dash, y1)), colour, width * K);
    }

    /// How long a turnout's way along the line is drawn, how far across and to the side its other way goes (to the tracks beside the
    /// line), and its arrows' heads (pixels).
    private const float Way = 22f, Splay = 17.9f, Beside = 15.4f, Head = 7f;

    /// A stretch of the line along the strip, the way the strip runs: its leg (that way), from and to (metres from the cab), and whether
    /// it runs to its leg's end (a node).
    private readonly record struct Run(Leg Leg, double Start, double End, bool AtEnd);

    /// Every turnout on the line (from the strip's start to its end, metres from the cab), facing or trailing, its two ways arrowed (the
    /// one it's set to lit), and the track off each beside the line, to its side: a siding's from its turnout to the one it comes back
    /// to the line by, any other's as far as it goes on (as its turnouts are set).
    private static void Tracks(ImDrawListPtr d, Railway railway, Ptc.Look look, double from, double to)
    {
        var runs = new List<Run>();
        for (var k = look.Behind.Count - 1; k >= 0; k--)
        {
            var s = look.Behind[k];
            runs.Add(new Run(s.Leg.Reversed, -s.End, -s.Start, s.From <= 1e-6));
        }

        foreach (var s in look.Ahead)
            runs.Add(new Run(s.Leg, s.Start, s.End, s.To >= s.Leg.Length - 1e-6));
        // (Where the line passes each node, metres from the cab.)
        var nodes = new Dictionary<int, double>();
        foreach (var r in runs)
            if (r.AtEnd)
                nodes[r.Leg.End.Id] = r.End;

        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var on = i + 1 < runs.Count ? runs[i + 1].Leg : railway.Onward(run.Leg, look: true);
            if (!run.AtEnd || on is not { } next)
                continue;
            // (Each way's lean: how far to the left of the line it's gone a little way on from the points.)
            var (at, way) = railway.Place(run.Leg, run.Leg.Length);
            double Lean(Leg branch)
            {
                var p = railway.Place(branch, Math.Min(15.0, branch.Length)).At;
                var (dx, dz) = (p.X - at.X, p.Z - at.Z);
                return dx * way.Z - dz * way.X;
            }

            var x = X(run.End);
            if (railway.Branches(run.Leg) is { Count: 2 } ways)
            {
                // (Facing: the other way on, and the track off it ahead.)
                var other = ways[0] == next ? ways[1] : ways[0];
                var side = Lean(other) - Lean(next) >= 0.0 ? -1f : 1f;
                var (walked, back) = Follow(railway, other, nodes, to - run.End, m => m > run.End + 1e-6);
                Side(d, x + Splay, back is { } b ? X(b) - Splay : X(run.End + walked), side);
                Turnout(d, x, 1f, side, railway.Onward(run.Leg, look: true) == next);
            }
            else if (railway.Branches(next.Reversed) is { Count: 2 } backs)
            {
                // (Trailing: the other way back, and the track off it behind, unless it's a siding drawn from its other end.)
                var other = backs[0] == run.Leg.Reversed ? backs[1] : backs[0];
                var side = Lean(other) - Lean(run.Leg.Reversed) >= 0.0 ? -1f : 1f;
                var (walked, back) = Follow(railway, other, nodes, run.End - from, m => m < run.End - 1e-6);
                if (back is null)
                    Side(d, X(run.End - walked), x - Splay, side);
                Turnout(d, x, -1f, side, railway.Onward(next.Reversed, look: true) == run.Leg.Reversed);
            }
        }
    }

    /// How far a track off the line goes on from a turnout (as its turnouts are set, so far at most: metres), and where it comes back
    /// to the line (metres from the cab), if it does at a node of the line's the test lets.
    private static (double Walked, double? Back) Follow(Railway railway, Leg leg, Dictionary<int, double> nodes, double reach, Func<double, bool> lets)
    {
        var steps = Ptc.Walk(railway, leg, 0.0, Math.Max(reach, 0.0));
        foreach (var s in steps)
            if (s.To >= s.Leg.Length - 1e-6 && nodes.TryGetValue(s.Leg.End.Id, out var m) && lets(m))
                return (s.End, m);
        return (steps.Count > 0 ? steps[^1].End : 0.0, null);
    }

    /// A track beside the line (pixels across, from and to), to its side (up, less than nought).
    private static void Side(ImDrawListPtr d, float x0, float x1, float side)
    {
        (x0, x1) = (Math.Max(x0, 0f), Math.Min(x1, Size.X));
        if (x1 > x0)
            d.AddLine(P(x0, Line + side * Beside), P(x1, Line + side * Beside), Rgba.White, 2.5f * K);
    }

    /// A turnout's points on the line (pixels across), its ways going on from them the way given (ahead, more than nought: facing),
    /// along the line and off to its side, each arrowed: the one it's set to lit, the other dim.
    private static void Turnout(ImDrawListPtr d, float x, float way, float side, bool alongSet)
    {
        if (x < 0f || x > Size.X)
            return;
        var start = P(x, Line);
        var along = P(x + way * Way, Line);
        var off = P(x + way * Splay, Line + side * Beside);
        var (lit, dim) = alongSet ? (along, off) : (off, along);
        Arrow(d, start, dim, Dim);
        Arrow(d, start, lit, Rgba.White);
    }

    /// A line from one place to another (the image's pixels), an arrow's head at its end.
    private static void Arrow(ImDrawListPtr d, float2 start, float2 end, Rgba colour)
    {
        d.AddLine(start, end, colour, 2.5f * K);
        var length = MathF.Sqrt((end.X - start.X) * (end.X - start.X) + (end.Y - start.Y) * (end.Y - start.Y));
        var dir = (end - start) / length;
        var normal = new float2(-dir.Y, dir.X);
        var head = Head * K;
        d.AddTriangleFilled(end + dir * head * 0.5f, end - dir * head + normal * head * 0.7f, end - dir * head - normal * head * 0.7f, colour);
    }
}
