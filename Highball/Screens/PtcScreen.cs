using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// The PTC's screen (I-ETMS, as the ES44AH's cab has it), drawn live on the cab ridden in's (VehicleMeshes.Ptc), from the engine ridden
/// in looking ahead from its cab. Every page is in the one frame: the speed, the line under it (the limit the train's under, or PTC's
/// warning), the time of day (the sky's, on the clock kept where it is), PTC's state and the engine's mark and number; the message band, while there's one; and
/// the eight keys (Ptc.Keys: blue, or green where one changes between the map's pages of them). Not on the engine this player drives, it's
/// cut out; its engine's control power off, it's dark.
///   the map: the track strip, Behind to Ahead along the track (behind, the way the train came; on, as its turnouts are set), the cab a
///   fifth of the way across: its curves along a line at the top, its height as a filled profile with the train on it, the train's
///   length under a grey box, the track laid out along it as the dispatch board has it (Lay: PtcLayout): the tracks beside our line
///   grey, each in its row of the board; each turnout's leg white from its points to the track it leads to, an arrow at its end (set against the train, red
///   and flashing); our line over them (green as far as the train has its way, a red bar where that ends, grey on), moving between
///   lanes only along a leg it takes; each signal over its track pointing the way it governs, the aspect change point ahead marked
///   (ACP); the grade crossings (cyan ticks), the named places,
///   where the train would stop braking now and where it would be warned from (a red line and a yellow: SD and WD ahead); each lower
///   limit ahead than the train's under a red bar over the line (one of nothing, hatched red); the mileposts along the profile's foot
///   (each whole mile, from the milepost signs by the track: Ptc.Look.WholeMiles); under it SD and WD (feet, or miles from a mile on),
///   the milepost
///   the train's front is at and what track it's on, and the next target (that lower limit);
///   its distances blank, and it grey and hatched over, while it's not enforcing; not yet told which track it's on, no map;
///   the consist: what the crew have the train as; and the pages it's started up through (PtcPage).
///   its signals (Ptc.See), a mast each on the side of its track it stands and a head lit as it shows, a control point's marked; past one at restricted speed, the line yellow and hatched about; past one at stop,
///   red and hatched; backing up, a red fence where its block ends.
///   the dispatcher's orders: the line yellow over a slow order, and a red bar over the line at a work zone; past the end of its
///   authority, red and hatched.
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

    /// How far the strip shows behind the cab and ahead of it (metres: a mile and a quarter, five miles).
    private const double Behind = Ptc.Behind, Ahead = Ptc.Ahead;

    private static readonly Rgba Cyan = Rgba.Hex(0x00F0F0), Ours = Rgba.Hex(0xF2E600), Green = Rgba.Hex(0x169323), Idle = Rgba.Hex(0xB0B0B0), Rule = Rgba.Hex(0x232323),
        KeyDark = Rgba.Hex(0x2B2B2B),
        Alert = Rgba.Hex(0xF5EC00), Orange = Rgba.Hex(0xFF8C00), Red = Rgba.Hex(0xE00000), Grey = Rgba.Hex(0x707070), Beyond = Rgba.Hex(0x8C8C8C),
        KeyLit = Rgba.Hex(0x0C12F0), KeyMain = Rgba.Hex(0x0B6B0B);

    /// Where the strip's parts are (pixels down): the profile's foot, its lowest and highest point's places, and the line.
    private const float ProfileFoot = 304.5f, ProfileLow = 272f, ProfileHigh = 172f, Line = 383f;

    /// Where each whole mile's tick under the profile ends, and its number's baseline (pixels down).
    private const float MileTick = 314.75f, MileBase = 330.25f;

    /// The least height the profile spans top to bottom (metres): flat track drawn flat.
    private const double LeastRise = 20.0;

    /// Where the train's box, its stopping lines and the hatching run from and to (pixels down), and the line its curves are drawn on.
    private const float ZoneTop = 123.75f, ZoneFoot = 421.4f, CurveLine = 139f;

    private static readonly System.Globalization.CultureInfo C = System.Globalization.CultureInfo.InvariantCulture;

    /// Draws it for an engine (a train's car), looking ahead from its cab; where it's got to, its warning or penalty and how bright it is a
    /// PTC's (the one on the engine this player drives) where that's this engine.
    public static void Draw(ImDrawListPtr d, Railway railway, Sim.Train train, int car, Ptc? ptc)
    {
        var unit = train.Cars[car];
        var font = Style.Screen;
        var on = ptc is not null && ptc.TrainId == train.Id && car == train.LeadUnit ? ptc : null;
        Frame(d, on?.Keys ?? []);
        if (unit.Systems is { ControlPowered: false })
        {
            d.AddRectFilled(P(0f, 0f), P(Size.X, Size.Y), Rgba.Black, 0f, ImDrawFlags.None);
            return;
        }

        var state = on?.State ?? PtcState.CutOut;
        if (state == PtcState.SelfTest)
        {
            Text(d, font, 90f, 512f, 370f, Rgba.White, "I-ETMS", Align.Center);
            Text(d, font, 34f, 512f, 470f, Rgba.White, "SELF TEST", Align.Center);
            Dim(d, on);
            return;
        }

        var page = on?.Page ?? PtcPage.Map;
        var active = state == PtcState.Active;
        var look = on?.Last ?? Ptc.Read(railway, train, car);

        // (The top: the time, once it's initialized and not over a list; the speed, the state, the engine.)
        if (state is PtcState.Disengaged or PtcState.Active && page is not (PtcPage.Track or PtcPage.TrackConfirm) || state == PtcState.Restricted && on is { Located: true })
        {
            var now = World.SkyClock.Now;
            if (look.Ahead.Count > 0)
            {
                var at = railway.Place(look.Ahead[0].Leg, look.Ahead[0].From).At;
                var (latitude, longitude) = Tiles.Inverse(at.X, -at.Z);
                var (letter, zone) = LocalTime.RailroadClock(latitude, longitude);
                Text(d, font, 30f, 17.75f, 104f, Rgba.White, $"{LocalTime.At(now, zone).ToString("HH:mm:ss", C)} {letter}T");
            }
        }

        var mph = (int)Math.Round(Math.Abs(train.Velocity[car]) * RailWerkz.Core.Settings.Units.MphPerMetrePerSecond);
        Text(d, font, 56f, 531f, 56f, state == PtcState.CutOut && mph > 0 ? Green : Rgba.White, mph.ToString(C), Align.Right);
        Text(d, font, 28f, 552f, 56f, Rgba.White, "MPH");
        Text(d, font, 21f, 903f, 68f, Rgba.White, Ptc.NameOf(unit), Align.Center);
        Text(d, font, 30f, 903f, 104f, Rgba.White, state switch
        {
            PtcState.CutOut => "CUT OUT",
            PtcState.Initializing => "INITIALIZING",
            PtcState.Disengaged => "DISENGAGED",
            PtcState.Restricted => "RESTRICTED",
            _ => "ACTIVE",
        }, Align.Center);

        // (The line under the speed: the most it may do, or PTC's warning, or its penalty.)
        if (on is not null && (on.Penalty || on.Approach is not null || on.Warning is not null || on.OverSpeed))
        {
            var approach = !on.Penalty && on.Approach is not null;
            d.AddRectFilled(P(233f, 70f), P(783.25f, 112f), approach ? Orange : Alert, 0f, ImDrawFlags.None);
            Text(d, font, 28.5f, 508.1f, 101.5f, Rgba.Black, on.Penalty ? "PENALTY BRAKE APPLIED"
                : approach ? string.Create(C, $"EMERGENCY BRAKING IN {on.Approach} FEET")
                : on.Warning is { } seconds ? string.Create(C, $"WARNING: BRAKING IN {seconds} SEC") : "WARNING: OVERSPEED", Align.Center);
            if (!on.Penalty && on.Warning is not null && on.WarnedMph > 0.0)
                Band(d, font, string.Create(C, $"SPEED REDUCTION TO {on.WarnedMph:0.#} MPH"), Alert);
            else if (!on.Penalty && on.Warning is null && on.OverSpeed && (state == PtcState.Restricted || look.Restricted || look.Reversing))
                Band(d, font, "MAXIMUM SPEED IS RESTRICTED SPEED", Alert);
            else if (!on.Penalty && on.Warning is null && on.OverSpeed && look.Current is { } most)
                Band(d, font, string.Create(C, $"MAXIMUM SPEED IS {most:0.#} MPH"), Alert);
        }
        else
            Text(d, font, 30f, 512f, 104f, Rgba.White, state == PtcState.Restricted || active && (look.Restricted || look.Reversing) ? "MAX SPEED RST SPD" : active && look.Current is { } limit ? string.Create(C, $"MAX SPEED {limit:0.#} MPH") : "**********", Align.Center);

        switch (page)
        {
            case PtcPage.Railroads or PtcPage.Logon when on is not null:
                List(d, "RAILROAD SELECTION", [.. on.Rows.Select(r => on.Picked(r) ? $"{r}\t***SELECTED***" : r)], on.Row, [14f, 100f]);
                break;
            case PtcPage.Directives when on is not null:
                List(d, "MANDATORY DIRECTIVES", on.Directives, -1, [14f, 300f, 620f]);
                break;
            case PtcPage.TrainId when on is not null:
                List(d, "TRAIN ID SELECTION", on.Rows, on.Row, [14f]);
                break;
            case PtcPage.Track when on is not null:
                List(d, "CURRENT TRACK SELECTION", on.Rows, on.Row, [14f, 456f, 900f]);
                break;
            case PtcPage.WaitConfiguration:
                Wait(d, font, "SYSTEM CONFIGURATION");
                break;
            case PtcPage.WaitVerification:
                Wait(d, font, "VERIFICATION");
                break;
            case PtcPage.Terms:
                Terms(d, font);
                break;
            case PtcPage.EmployeeId when on is not null:
                Typing(d, font, "PLEASE ENTER YOUR EMPLOYEE ID", on, false);
                break;
            case PtcPage.Pin when on is not null:
                Typing(d, font, "PLEASE ENTER YOUR EMPLOYEE PIN", on, true);
                break;
            case PtcPage.Clearance when on is not null:
                Typing(d, font, $"PLEASE ENTER YOUR CLEARANCE NUMBER FOR {on.Railroad}", on, false);
                break;
            case PtcPage.Number when on is not null:
                Typing(d, font, on.Asking, on, false);
                break;
            case PtcPage.Accept or PtcPage.Modify or PtcPage.Consist when on?.Consist is { } consist:
                Consist(d, font, consist);
                break;
            case PtcPage.Locos or PtcPage.Loco when on?.Consist is { } consist:
                Locos(d, font, consist, on);
                break;
            case PtcPage.DepartBegin or PtcPage.DepartTest or PtcPage.DepartHeard when on is not null:
                Depart(d, font, on);
                break;
            default:
                if (on is { Located: true })
                    Map(d, font, railway, look with { Track = on.OnTrack }, active, on.Stopping, on.Warned, on.Map);
                else
                {
                    Text(d, Style.Regular, 40f, 512f, 272f, Rgba.White, "MAP NOT AVAILABLE", Align.Center);
                    Under(d, font, null, null, null, false);
                }

                // (What's to be seen to, along the band's top.)
                var flag = 0;
                foreach (var (up, name) in ((bool, string)[])[(on is { DepartNeeded: true }, "DEPART"), (on is { Parked: true }, "PARK"), (on is { Unlinked: true }, "SYNC"), (on is { Unlinked: true }, "NON COMM")])
                    if (up)
                    {
                        var x = 4f + 132f * flag++;
                        d.AddRectFilled(P(x, 588f), P(x + 128f, 608f), Ours, 0f, ImDrawFlags.None);
                        Text(d, font, 19f, x + 64f, 604f, Rgba.Black, name, Align.Center);
                    }

                break;
        }

        if (on?.Prompt is { Length: > 0 } asks)
            Band(d, font, asks, page is PtcPage.Degraded or PtcPage.Sync ? Alert : Asking);
        Dim(d, on);
    }

    private static readonly Rgba Asking = Rgba.Hex(0x00FFFF);

    /// Its brightness, over it all.
    private static void Dim(ImDrawListPtr d, Ptc? on)
    {
        if (on is { Brightness: < 1f })
            d.AddRectFilled(P(0f, 0f), P(Size.X, Size.Y), Rgba.Black.WithAlpha(1f - on.Brightness), 0f, ImDrawFlags.None);
    }

    /// The map page: the track strip, and what's under it.
    private static void Map(ImDrawListPtr d, ImFontPtr font, Railway railway, Ptc.Look look, bool active, double? sd, double? wd, PtcLayout.Memory memory)
    {
        foreach (var y in (ReadOnlySpan<float>)[335.5f, 430f])
            d.AddRectFilled(P(0f, y - 0.625f), P(Size.X, y + 0.625f), Rule, 0f, ImDrawFlags.None);

        // (The strip, from the cab: its own front, the way it faces.)
        var heights = Profile(d, railway, look, active ? Cyan : Idle);
        var map = Lay(railway, look, memory);
        var (from, to) = (map.From, map.To);
        var route = new Route(map);
        var flash = System.Environment.TickCount64 / 500 % 2 == 0;
        Tracks(d, map, flash);
        var held = Math.Clamp(X(route.Held), X(from), X(to));
        route.Draw(d, X(from), held, active ? Green : Beyond, 3f * K);
        route.Draw(d, held, X(to), Beyond, 3f * K);
        Curves(d, look, X(from), X(to));
        if (active)
        {
            Limits(d, look, map, route);
            if (double.IsFinite(route.Held) && X(route.Held) is >= 0f and var bar && bar <= Size.X)
                d.AddLine(P(bar, route.Y(bar) - 10f), P(bar, route.Y(bar) + 10f), Red, 3f * K);
        }

        // (Backing up: the fence at its block's end.)
        if (active && look is { Reversing: true, Fence: { } fence } && X(fence.Distance) is >= 0f and var end)
            d.AddLine(P(end, ZoneTop), P(end, ZoneFoot), Red, 5f * K);

        // (The train: a grey box over its length, and it on the profile; then where it'd stop braking now, and where it'd be warned.)
        var (rear, head) = (X(look.Rear), X(look.Front));
        d.AddRectFilled(P(Math.Min(rear, head - 4f), ZoneTop), P(head, ZoneFoot), Grey.WithAlpha(0.6f), 0f, ImDrawFlags.None);
        Train(d, heights, Math.Max(Math.Min(rear, head - 4f), 0f), Math.Min(head, Size.X));
        if (active)
            foreach (var (away, colour) in ((double?, Rgba)[])[(wd, Ours), (sd, Red)])
                if (away is { } metres && X(look.Reversing ? look.Rear - metres : look.Front + metres) is >= 0f and var x && x <= Size.X)
                    d.AddLine(P(x, ZoneTop), P(x, ZoneFoot), colour, 2.5f * K);

        // (The signals: each over its track, pointing the way it governs; the next of ours ahead, where its aspect changes, marked.)
        foreach (var mast in map.Masts)
            if (X(mast.At) is >= 0f and var x && x <= Size.X && Math.Abs(mast.Lane) <= Shown)
                Mast(d, x, mast.Lane, mast.Way);
        if (map.Label is var (_, marked, lane, dx, dy, label))
            Text(d, font, PtcLayout.LabelSize, X(marked) + dx, Line + Beside * lane + dy, Rgba.White, label);

        // (A switch to see to that isn't set against the train (one that is is red at its points): flashing.)
        if (active && flash)
            foreach (var stop in look.Stops)
                if (stop.Kind == TargetKind.Switch && !map.Turns.Exists(t => t.Against && t.Junction == stop.Id) && X(stop.Distance) is >= 0f and var x && x <= Size.X)
                    d.AddCircleFilled(P(x, route.Y(x)), 7f * K, Ours);

        // (The grade crossings, and the named places.)
        foreach (var at in look.Crossings)
            if (X(at) is >= 0f and var x && x <= Size.X)
                d.AddLine(P(x, route.Y(x) - 9f), P(x, route.Y(x) + 9f), Cyan, 2f * K);
        foreach (var (at, name) in look.Places)
            if (X(at) is >= 0f and var x && x <= Size.X)
                Text(d, font, 19f, x, 417f, Rgba.White, name, Align.Center);

        // (Not enforcing: greyed over.)
        if (!active)
            Hatch(d, 0f, Size.X, Grey);

        // (The whole miles under the profile.)
        foreach (var (at, number) in look.WholeMiles(-Behind, Ahead))
        {
            var x = X(at);
            d.AddLine(P(x, ProfileFoot), P(x, MileTick), Rgba.White, 1f * K);
            Text(d, font, 23f, x, MileBase + 1.5f, Rgba.White, number.ToString(C), Align.Center);
        }

        Under(d, font, look, sd, wd, active);
    }

    /// Under the map: SD and WD, where the train's front is, and the next target (none, where the way's known that far); what isn't known,
    /// or isn't watched while it's not enforcing, blank.
    private static void Under(ImDrawListPtr d, ImFontPtr font, Ptc.Look? look, double? sd, double? wd, bool active)
    {
        Text(d, font, 24f, 302f, 466f, Rgba.White, "SD:", Align.Right);
        Text(d, font, 24f, 302f, 498f, Rgba.White, "WD:", Align.Right);
        Text(d, font, 24f, 316f, 466f, Rgba.White, active && sd is { } stops ? Distance(stops) : "**** ft");
        Text(d, font, 24f, 316f, 498f, Rgba.White, active && wd is { } warns ? Distance(warns) : "**** ft");
        Text(d, font, 24f, 252f, 546f, Rgba.White, "MILEPOST:");
        var milepost = look?.MilepostAt(look.Front) is { } post ? post.ToString("0.0", C) : "***.*";
        Text(d, font, 28f, 252f, 584f, Rgba.White, $"{milepost} on {look?.Track?.ToUpperInvariant() ?? "*****"}");
        Text(d, font, 24f, 516f, 546f, Rgba.White, !active || look is null ? "NEXT TARGET:" : look.Next is { } to ? "NEXT TARGET: " + (to.Kind switch { TargetKind.Stop => "STOP", TargetKind.Switch => "SWITCH", TargetKind.Authority => "AUTH", TargetKind.WorkZone => "WORK ZONE", TargetKind.Directive => "DIRECTIVE", _ => "SPEED" })
            : look.Known ? "NEXT TARGET: NONE WITHIN 6 MILES" : "NEXT TARGET:");
        if (active && look?.Next is { } next)
        {
            Text(d, font, 24f, 902f, 546f, Rgba.White, string.Create(C, $"{next.Mph:0.#} mph"), Align.Right);
            Text(d, font, 24f, 1010f, 546f, Rgba.White, Distance(next.Distance), Align.Right);
        }
    }

    /// The consist page: what the crew have the train as, each line its name up to its colon and what it is after; what's missing or can't
    /// be, starred (a number's in a box).
    private static void Consist(ImDrawListPtr d, ImFontPtr font, PtcConsist consist)
    {
        var y = 162f;
        // (A number ends where what it's of starts; words start at their own column.)
        void Row(string name, string value, string? after = null, bool right = true)
        {
            Text(d, font, 25f, 500f, y, Rgba.White, name + ":", Align.Right);
            if (after is null)
                Text(d, font, 25f, 518f, y, Rgba.White, right ? value : "******");
            else
            {
                Text(d, font, 25f, 630f, y, Rgba.White, right ? value : "******", Align.Right);
                Text(d, font, 25f, 646f, y, Rgba.White, after);
                if (!right)
                    d.AddRect(P(540f, y - 27f), P(638f, y + 7f), Asking, 0f, ImDrawFlags.None, 3f * K);
            }

            y += 38f;
        }

        Row("TRAIN TYPE", consist.Type);
        Row("LEAD LOCOMOTIVE ORIENTATION", consist.OrientationKnown ? consist.Locos[0].Orientation : "", right: consist.OrientationKnown);
        Row("LOCOMOTIVE COUNT", consist.Locos.Count.ToString(C), consist.Dp);
        Row("TRAILING TONNAGE", consist.Tons.ToString(C), "TONS (CARS ONLY)", consist.TonsRight);
        Row("OPERATIVE BRAKE COUNT", consist.Brakes.ToString(C), "", consist.BrakesRight);
        Row("AXLE COUNT", consist.Axles.ToString(C), "(CARS ONLY)", consist.AxlesRight);
        Row("TOTAL LENGTH", consist.Length.ToString(C), "FT", consist.LengthRight);
        Row("LOADED CAR COUNT", consist.Loaded.ToString(C), "(CARS ONLY)");
        Row("EMPTY CAR COUNT", consist.Empty.ToString(C), "");
        Row("EQUIPMENT SPEED RESTRICTION", consist.Speed > 0 ? consist.Speed.ToString(C) : "--", "MPH");
        Row("TOTAL BRAKING FORCE", "CALCULATED ONBOARD");
    }

    /// A list: its title in a white bar, and its rows in a box, the one picked out barred; each row's parts (tabs between) at their places.
    private static void List(ImDrawListPtr d, string title, List<string> rows, int picked, float[] columns)
    {
        d.AddRectFilled(P(8f, 150f), P(1016f, 187f), Rgba.White, 0f, ImDrawFlags.None);
        Text(d, Style.Screen, 24f, 16f, 177f, Rgba.Black, title);
        d.AddRect(P(8f, 194f), P(1016f, 602f), Rgba.White, 0f, ImDrawFlags.None, 2f * K);
        const float step = 28f;
        for (var k = 0; k < rows.Count && k < 14; k++)
        {
            var y = 199f + k * step;
            if (k == picked)
                d.AddRectFilled(P(11f, y), P(1013f, y + step), Asking, 0f, ImDrawFlags.None);
            var parts = rows[k].Split('\t');
            for (var i = 0; i < parts.Length; i++)
                Text(d, Style.MonoBold, 24f, columns[Math.Min(i, columns.Length - 1)], y + 21f, k == picked ? Rgba.Black : Rgba.White, parts[i]);
        }
    }

    private static void Wait(ImDrawListPtr d, ImFontPtr font, string what)
    {
        d.AddRect(P(252f, 260f), P(766f, 420f), Rgba.White, 0f, ImDrawFlags.None, 3f * K);
        Text(d, font, 30f, 509f, 334f, Rgba.White, "PLEASE WAIT FOR", Align.Center);
        Text(d, font, 30f, 509f, 368f, Rgba.White, what, Align.Center);
    }

    private static void Terms(ImDrawListPtr d, ImFontPtr font)
    {
        var y = 470f;
        foreach (var line in (string[])["This system is for authorized use only. Its use may be monitored and",
                     "recorded. Anyone using it agrees to this. Using it without authority, or", "beyond what you have been given, may lead to discipline or prosecution."])
        {
            Text(d, font, 22f, 24f, y, Rgba.White, line);
            y += 27f;
        }
    }

    /// Figures being typed: what for, and a box each, the next one's white; hidden, all but that one stars.
    private static void Typing(ImDrawListPtr d, ImFontPtr font, string what, Ptc on, bool hidden)
    {
        Text(d, font, 25f, 18f, 431f, Rgba.White, what);
        for (var k = 0; k < on.Digits.Length; k++)
        {
            var x = 18f + k * 128f;
            Box(d, font, x, 86f, k == on.Digit, hidden && k != on.Digit ? "*" : on.Digits[k].ToString(C), 58f);
        }
    }

    private static void Box(ImDrawListPtr d, ImFontPtr font, float x, float width, bool lit, string text, float size)
    {
        if (lit)
            d.AddRectFilled(P(x, 455f), P(x + width, 545f), Rgba.White, 0f, ImDrawFlags.None);
        else
            d.AddRect(P(x, 455f), P(x + width, 545f), Rgba.White, 0f, ImDrawFlags.None, 2.5f * K);
        Text(d, font, size, x + width * 0.5f, 500f + size * 0.36f, lit ? Rgba.Black : Rgba.White, text, Align.Center);
    }

    /// The consist's engines, the one picked out barred; and (one being changed) its boxes, each over the key that steps it.
    private static void Locos(ImDrawListPtr d, ImFontPtr font, PtcConsist consist, Ptc on)
    {
        float[] columns = [25f, 240f, 400f, 540f];
        for (var k = 0; k < 4; k++)
            Text(d, font, 25f, columns[k], 158f, Rgba.White, ((string[])["LOCOMOTIVE", "POSITION", "STATUS", "ORIENTATION"])[k]);
        for (var k = 0; k < consist.Locos.Count && k < 8; k++)
        {
            var loco = consist.Locos[k];
            var (y, lit) = (200f + k * 34f, k == on.Row);
            if (lit)
                d.AddRectFilled(P(20f, y - 24f), P(720f, y + 6f), Asking, 0f, ImDrawFlags.None);
            string[] parts = [loco.Name, loco.Position.ToString(C), loco.Running ? "RUN" : "ISOLATE", k == 0 ? loco.Orientation : ""];
            for (var i = 0; i < 4; i++)
                Text(d, font, 25f, columns[i], y, lit ? Rgba.Black : Rgba.White, parts[i]);
        }

        if (on.Page != PtcPage.Loco || on.Changing is not { } now)
            return;
        float At(int key) => 3.75f + (key - 1) * 127.5f;
        if (on.Row == 0)
            Box(d, font, At(4), 123.75f, false, now.Orientation, 20f);
        Box(d, font, At(5), 123.75f, false, now.Running ? "RUN" : "ISOLATE", 22f);
        Text(d, font, 24f, At(7) + 62f, 445f, Rgba.White, "POSITION", Align.Center);
        for (var k = 0; k < 3; k++)
            Box(d, font, At(6 + k) + 19f, 86f, false, (now.Position / (k == 0 ? 100 : k == 1 ? 10 : 1) % 10).ToString(C), 58f);
    }

    /// The departure test: the last one, before it's begun; then how it's going.
    private static void Depart(ImDrawListPtr d, ImFontPtr font, Ptc on)
    {
        if (on.Page == PtcPage.DepartBegin)
        {
            var test = on.LastTest;
            static string Degrees(double at, char plus, char minus)
            {
                var seconds = Math.Abs(at) * 3600.0;
                return string.Create(C, $"{(int)(seconds / 3600.0)}° {(int)(seconds / 60.0) % 60}' {seconds % 60.0:0.00}\" {(at < 0.0 ? minus : plus)}");
            }

            var y = 165f;
            foreach (var line in (string[])[
                         "LAST DEPARTURE TEST PERFORMED:  " + (test is null ? "NONE" : test.At.ToString("MM-dd-yyyy @ HH:mm:ss", C)),
                         test is null ? "LATITUDE:          LONGITUDE:" : $"LATITUDE:  {Degrees(test.Latitude, 'N', 'S')}     LONGITUDE:  {Degrees(test.Longitude, 'E', 'W')}",
                         "LOCATION:  " + test?.Location,
                         "EMPLOYEE ID:  " + test?.Employee,
                         "STATUS:  " + (test is null ? "" : test.Passed ? "PASSED" : "FAILED")])
            {
                Text(d, font, 25f, 22f, y, Rgba.White, line);
                y += 34f;
            }

            return;
        }

        var passed = on.Page == PtcPage.DepartHeard;
        Text(d, font, 28f, 512f, 175f, Rgba.White, "DEPARTURE TEST", Align.Center);
        (string, string)[] rows = [("SOFTWARE VERSION [6.3.13.7]", "VERIFIED"), ("SOFTWARE MODULES", "VERIFIED"),
            ("CURRENT BPP", string.Create(C, $"{on.Pipe:0} PSI")), ("BRAKE APPLICATION", passed ? "PASSED" : "IN PROGRESS...")];
        for (var k = 0; k < rows.Length; k++)
        {
            Text(d, font, 25f, 506f, 235f + k * 40f, Rgba.White, rows[k].Item1 + ":", Align.Right);
            Text(d, font, 25f, 518f, 235f + k * 40f, Rgba.White, rows[k].Item2);
        }

        Text(d, font, 28f, 512f, 475f, Rgba.White, passed ? "BRAKE TEST SUCCESSFULLY COMPLETED" : string.Create(C, $"INITIAL BPP {on.PipeAtFirst:0} PSI"), Align.Center);
    }

    /// The dispatcher's orders: the line yellow over a slow order. What the signals hold the train to: restricted speed, the line yellow
    /// and hatched about; a stop, red and hatched on from it. Each lower limit ahead of the train than the one it's under (or any, where
    /// it's under none), and each work zone: a red bar over the line, white ticks down to it at its ends (PtcLayout.Bars); a limit of
    /// nothing, marked off in red, hatched, the line under it red.
    private static void Limits(ImDrawListPtr d, Ptc.Look look, PtcLayout map, Route route)
    {
        foreach (var (start, end, order) in look.Orders)
        {
            var (x0, x1) = (Math.Clamp(X(start), 0f, Size.X), Math.Clamp(X(end), 0f, Size.X));
            if (order.Kind == OrderKind.Slow && x1 > x0)
                route.Draw(d, x0, x1, Ours, 3f * K);
        }

        foreach (var (start, end) in look.Slow)
        {
            var (x0, x1) = (Math.Clamp(X(start), 0f, Size.X), Math.Clamp(X(end), 0f, Size.X));
            if (x1 <= x0)
                continue;
            var (top, foot) = route.Span(x0, x1);
            Hatch(d, x0, x1, Ours, top - 23f, foot + 23f);
            route.Draw(d, x0, x1, Ours, 3f * K);
        }

        if (!look.Reversing && look.Stops.Find(s => s.Kind is TargetKind.Stop or TargetKind.Authority) is { Kind: TargetKind.Stop or TargetKind.Authority } stop && X(stop.Distance + Ptc.StopShort) is var from && from < Size.X)
        {
            Hatch(d, Math.Max(from, 0f), Size.X, Red);
            route.Draw(d, Math.Max(from, 0f), look.Ahead.Count > 0 ? Math.Min(X(look.Ahead[^1].End), Size.X) : Size.X, Red, 3f * K);
        }

        foreach (var limit in look.Limits)
        {
            var (x0, x1) = (Math.Clamp(X(limit.Start), 0f, Size.X), Math.Clamp(X(limit.End), 0f, Size.X));
            if (limit.Start <= look.Front || limit.Mph >= (look.Current ?? double.MaxValue) || x1 <= x0 || limit.Restricted || limit.Mph > 0.0)
                continue;
            Hatch(d, x0, x1, Red);
            route.Draw(d, x0, x1, Red, 3f * K);
        }

        foreach (var (start, end) in map.Bars)
            if (Math.Clamp(X(start), 0f, Size.X) is var x0 && Math.Clamp(X(end), 0f, Size.X) is var x1 && x1 > x0)
                Bar(d, route, x0, x1);
    }

    /// A stretch of the strip (pixels across) outlined and hatched.
    private static void Hatch(ImDrawListPtr d, float x0, float x1, Rgba colour, float top = ZoneTop, float foot = ZoneFoot)
    {
        const float every = 14f;
        d.PushClipRect(P(x0, top), P(x1, foot), true);
        for (var x = x0 - (foot - top); x < x1; x += every)
            d.AddLine(P(x, foot), P(x + (foot - top), top), colour, 1.25f * K);
        d.PopClipRect();
        d.AddRect(P(x0 + 0.75f, top), P(x1 - 0.75f, foot), colour, 0f, ImDrawFlags.None, 1.5f * K);
    }

    /// The track's curves along a line over the profile: a block on it through each, up for one to the left and down for one to the
    /// right, the sharper the deeper (a pixel for each CurveStep degrees, CurveMost at most; under CurveLeast, straight).
    private static void Curves(ImDrawListPtr d, Ptc.Look look, float x0, float x1)
    {
        const float every = 2f;
        d.AddLine(P(x0, CurveLine), P(x1, CurveLine), Rgba.White, 1.5f * K);
        for (var x = x0; x < x1; x += every)
        {
            if (At(look, x + every * 0.5f) is not var (leg, along))
                continue;
            var degrees = leg.Segment.Part.CurvatureAt(leg.ShareAt(along)) * DegreeRadius * (leg.Forward ? 1.0 : -1.0);
            if (Math.Abs(degrees) < CurveLeast)
                continue;
            var deep = (float)Math.Clamp(degrees / CurveStep, -CurveMost, CurveMost);
            d.AddRectFilled(P(x, CurveLine + Math.Min(deep, 0f)), P(x + every, CurveLine + Math.Max(deep, 0f)), Rgba.White, 0f, ImDrawFlags.None);
        }
    }

    /// A one degree curve's radius (metres), and how its curves are drawn (Curves).
    private const double DegreeRadius = 1746.4, CurveLeast = 0.1, CurveStep = 0.3, CurveMost = 14.0;

    /// The track at a place across the strip, as a leg the way the strip runs, and how far along it; none, past what's read.
    private static (Leg Leg, double Along)? At(Ptc.Look look, float x)
    {
        var metres = x / Size.X * (Behind + Ahead) - Behind;
        var steps = metres < 0.0 ? look.Behind : look.Ahead;
        var far = Math.Abs(metres);
        var k = steps.FindIndex(s => s.End >= far);
        if (k < 0)
            return null;
        var along = steps[k].From + Math.Max(far - steps[k].Start, 0.0);
        return metres < 0.0 ? (steps[k].Leg.Reversed, steps[k].Leg.Length - along) : (steps[k].Leg, along);
    }

    /// The train on the profile (from its rear to its front, pixels across): a white band along the top of it, its nose sloped.
    private static void Train(ImDrawListPtr d, List<float2> heights, float x0, float x1)
    {
        if (heights.Count < 2 || x1 <= x0)
            return;
        float Y(float x)
        {
            var k = heights.FindIndex(p => p.X >= x);
            if (k <= 0)
                return heights[k < 0 ? ^1 : 0].Y;
            var (a, b) = (heights[k - 1], heights[k]);
            return a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
        }

        const float deep = 8f;
        var nose = Math.Min(x1 - x0, deep) * 0.75f;
        var xs = heights.Select(p => p.X).Where(x => x > x0 && x < x1 - nose).Prepend(x0).Append(x1 - nose).ToList();
        for (var k = 0; k + 1 < xs.Count; k++)
        {
            var (a, b) = (xs[k], xs[k + 1]);
            d.AddQuadFilled(P(a, Y(a) - deep), P(b, Y(b) - deep), P(b, Y(b)), P(a, Y(a)), Rgba.White);
        }

        d.AddTriangleFilled(P(x1 - nose, Y(x1 - nose) - deep), P(x1, Y(x1)), P(x1 - nose, Y(x1 - nose)), Rgba.White);
    }

    /// What's on every page: the black it's on, and the eight keys (what each is; none given, all dark), a word to a line.
    private static void Frame(ImDrawListPtr d, string[] keys)
    {
        d.AddRectFilled(P(0f, 0f), P(Size.X, Size.Y), Rgba.Black, 0f, ImDrawFlags.None);
        for (var k = 0; k < 8; k++)
        {
            var x = 3.75f + k * 127.5f;
            var key = k < keys.Length ? keys[k] : "";
            d.AddRectFilled(P(x, 690f), P(x + 123.75f, 764.25f), key.Length == 0 ? KeyDark : key is "Main" or "Menu 1" ? KeyMain : KeyLit, 0f, ImDrawFlags.None);
            if (key is "^" or "v" or "<" or ">")
            {
                var (cx, cy) = (x + 61.9f, 727f);
                var (ax, ay) = key switch { "^" => (0f, -1f), "v" => (0f, 1f), "<" => (-1f, 0f), _ => (1f, 0f) };
                d.AddTriangleFilled(P(cx + ax * 18f, cy + ay * 18f), P(cx - ax * 18f + ay * 25f, cy - ay * 18f + ax * 25f),
                    P(cx - ax * 18f - ay * 25f, cy - ay * 18f - ax * 25f), Rgba.White);
                continue;
            }

            var words = key == "Menu 1" ? [key] : key == "Acknowledge" ? ["Acknow", "ledge"] : key.Split(' ');
            for (var w = 0; w < words.Length; w++)
                Text(d, Style.Screen, 22f, x + 61.9f, 735f + (w - (words.Length - 1) * 0.5f) * 23f, Rgba.White, words[w], Align.Center);
        }
    }

    /// The message band over the keys, saying something (a line or two): yellow, warning; cyan, asking.
    private static void Band(ImDrawListPtr d, ImFontPtr font, string text, Rgba colour)
    {
        d.AddRectFilled(P(0f, 610f), P(Size.X, 685f), colour, 0f, ImDrawFlags.None);
        var lines = text.Split('\n');
        for (var k = 0; k < lines.Length; k++)
            Text(d, font, 26f, 512f, 657f + (k - (lines.Length - 1) * 0.5f) * 31f, Rgba.Black, lines[k], Align.Center);
    }

    /// Text with its baseline at y, from x (or ending at it, or centred on it).
    private static void Text(ImDrawListPtr d, ImFontPtr font, float size, float x, float y, Rgba colour, string text, Align align = Align.Left) =>
        Canvas.Text(d, font, size * K, P(x, y) - new float2(0f, font.GetFontBaked(size * K, -1f).Ascent), colour, text, align);

    /// Where a place so far ahead of the cab is across the screen (metres; behind it, less than nought).
    private static float X(double metres) => (float)((metres + Behind) / (Behind + Ahead) * Size.X);


    /// The track's height along the strip, filled down to the profile's foot, its lowest and highest points as far apart as they are
    /// (at least LeastRise): its top, from left to right.
    private static List<float2> Profile(ImDrawListPtr d, Railway railway, Ptc.Look look, Rgba colour)
    {
        const float every = 4f;
        var points = new List<(float X, double Height)>();
        for (var x = 0f; x <= Size.X; x += every)
            if (At(look, x) is var (leg, along))
                points.Add((x, railway.ProfileOf(leg.Segment).HeightAt(leg.ShareAt(along))));
        if (points.Count < 2)
            return [];
        var low = points.Min(p => p.Height);
        var rise = Math.Max(points.Max(p => p.Height) - low, LeastRise);
        var top = points.ConvertAll(p => new float2(p.X, ProfileLow - (float)((p.Height - low) / rise) * (ProfileLow - ProfileHigh)));
        var outline = new float2[points.Count + 2];
        for (var i = 0; i < points.Count; i++)
            outline[i] = P(top[i].X, top[i].Y);
        outline[^2] = P(points[^1].X, ProfileFoot);
        outline[^1] = P(points[0].X, ProfileFoot);
        d.AddConcavePolyFilled(outline, colour);
        return top;
    }

    /// A distance as the screen gives it (metres): in feet, or in miles (to a tenth) from a mile on.
    private static string Distance(double metres)
    {
        var c = System.Globalization.CultureInfo.InvariantCulture;
        var feet = metres * 3.280839895;
        return feet < 5280.0 ? string.Create(c, $"{Math.Round(feet):0} ft") : string.Create(c, $"{feet / 5280.0:0.0} mi");
    }

    /// How far along the strip a turnout's leg goes off the map's tracks, how far apart the lanes are, an arrowhead's length and half its
    /// width, how high over its track a signal stands, how high over our line a speed restriction's bar is, how near two arrowheads may
    /// come, and how far past its signal the aspect change point's label may go to be clear (pixels).
    private const float Splay = 10f, Beside = 15.4f, Arrow = 4.5f, Barb = 2.4f, SignalRise = 5.5f, BarRise = 10f, Crowd = 6f, LabelReach = 48f;

    /// The most lanes our line's kept to either side of the middle, and how far out a lane's drawn (lanes): as far as there's room for
    /// between the rules over and under the strip.
    private const int Lanes = 2;
    private const float Shown = 2.9f;

    /// How far apart our line's looked along, how far off it a track's looked for, and how far each way its way's taken over (metres);
    /// how far along the strip a square of the board goes where there's nothing to tell (metres).
    private const double Every = 10.0, Close = 40.0, Chord = 100.0;

    /// How long a stretch beside our line has to be to be alongside it, how far apart two tracks side by side are at least, how long
    /// a crossover is at most, how far apart two going on from one another may be in their lane and still be drawn as one, and how long
    /// running track off to a yard, an industry or an end is at most to be drawn only as an arrow (metres).
    private const double Alongside = 30.0, Apart = 2.0, Connect = 300.0, Bridge = 200.0, Spur = 100.0;

    /// How far off our line a diamond's marked on it at most (metres).
    private const double Wide = 150.0;

    /// How much nearer or further from our line a track alongside it may get as it goes along (metres a metre).
    private const double Level = 0.02;

    /// How far along the strip a turnout's leg goes off the map's tracks (metres); and a leg between lanes, for each lane it crosses, at most (metres: a lane across on the screen).
    private static readonly double Spread = Splay * (Behind + Ahead) / Size.X, Lean = Beside * (Behind + Ahead) / Size.X;

    /// A stretch of the line along the strip, the way the strip runs: its leg (that way), from and to (metres from the cab), how far
    /// along its leg it starts, and whether it runs to its leg's end (a node).
    private readonly record struct Run(Leg Leg, double Start, double End, double Along, bool AtEnd);

    /// Our line's way across the strip: its lane at each place across (pixels; between its knots, straight from one to the next), and
    /// how far from the cab the train has its way (metres: to the first place ahead it's to stop short of, a signal at stop, its
    /// authority's end or a switch set against it; none, all of it).
    private sealed class Route(PtcLayout map)
    {
        private readonly (float X, float Lane)[] _knots = [.. map.Route.Select(k => (X(k.At), k.Lane))];

        public double Held => map.Held;

        /// Its lane at a place across (down, more than nought), and where that's drawn (pixels down).
        public float Lane(float x)
        {
            if (_knots.Length == 0)
                return 0f;
            var k = Array.FindIndex(_knots, n => n.X > x);
            if (k == 0)
                return _knots[0].Lane;
            if (k < 0)
                return _knots[^1].Lane;
            var (a, b) = (_knots[k - 1], _knots[k]);
            return b.X - a.X < 1e-4f ? b.Lane : a.Lane + (b.Lane - a.Lane) * (x - a.X) / (b.X - a.X);
        }

        public float Y(float x) => Line + Beside * Lane(x);

        /// It from one place to another across (pixels), drawn so far over or under it.
        public void Draw(ImDrawListPtr d, float x0, float x1, Rgba colour, float width, float off = 0f)
        {
            if (x1 > x0)
                d.AddPolyline(Bends(x0, x1).Select(x => P(x, Y(x) + off)).ToArray(), colour, ImDrawFlags.None, width);
        }

        /// Its highest and lowest from one place to another across (pixels down).
        public (float Top, float Foot) Span(float x0, float x1)
        {
            var ys = Bends(x0, x1).ConvertAll(Y);
            return (ys.Min(), ys.Max());
        }

        private List<float> Bends(float x0, float x1) => [.. _knots.Select(k => k.X).Where(x => x > x0 && x < x1).Append(x0).Append(x1).Distinct().Order()];
    }

    /// The strip's track laid out (PtcLayout) for a look along it, from the track itself, as the real screen draws it: our line, and
    /// every other track that runs alongside it, each a whole track (its segments on from one another straight through) in one lane of
    /// its own for all of it, as far as it's alongside:
    ///   the lanes from how far to the left of our line each is: two side by side a lane apart, the one to the left over; one on from
    ///   another straight through in its lane; out from the cab's (where each last was, as long as that's still free);
    ///   our line straight along one lane, whichever way it goes at its switches (those beside it drawn off it);
    ///   at each switch a leg from its points to the lane of each way off it in another (an arrow at its end), to one in none (an
    ///   industry's, a yard's, one going off) a short arrow the way it goes; a crossover between two from one's points to the other's;
    ///   another line crossing ours (a diamond) marked across the lanes there;
    ///   and each signal over its track, the way it governs.
    public static PtcLayout Lay(Railway railway, Ptc.Look look, PtcLayout.Memory? memory = null)
    {
        var (from, to) = (look.Behind.Count > 0 ? Math.Max(-look.Behind[^1].End, -Behind) : 0.0, look.Ahead.Count > 0 ? Math.Min(look.Ahead[^1].End, Ahead) : 0.0);
        var map = new PtcLayout { From = from, To = to, Held = double.PositiveInfinity };

        // (Read a little past the strip's ends, as far as the track's read, for the page's squares to be matched to metres past them.)
        var (lo, hi) = (look.Behind.Count > 0 ? Math.Max(-look.Behind[^1].End, -Behind - Ptc.Past) : 0.0, look.Ahead.Count > 0 ? Math.Min(look.Ahead[^1].End, Ahead + Ptc.Past) : 0.0);
        var network = railway.Network;
        var runs = new List<Run>();
        for (var k = look.Behind.Count - 1; k >= 0; k--)
        {
            var s = look.Behind[k];
            if (s.Start < -lo)
                runs.Add(new Run(s.Leg.Reversed, -s.End, -s.Start, s.Leg.Length - s.To, s.From <= 1e-6));
        }

        foreach (var s in look.Ahead)
            if (s.Start < hi)
                runs.Add(new Run(s.Leg, s.Start, s.End, s.From, s.To >= s.Leg.Length - 1e-6));
        if (runs.Count == 0)
            return map;

        // (Our line, a place every so often: how far from the cab, where, and the run it's on; and the way it runs there, taken over
        // Chord each way.)
        var line = new List<(double At, double X, double Z, int Run)>();
        var ways = new List<(double X, double Z)>();
        var ours = new HashSet<int>();
        for (var k = 0; k < runs.Count; k++)
        {
            var r = runs[k];
            ours.Add(r.Leg.Segment.Id);
            for (var m = Math.Max(Math.Max(r.Start, lo), line.Count > 0 ? line[^1].At + Every : lo); m <= Math.Min(r.End, hi) + 1e-9; m += Every)
            {
                var (p, w) = railway.Place(r.Leg, r.Along + m - r.Start);
                line.Add((m, p.X, p.Z, k));
                ways.Add((w.X, w.Z));
            }
        }

        if (line.Count == 0)
            return map;
        var reach = (int)Math.Round(Chord / Every);
        for (var i = 0; i < line.Count; i++)
        {
            var (a, b) = (line[Math.Max(i - reach, 0)], line[Math.Min(i + reach, line.Count - 1)]);
            var (dx, dz) = (b.X - a.X, b.Z - a.Z);
            var (flat, own) = (Math.Sqrt(dx * dx + dz * dz), Math.Sqrt(ways[i].X * ways[i].X + ways[i].Z * ways[i].Z));
            ways[i] = flat > 1.0 ? (dx / flat, dz / flat) : own > 1e-9 ? (ways[i].X / own, ways[i].Z / own) : (1.0, 0.0);
        }

        // (Its places filed by where they are, Close square; the nearest within reach of a point, looked for so many squares round it.)
        static (long, long) Cell(double x, double z) => ((long)Math.Floor(x / Close), (long)Math.Floor(z / Close));
        var cells = new Dictionary<(long, long), List<int>>();
        for (var i = 0; i < line.Count; i++)
        {
            var cell = Cell(line[i].X, line[i].Z);
            if (!cells.TryGetValue(cell, out var filed))
                cells[cell] = filed = [];
            filed.Add(i);
        }

        int Nearest(double x, double z, int round, double within)
        {
            var (best, nearest) = (-1, within * within);
            var (ci, cj) = Cell(x, z);
            for (var dj = -round; dj <= round; dj++)
                for (var di = -round; di <= round; di++)
                    if (cells.TryGetValue((ci + di, cj + dj), out var filed))
                        foreach (var i in filed)
                            if ((line[i].X - x) * (line[i].X - x) + (line[i].Z - z) * (line[i].Z - z) is var apart && apart < nearest)
                                (best, nearest) = (i, apart);
            return best;
        }

        // (Where a point is along the strip, its nearest place on our line, and how far to the left of our line it is there.)
        (double At, int Place, double Left)? Across(double x, double z)
        {
            if (Nearest(x, z, 1, Close) is not (>= 0 and var i))
                return null;
            var ((wx, wz), (dx, dz)) = (ways[i], (x - line[i].X, z - line[i].Z));
            return (line[i].At + dx * wx + dz * wz, i, dx * wz - dz * wx);
        }

        // (The tracks near it: every segment filed in a tile it or the ground either side of it's in that comes into a square of it or
        // one beside.)
        var tiles = new HashSet<Tile>();
        var around = new HashSet<(long, long)>();
        for (var i = 0; i < line.Count; i++)
        {
            for (var s = -1; s <= 1; s++)
                tiles.Add(Tiles.Under(line[i].X + ways[i].Z * Close * s, line[i].Z - ways[i].X * Close * s));
            var (ci, cj) = Cell(line[i].X, line[i].Z);
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                    around.Add((ci + di, cj + dj));
        }

        var near = new Dictionary<int, TrackSegment>();
        foreach (var r in runs)
            near[r.Leg.Segment.Id] = r.Leg.Segment;
        foreach (var tile in tiles)
        {
            if (!network.TileSegments.TryGetValue(tile, out var filed))
                continue;
            foreach (var segment in filed)
            {
                var (part, length) = (segment.Part, segment.Part.Length);
                if (near.ContainsKey(segment.Id) || length < 1e-6)
                    continue;
                for (var s = 0.0; s < length + Close; s += Close)
                {
                    var (qx, qz) = part.At(Math.Min(s / length, 1.0));
                    if (around.Contains(Cell(qx, qz)))
                    {
                        near[segment.Id] = segment;
                        break;
                    }
                }
            }
        }

        // (Where our line passes each node, exactly; and where another's along the strip.)
        var passes = new Dictionary<int, double>();
        foreach (var r in runs)
            if (r.AtEnd)
                passes.TryAdd(r.Leg.End.Id, r.End);
        (double At, int Place, double Left)? Passing(TrackNode node) =>
            Across(node.X, node.Z) is var (at, i, left) ? (passes.TryGetValue(node.Id, out var exact) ? exact : at, i, left) : null;

        // (The turnouts set against the train on its way ahead of its front, by their junctions; and how far it has its way.)
        static Leg Into(TrackSegment s, TrackNode node) => new(s, s.To == node);
        var against = new HashSet<int>();
        if (!look.Reversing && look.Stops.Find(s => s.Kind is TargetKind.Stop or TargetKind.Authority) is { Kind: TargetKind.Stop or TargetKind.Authority } stop)
            map.Held = stop.Distance + Ptc.StopShort;
        for (var k = 0; k + 1 < runs.Count; k++)
        {
            var (run, next) = (runs[k], runs[k + 1].Leg);
            if (!run.AtEnd || network.JunctionAt(run.Leg.End) is not { } junction || run.End <= look.Front
                || railway.Branches(Into(run.Leg.Segment, run.Leg.End)).Count == 2 || railway.Onward(next.Reversed, look: true) is not { } set || set == run.Leg.Reversed)
                continue;
            against.Add(junction.Id);
            if (!look.Reversing)
                map.Held = Math.Min(map.Held, run.End);
        }

        // (Where track meets at a node, the way each goes on straightest into; two go on from one another (through) where each is the
        // other's, as everywhere two meet.)
        static TrackSegment? Partner(TrackNode node, TrackSegment s)
        {
            var (sx, sz) = TrackNetwork.Leaving(s, node);
            return node.Segments.Where(o => o != s).MinBy(o => TrackNetwork.Leaving(o, node) is var (ox, oz) ? sx * ox + sz * oz : 0.0);
        }

        // (A turnout's points' toe and its normal route (straight on), as the turnout has them; where there's none, the way going most
        // against the other two and the straighter on from it.)
        var turnouts = new Dictionary<int, (TrackSegment Toe, TrackSegment Normal)>();
        (TrackSegment Toe, TrackSegment Normal) Turnout(TrackNode node)
        {
            if (turnouts.TryGetValue(node.Id, out var known))
                return known;
            foreach (var s in node.Segments)
                if (railway.Branches(new Leg(s, s.To == node)) is [var normal, _])
                    return turnouts[node.Id] = (s, normal.Segment);
            var toe = node.Segments.MinBy(s => TrackNetwork.Leaving(s, node) is var (sx, sz)
                ? node.Segments.Where(o => o != s).Sum(o => TrackNetwork.Leaving(o, node) is var (ox, oz) ? sx * ox + sz * oz : 0.0) : 0.0)!;
            return turnouts[node.Id] = (toe, Partner(node, toe)!);
        }

        TrackSegment ToeOf(TrackNode node) => Turnout(node).Toe;
        bool Through(TrackNode node, TrackSegment a, TrackSegment b) => node.Segments.Count == 2
            || (node.Segments.Count == 3 ? Turnout(node) is var (toe, normal) && (a == toe && b == normal || a == normal && b == toe) : Partner(node, a) == b && Partner(node, b) == a);

        // (The track near our line as whole tracks: ours, its runs on from one another straight through, a new one where it goes off a
        // switch's other way; each other, its segments on from one another straight through, as far as they're near.)
        var pieces = new List<Piece>();
        var pieceOf = new Dictionary<int, Piece>();
        for (var k = 0; k < runs.Count; k++)
        {
            var r = runs[k];
            if (pieceOf.TryGetValue(r.Leg.Segment.Id, out var had))
            {
                // (The cab's segment, behind it and ahead: one.)
                if (had == pieces[^1] && had.Last == k - 1)
                    had.Last = k;
                continue;
            }

            if (pieces.Count == 0 || !pieces[^1].Ours || pieces[^1].Last != k - 1 || !runs[k - 1].AtEnd || !Through(runs[k - 1].Leg.End, runs[k - 1].Leg.Segment, r.Leg.Segment))
                pieces.Add(new Piece(true) { First = k });
            var p = pieces[^1];
            p.Last = k;
            p.Segments.Add(r.Leg.Segment);
            pieceOf[r.Leg.Segment.Id] = p;
        }

        var route = pieces.ToList();
        foreach (var p in route)
        {
            (p.Lo, p.Hi) = (p == route[0] ? Math.Min(lo, runs[p.First].Start) : runs[p.First].Start, p == route[^1] ? Math.Max(hi, runs[p.Last].End) : runs[p.Last].End);
            p.Flat = p.Hi > p.Lo;
        }

        // (Only the railroad's running track is drawn in a lane, as the real one's track database has it: main track, sidings and
        // branches; a yard's or an industry's only as a short arrow off it.)
        static bool Running(TrackSegment s) => s.TrackType is "Main" or "Siding" or "Branch";
        foreach (var s in near.Values.OrderBy(s => s.Id))
        {
            if (pieceOf.ContainsKey(s.Id))
                continue;
            var p = new Piece(false) { Running = Running(s) };
            pieces.Add(p);
            pieceOf[s.Id] = p;
            var chain = new List<(TrackSegment Segment, bool Forward)> { (s, true) };
            foreach (var atEnd in (ReadOnlySpan<bool>)[true, false])
            {
                var (prev, node) = atEnd ? (s, s.To) : (s, s.From);
                while (node.Segments.FirstOrDefault(o => o != prev && near.ContainsKey(o.Id) && !pieceOf.ContainsKey(o.Id) && Running(o) == p.Running && Through(node, prev, o)) is { } on)
                {
                    pieceOf[on.Id] = p;
                    if (atEnd)
                        chain.Add((on, on.From == node));
                    else
                        chain.Insert(0, (on, on.To == node));
                    (prev, node) = (on, on.From == node ? on.To : on.From);
                }
            }

            p.Segments.AddRange(chain.Select(c => c.Segment));
            p.Ends.Add((chain[0].Forward ? chain[0].Segment.From : chain[0].Segment.To, chain[0].Segment));
            p.Ends.Add((chain[^1].Forward ? chain[^1].Segment.To : chain[^1].Segment.From, chain[^1].Segment));
            p.Length = chain.Sum(c => c.Segment.Part.Length);

            // (A short one off to a yard or an industry, or to an end: only an arrow, as theirs.)
            if (p.Length < Spur && !p.Ends.TrueForAll(e => e.Node.Segments.Count >= 3))
                p.Running = false;
            if (!p.Running)
                continue;

            // (Along it every so often: where it is along the strip and how far to the left of our line, as far as it's near.)
            var placed = new List<(double S, double At, double Left)>();
            var gone = 0.0;
            foreach (var (segment, forward) in chain)
            {
                var length = segment.Part.Length;
                for (var u = 0.0; u < length + Every - 1e-6; u += Every)
                {
                    var t = Math.Min(u, length) / Math.Max(length, 1e-6);
                    var (qx, qz) = segment.Part.At(forward ? t : 1.0 - t);
                    if (Across(qx, qz) is var (at, _, left))
                        placed.Add((gone + Math.Min(u, length), at, left));
                    if (u >= length)
                        break;
                }

                gone += length;
            }

            // (Where it runs along our line, alongside it: stretches it goes the way the strip does, keeping as far from our line, each
            // long enough; the longest's, and those as far off as it, its own.)
            var chunks = new List<(int First, int Last)>();
            for (var i = 1; i < placed.Count; i++)
            {
                var (a, b) = (placed[i - 1], placed[i]);
                var ds = b.S - a.S;
                if (ds > 1.5 * Every || ds < 1e-6)
                    continue;
                var dat = b.At - a.At;
                if (Math.Abs(dat) > 0.8 * ds && Math.Abs(b.Left - a.Left) < Level * Math.Abs(dat) && Math.Abs(b.Left) <= Close)
                {
                    if (chunks.Count > 0 && chunks[^1].Last == i - 1)
                        chunks[^1] = (chunks[^1].First, i);
                    else
                        chunks.Add((i - 1, i));
                }
            }

            double Middle(int first, int last) => placed.Skip(first).Take(last - first + 1).Select(q => q.Left).Order().ElementAt((last - first) / 2);
            var kept = chunks.Where(c => Math.Abs(placed[c.Last].At - placed[c.First].At) >= Alongside).ToList();
            if (kept.Count > 0)
            {
                var main = kept.MaxBy(c => Math.Abs(placed[c.Last].At - placed[c.First].At));
                p.Left = Middle(main.First, main.Last);
                var its = kept.Where(c => Math.Abs(Middle(c.First, c.Last) - p.Left) < 2.5).SelectMany(c => placed.Skip(c.First).Take(c.Last - c.First + 1)).ToList();
                (p.Lo, p.Hi, p.Flat) = (its.Min(q => q.At), its.Max(q => q.At), true);
                p.ByAt.AddRange(its.Select(q => (q.At, q.Left)).OrderBy(q => q.At));

                // (At each end of that: whether it goes on past it, off away from it (over or under; none, it ends there, or comes to a
                // switch).)
                var (low, high) = (its.MinBy(q => q.At).S, its.MaxBy(q => q.At).S);
                int Leaves(double end, double other)
                {
                    var on = Math.Sign(end - other);
                    var past = placed.Where(q => (q.S - end) * on > 20.0).OrderBy(q => Math.Abs(q.S - end)).ToList();
                    if (past.Count > 0)
                        return past[0].Left > p.Left ? -1 : 1;
                    var (last, node) = on > 0 ? (p.Length, p.Ends[1].Node) : (0.0, p.Ends[0].Node);
                    return Math.Abs(last - end) < 15.0 && node.Segments.Count != 2 ? 0 : p.Left > 0.0 ? -1 : 1;
                }

                (p.LeavesLo, p.LeavesHi) = (Leaves(low, high), Leaves(high, low));

                // (One only passing by, going off away at both ends of a stretch shorter than a track's looked for off our line, isn't
                // alongside it.)
                if (!p.Ours && p.LeavesLo != 0 && p.LeavesHi != 0 && p.Hi - p.Lo < Close)
                {
                    p.Flat = false;
                    p.ByAt.Clear();
                }
            }
            else if (p.Length < Connect && p.Ends.TrueForAll(e => e.Node.Segments.Count >= 3))
                p.Connector = true;
        }

        // (How far to the left of our line one is at a place along the strip: ours, nought; another, as it is nearest there.)
        static double LeftAt(Piece p, double at)
        {
            if (p.Ours || p.ByAt.Count == 0)
                return p.Ours ? 0.0 : p.Left;
            var k = p.ByAt.FindIndex(q => q.At > at);
            if (k <= 0)
                return k == 0 ? p.ByAt[0].Left : p.ByAt[^1].Left;
            var (a, b) = (p.ByAt[k - 1], p.ByAt[k]);
            return b.At - a.At < 1e-9 ? b.Left : a.Left + (b.Left - a.Left) * (at - a.At) / (b.At - a.At);
        }

        // (Our line's short ones from one switch's leg to another's it goes across by (a crossover's: no signal along it), between its
        // tracks in their lanes.)
        for (var k = 1; k < route.Count - 1; k++)
        {
            var p = route[k];
            var inside = p.Segments.Skip(1).Select((s, i) => s.From == p.Segments[i].From || s.From == p.Segments[i].To ? s.From : s.To);
            p.Connector = p.Segments.Sum(s => s.Part.Length) < Connect && Start(p).Segments.Count >= 3 && End(p).Segments.Count >= 3 &&
                          network.IsLeg(p.Segments[0]) && network.IsLeg(p.Segments[^1]) && !inside.Any(n => network.SignalsAt(n).Any());
            p.Flat &= !p.Connector;
        }

        // (What each lane's taken from: two side by side, a lane apart, the one to the left over the other (none between); two going
        // on from one another straight through, in one.)
        var lanes = pieces.Where(p => p.Flat).ToList();
        var ties = new List<(Piece A, Piece B, int Strength, int Step)>();
        for (var i = 0; i < lanes.Count; i++)
            for (var j = i + 1; j < lanes.Count; j++)
            {
                var (a, b) = (lanes[i], lanes[j]);
                var (start, end) = (Math.Max(a.Lo, b.Lo), Math.Min(a.Hi, b.Hi));
                if (end - start < Alongside || a.Ours && b.Ours)
                    continue;
                var step = Math.Max((end - start) / 20.0, Every);
                var gaps = new List<double>();
                for (var at = start; at <= end + 1e-6; at += step)
                    gaps.Add(LeftAt(b, at) - LeftAt(a, at));
                gaps.Sort();
                var gap = gaps[gaps.Count / 2];
                if (Math.Abs(gap) < Apart || Math.Abs(gap) > Close || gaps[^1] - gaps[0] > 4.0)
                    continue;
                var mid = 0.5 * (start + end);
                var (la, lb) = (LeftAt(a, mid), LeftAt(b, mid));
                if (lanes.Exists(c => c != a && c != b && c.Lo <= mid && mid <= c.Hi && LeftAt(c, mid) is var lc && lc > Math.Min(la, lb) + 0.75 && lc < Math.Max(la, lb) - 0.75))
                    continue;
                var down = gap > 0.0 ? -1 : 1;
                ties.Add((a, b, 3, down));
                ties.Add((b, a, 3, -down));
            }

        foreach (var p in pieces)
            if (!p.Ours)
                foreach (var (node, segment) in p.Ends)
                    foreach (var o in node.Segments)
                        if (o != segment && pieceOf.TryGetValue(o.Id, out var q) && q != p && Through(node, segment, o))
                        {
                            ties.Add((p, q, 2, 0));
                            ties.Add((q, p, 2, 0));
                        }

        // (Each in one lane for all of it: our line's in the cab's where it last was (else the middle lane), and on from there each of
        // its tracks where it last was, else the lane it's on from, or, over a crossover or off a switch's other way, the next lane the
        // side it goes (the tracks staying put, our line going across them); each other where it last was, if that's free; then out
        // from there, the next the
        // one tied hardest to one in a lane, nearest the cab first, in the lane it's tied to (or where it last was, if that's free and the
        // same side), else the next free out that side.)
        bool Free(Piece p, float lane) => !lanes.Exists(o => o != p && o.Lane == lane && Math.Min(o.Hi, p.Hi) - Math.Max(o.Lo, p.Lo) > 1.0);
        float? Kept(Piece p)
        {
            if (memory is null)
                return null;
            var known = p.Segments.Where(s => memory.Lanes.ContainsKey(s.Id)).Select(s => memory.Lanes[s.Id]).ToList();
            return known.Count > 0 ? known.GroupBy(l => l).MaxBy(g => g.Count())!.Key : null;
        }

        static double Off(Piece p) => p.Lo > 0.0 ? p.Lo : p.Hi < 0.0 ? -p.Hi : 0.0;

        // (Where one of our line's tracks starts and ends, the way it's going.)
        TrackNode End(Piece p) => runs[p.Last].Leg.End;
        TrackNode Start(Piece p) => runs[p.First].Leg is var leg && leg.Segment.From == leg.End ? leg.Segment.To : leg.Segment.From;

        // (The lane one of our line's tracks is in after another, across from it: the side it goes from the track it leaves (its going on
        // straight there, to the left of it, over: our line under it), else onto (that, behind the switch it comes to, under: our line
        // under it), else none across.)
        int Sideways(TrackNode leaves, TrackSegment from, TrackNode reaches, TrackSegment to)
        {
            static int Side(Piece? q) => q is { Running: true, Flat: true } && Math.Abs(q.Left) >= Apart ? Math.Sign(q.Left) : 0;
            Piece? Straight(TrackNode node, TrackSegment by) =>
                node.Segments.FirstOrDefault(o => o != by && !ours.Contains(o.Id) && Through(node, by, o)) is { } o && pieceOf.TryGetValue(o.Id, out var q) ? q : null;
            return Side(Straight(leaves, from)) is var left and not 0 ? left : -Side(Straight(reaches, to));
        }

        if (route.Where(p => !p.Connector).MinBy(Off) is { } cabs)
        {
            cabs.Lane = Kept(cabs) is { } was && Math.Abs(was) < 50f ? was : 0f;
            var at = route.IndexOf(cabs);
            foreach (var way in (ReadOnlySpan<int>)[1, -1])
            {
                var (lane, last) = (cabs.Lane.Value, cabs);
                for (var k = at + way; k >= 0 && k < route.Count; k += way)
                {
                    var p = route[k];
                    if (p.Connector)
                        continue;
                    var (leaves, reaches) = way > 0 ? (End(last), Start(p)) : (Start(last), End(p));
                    var (from2, to2) = way > 0 ? (last.Segments[^1], p.Segments[0]) : (last.Segments[0], p.Segments[^1]);
                    var across = leaves == reaches && Through(leaves, from2, to2) ? 0 : Sideways(leaves, from2, reaches, to2);
                    lane = Kept(p) is { } kept && Free(p, kept) ? kept : lane + across;
                    (p.Lane, last) = (lane, p);
                }
            }

            // (One it goes over with no lane between (both its tracks in one), a track in it.)
            for (var k = 1; k < route.Count - 1; k++)
                if (route[k] is { Connector: true } c && route[k - 1].Lane is { } la && la == route[k + 1].Lane)
                {
                    (c.Lane, c.Flat, c.Connector) = (la, true, false);
                    lanes.Add(c);
                }
        }

        // (Each where it last was, nearest the cab first, as long as that's still free.)
        foreach (var p in lanes.Where(p => p.Lane is null).OrderBy(Off))
            if (Kept(p) is { } kept && Free(p, kept))
                p.Lane = kept;
        while (true)
        {
            var next = ties.Where(t => t.A.Lane is not null && t.B.Lane is null && t.B.Flat).OrderByDescending(t => t.Strength).ThenBy(t => Off(t.B)).FirstOrDefault();
            Piece b2;
            float lane, at2;
            int outward;
            if (next.A is null)
            {
                // (One tied to none in a lane: a lane out from our line where it's nearest, the side it's on.)
                if (lanes.Find(p => p.Lane is null) is not { } loose)
                    break;
                var mid = 0.5 * (loose.Lo + loose.Hi);
                var by = route.Where(r => r.Lane is not null).MinBy(r => r.Lo > mid ? r.Lo - mid : r.Hi < mid ? mid - r.Hi : 0.0)?.Lane ?? 0f;
                (b2, outward) = (loose, loose.Left > 0.0 ? -1 : 1);
                (lane, at2) = (by + outward, by);
            }
            else
            {
                b2 = next.B;
                (lane, at2) = (next.A.Lane!.Value + next.Step, next.A.Lane.Value);
                var mid = 0.5 * (b2.Lo + b2.Hi);
                outward = next.Step != 0 ? next.Step : LeftAt(b2, mid) > LeftAt(next.A, mid) ? -1 : 1;
                if (Kept(b2) is { } was && Free(b2, was) && (next.Step == 0 ? was == lane : Math.Sign(was - at2) == next.Step))
                    lane = was;
            }

            for (var n = 0; n < 12 && !Free(b2, lane); n++)
                lane += outward;
            b2.Lane = lane;
        }

        if (memory is not null)
        {
            memory.Lanes.Clear();
            foreach (var p in lanes)
                if (p.Lane is { } lane)
                    foreach (var s in p.Segments)
                        memory.Lanes[s.Id] = lane;
        }

        // (At each switch: the lane its points are in, and each way off it that isn't on in that lane, a leg from its points to its lane
        // (an arrow at its end); a way to no track in a lane (an industry's, a yard's, one going off), a short arrow the way it goes; a
        // crossover, from its points to its other's.)
        bool SetFor(TrackNode node, TrackSegment toe, TrackSegment off) =>
            node.Segments.Count < 3 || railway.Branches(Into(toe, node)).Count < 2 || railway.Onward(Into(toe, node), look: true)?.Segment == off;
        var nodes = pieces.SelectMany(p => p.Ours ? p.Segments.SelectMany(s => (TrackNode[])[s.From, s.To]) : p.Ends.Select(e => e.Node)).Where(n => n.Segments.Count == 3).DistinctBy(n => n.Id).ToList();
        var legged = new HashSet<(int, int)>();
        foreach (var node in nodes)
        {
            if (Passing(node) is not var (at, place, _) || at < lo || at > hi)
                continue;
            var (wx, wz) = ways[place];
            var junction = network.JunctionAt(node)?.Id ?? -1;
            var toe = ToeOf(node);
            if (!pieceOf.TryGetValue(toe.Id, out var tp) || tp.Lane is not { } from3)
                continue;
            foreach (var off in node.Segments)
            {
                if (off == toe || pieceOf.TryGetValue(off.Id, out var q) && q == tp || !legged.Add((node.Id, off.Id)))
                    continue;
                var (ox, oz) = TrackNetwork.Leaving(off, node);
                var way = ox * wx + oz * wz >= 0.0 ? 1 : -1;
                var taken = ours.Contains(off.Id) && ours.Contains(toe.Id);
                var set = SetFor(node, toe, off);
                if (q is { Lane: { } lq })
                {
                    if (lq == from3)
                        continue;
                    var end = at + way * Lean * Math.Abs(lq - from3);
                    // (Ours, taken: short of the leg's end where a signal's on it, so it's on its track; any of ours, only where it's taken.)
                    if (q.Ours && taken)
                        foreach (var n in q.Segments.SelectMany(s => (TrackNode[])[s.From, s.To]).Where(n => network.SignalsAt(n).Any()))
                            if (Across(n.X, n.Z) is var (sat, _, _) && (sat - at) * way > Lean * 0.3 && (sat - end) * way < 0.0)
                                end = sat;
                    // (The track it leads to from the leg's end (ours too, taken: our line goes along the leg to it).)
                    if (!q.Ours || taken)
                    {
                        if (Math.Abs(q.Lo - at) <= Math.Abs(q.Hi - at))
                            q.Lo = way > 0 ? end : Math.Min(q.Lo, end);
                        else
                            q.Hi = way < 0 ? end : Math.Max(q.Hi, end);
                    }
                    map.Turns.Add(new PtcLayout.Turn(at, from3, end, lq, PtcLayout.TurnKind.Branch, junction, node.Id, set, taken, against.Contains(junction)));
                }
                else if (q is not { Connector: true })
                {
                    var leg = Into(off, node).Reversed;
                    var (p2, _) = railway.Place(leg, Math.Min(30.0, leg.Length));
                    var aside = (p2.X - node.X) * wz - (p2.Z - node.Z) * wx;
                    map.Turns.Add(new PtcLayout.Turn(at, from3, at + way * Spread * 0.6, from3 + (aside > 0.0 ? -0.6f : 0.6f), PtcLayout.TurnKind.Stub, junction, node.Id,
                        set, taken, against.Contains(junction)));
                }
            }
        }

        // (The crossovers between other tracks: from its points' lane at one end to its other's.)
        foreach (var p in pieces)
        {
            if (p.Ours || !p.Connector || p.Ends.Count != 2)
                continue;
            var ends = new List<(double At, float Lane, TrackNode Node, TrackSegment Toe)>();
            foreach (var (node, segment) in p.Ends)
                if (node.Segments.Count == 3 && Passing(node) is var (at, _, _) && ToeOf(node) is var toe && toe != segment && pieceOf.TryGetValue(toe.Id, out var tp) && tp.Lane is { } lane)
                    ends.Add((at, lane, node, toe));
            if (ends.Count != 2 || ends[0].Lane == ends[1].Lane || Math.Max(ends[0].At, ends[1].At) < lo || Math.Min(ends[0].At, ends[1].At) > hi)
                continue;
            ends.Sort((a, b) => a.At.CompareTo(b.At));
            var (f, t) = (ends[0], ends[1]);
            var junction = network.JunctionAt(f.Node)?.Id ?? -1;
            map.Turns.Add(new PtcLayout.Turn(f.At, f.Lane, Math.Max(t.At, f.At + 0.4 * Lean * Math.Abs(t.Lane - f.Lane)), t.Lane, PtcLayout.TurnKind.Crossover, junction, f.Node.Id,
                SetFor(f.Node, f.Toe, p.Segments[0]), false, against.Contains(junction)));
        }

        // (Where our line goes over a crossover from one lane to another, its leg.)
        for (var k = 1; k < route.Count - 1; k++)
            if (route[k] is { Connector: true } c && route[k - 1].Lane is { } la && route[k + 1].Lane is { } lb && la != lb)
            {
                var junction = network.JunctionAt(Start(c))?.Id ?? -1;
                map.Turns.Add(new PtcLayout.Turn(route[k - 1].Hi, la, route[k + 1].Lo, lb, PtcLayout.TurnKind.Crossover, junction, Start(c).Id, true, true,
                    against.Contains(junction)));
            }

        // (Our line: along each of its tracks' lanes, across from one to the next.)
        var inLanes = route.Where(p => p.Lane is not null).ToList();
        if (inLanes.Count == 0)
            inLanes.Add(new Piece(true) { Lane = 0f });
        map.Route.Add((Math.Min(lo, route[0].Lo), inLanes[0].Lane!.Value));
        foreach (var p in inLanes)
        {
            if (p.Lo > map.Route[^1].At)
                map.Route.Add((p.Lo, p.Lane!.Value));
            if (p.Hi > map.Route[^1].At)
                map.Route.Add((p.Hi, p.Lane!.Value));
        }

        if (Math.Max(hi, route[^1].Hi) > map.Route[^1].At)
            map.Route.Add((Math.Max(hi, route[^1].Hi), inLanes[^1].Lane!.Value));

        // (Where one in a lane goes on off away from our line past where it's drawn (no leg there), a short arrow the way it goes.)
        foreach (var p in lanes)
            if (!p.Ours && p.Lane is { } lane)
                foreach (var (end, way, off) in ((double, int, int)[])[(p.Lo, -1, p.LeavesLo), (p.Hi, 1, p.LeavesHi)])
                    if (off != 0 && end > from && end < to && !map.Turns.Exists(t => Math.Abs(t.From - end) < 1.0 && t.FromLane == lane || Math.Abs(t.To - end) < 1.0 && t.ToLane == lane))
                        map.Turns.Add(new PtcLayout.Turn(end, lane, end + way * Spread * 0.6, lane + off * 0.6f, PtcLayout.TurnKind.Stub, -1, -1, true, false, false));

        // (The tracks in their lanes, as far as they're alongside; one in a lane on from another there (or going on from it straight
        // through, a little apart), one.)
        var flats = lanes.Where(p => p.Lane is not null && p.Hi - p.Lo > 1.0).GroupBy(p => p.Lane!.Value);
        foreach (var lane in flats)
        {
            var sorted = lane.OrderBy(p => p.Lo).ToList();
            for (var k = 0; k < sorted.Count;)
            {
                var (end, mine) = (sorted[k].Hi, sorted[k].Ours);
                var segments = new List<int>(sorted[k].Segments.Select(s => s.Id));
                var m = k + 1;
                for (; m < sorted.Count && (sorted[m].Lo <= end + 0.5 || sorted[m].Lo <= end + Bridge && ties.Exists(t => t.Strength == 2 && t.B == sorted[m] && lane.Contains(t.A) && t.A.Hi >= end - 0.5)); m++)
                {
                    (end, mine) = (Math.Max(end, sorted[m].Hi), mine || sorted[m].Ours);
                    segments.AddRange(sorted[m].Segments.Select(s => s.Id));
                }

                map.Tracks.Add(new PtcLayout.Track(segments.Min(), lane.Key, sorted[k].Lo, end, mine, [.. segments.Distinct().Order()]));
                k = m;
            }
        }

        // (The diamonds near our line: where each is along the strip.)
        foreach (var junction in network.Junctions.Values)
            if (junction.Kind == JunctionKind.Diamond && tiles.Contains(junction.Tile) && Nearest(junction.At.X, junction.At.Z, 4, Wide) is >= 0 and var i)
            {
                var (dx, dz) = (junction.At.X - line[i].X, junction.At.Z - line[i].Z);
                var (at, left) = (line[i].At + dx * ways[i].X + dz * ways[i].Z, dx * ways[i].Z - dz * ways[i].X);
                var side = Math.Abs(left) < Apart * 4.0 ? 0 : left > 0.0 ? -1 : 1;
                if (at >= from && at <= to && !map.Diamonds.Exists(d => Math.Abs(d.At - at) < 2.0 * Spread && d.Side == side))
                    map.Diamonds.Add((at, side));
            }

        // (Each track as far as the strip goes.)
        for (var n = map.Tracks.Count - 1; n >= 0; n--)
        {
            var t = map.Tracks[n];
            var (start, end) = (Math.Max(t.Start, from), Math.Min(t.End, to));
            if (end <= start)
                map.Tracks.RemoveAt(n);
            else
                map.Tracks[n] = t with { Start = start, End = end };
        }

        // (The signals, each over the track it governs, the way it governs: in its lane there; off the pages, on our line's.)
        float? LaneOn(TrackSegment segment, double at) =>
            pieceOf.TryGetValue(segment.Id, out var p) && p.Lane is { } lane && p.Hi > p.Lo && p.Lo - 30.0 <= at && at <= p.Hi + 30.0 ? lane : ours.Contains(segment.Id) ? map.LaneAt(at) : null;
        var masts = new HashSet<int>();
        foreach (var tile in tiles)
        {
            if (!network.TileSignals.TryGetValue(tile, out var signals))
                continue;
            foreach (var signal in signals.Values)
            {
                if (!network.Nodes.TryGetValue(signal.Joint, out var node) || network.FacingSegment(signal) is not { } onto || Across(node.X, node.Z) is not var (at, i, _)
                    || at < from || at > to || !near.ContainsKey(onto.Id) || LaneOn(onto, at) is not { } lane || !masts.Add(signal.Id))
                    continue;
                var (ox, oz) = TrackNetwork.Leaving(onto, node);
                var mine = look.Signals.Exists(m => m.Id == signal.Id && m.Ours);
                map.Masts.Add(new PtcLayout.Mast(at, lane, ox * ways[i].X + oz * ways[i].Z >= 0.0 ? 1 : -1, signal.Id, mine));
            }
        }

        // (The speed restrictions and work zones over our line: each lower limit ahead of the train than the one it's under.)
        foreach (var (start, end, order2) in look.Orders)
            if (order2.Kind != OrderKind.Slow && Math.Max(start, from) < Math.Min(end, to))
                map.Bars.Add((Math.Max(start, from), Math.Min(end, to)));
        foreach (var limit in look.Limits)
            if (limit.Start > look.Front && limit.Mph > 0.0 && limit.Mph < (look.Current ?? double.MaxValue) && !limit.Restricted && Math.Max(limit.Start, from) < Math.Min(limit.End, to))
                map.Bars.Add((Math.Max(limit.Start, from), Math.Min(limit.End, to)));

        // (Scrolled across so our line under the cab's on the strip: as it moves along a leg past the outermost lane, with it.)
        var cabLane = map.LaneAt(0.0);
        map.Scroll = cabLane - Math.Clamp(cabLane, -Lanes, Lanes);
        if (map.Scroll != 0f)
        {
            for (var k = 0; k < map.Route.Count; k++)
                map.Route[k] = (map.Route[k].At, map.Route[k].Lane - map.Scroll);
            for (var k = 0; k < map.Tracks.Count; k++)
                map.Tracks[k] = map.Tracks[k] with { Lane = map.Tracks[k].Lane - map.Scroll };
            for (var k = 0; k < map.Turns.Count; k++)
                map.Turns[k] = map.Turns[k] with { FromLane = map.Turns[k].FromLane - map.Scroll, ToLane = map.Turns[k].ToLane - map.Scroll };
            for (var k = 0; k < map.Masts.Count; k++)
                map.Masts[k] = map.Masts[k] with { Lane = map.Masts[k].Lane - map.Scroll };
        }

        Finish(map, look);
        return map;
    }

    /// A whole track near our line (Lay): its segments, on from one another straight through; whether it's ours (and its first and last
    /// runs), from and to where it's in its lane (alongside our line), how far to the left of our line it is there (metres; at each
    /// place, by where it is along the strip), its lane, and its ends (another's: their nodes and segments); whether it's a short one
    /// between two others going across from one to the other (a crossover's); and whether it goes on past each end of where it's in its
    /// lane, off away (-1 over, 1 under; nought, it ends there or comes to a switch); and whether it's running track (main, siding or
    /// branch: drawn in a lane), not a yard's or an industry's.
    private sealed class Piece(bool ours)
    {
        public bool Ours { get; } = ours;
        public List<TrackSegment> Segments { get; } = [];
        public int First { get; set; }
        public int Last { get; set; }
        public double Lo { get; set; }
        public double Hi { get; set; }
        public double Length { get; set; }
        public bool Flat { get; set; }
        public double Left { get; set; }
        public List<(double At, double Left)> ByAt { get; } = [];
        public float? Lane { get; set; }
        public List<(TrackNode Node, TrackSegment Segment)> Ends { get; } = [];
        public bool Connector { get; set; }
        public bool Running { get; set; } = true;
        public int LeavesLo { get; set; }
        public int LeavesHi { get; set; }
    }

    /// The map made fit to read: each turnout's leg starting on a track drawn there (none, none drawn), one to a track that isn't
    /// drawn (or off the strip) a short arrow the way it goes, and of those from one track the same way and side close together, one;
    /// each bar over our line only where it's in a lane (not over a leg it takes); the aspect change point's label where it's clear of
    /// what's drawn (or, nowhere clear, after the lamp).
    private static void Finish(PtcLayout map, Ptc.Look look)
    {
        // (Off the strip's ends, as on whatever runs there: the track's cut at the edge.)
        bool On(float lane, double at, double slack) => at < map.From || at > map.To
            || map.Tracks.Exists(t => Math.Abs(t.Lane - lane) < 1e-3f && t.Start - slack <= at && at <= t.End + slack);
        var stub = Spread * 0.6;
        var turns = new List<PtcLayout.Turn>();
        foreach (var t in map.Turns)
        {
            if (!t.Taken && !On(t.FromLane, t.From, 1.0))
                continue;
            var aside = Math.Sign(t.ToLane - t.FromLane);
            var lost = t.Kind == PtcLayout.TurnKind.Branch && !On(t.ToLane, t.To, 1.0) || t.Kind == PtcLayout.TurnKind.Crossover && !On(t.ToLane, t.To, 15.0)
                || Math.Abs(t.ToLane) > Shown && t.Kind != PtcLayout.TurnKind.Stub;
            turns.Add(lost && !t.Taken ? t with { Kind = PtcLayout.TurnKind.Stub, To = t.From + Math.Sign(t.To - t.From) * stub, ToLane = t.FromLane + aside * 0.6f } : t);
        }

        // (Of the short arrows from a track the same way and to the same side, one where they'd crowd; and none with its head on
        // another's.)
        var crowd = Spread * 0.8;
        map.Turns.Clear();
        foreach (var t in turns.OrderBy(t => t.Kind != PtcLayout.TurnKind.Stub).ThenBy(t => t.From))
        {
            if (t.Kind == PtcLayout.TurnKind.Stub && map.Turns.FindIndex(u => u.Kind == PtcLayout.TurnKind.Stub && Math.Abs(u.FromLane - t.FromLane) < 1e-3f
                    && Math.Sign(u.To - u.From) == Math.Sign(t.To - t.From) && Math.Sign(u.ToLane - u.FromLane) == Math.Sign(t.ToLane - t.FromLane) && Math.Abs(u.To - t.To) < crowd
                    || u.Kind != PtcLayout.TurnKind.Crossover && Math.Abs(X(u.To) - X(t.To)) < Crowd && Math.Abs(Beside * (u.ToLane - t.ToLane)) < Crowd) is >= 0 and var k)
            {
                map.Turns[k] = map.Turns[k] with { Against = map.Turns[k].Against || t.Against, Taken = map.Turns[k].Taken || t.Taken };
                continue;
            }

            map.Turns.Add(t);
        }

        // (The bars, broken where our line moves between lanes.)
        var bars = new List<(double Start, double End)>(map.Bars);
        map.Bars.Clear();
        var moving = new List<(double Start, double End)>();
        for (var k = 1; k < map.Route.Count; k++)
            if (Math.Abs(map.Route[k].Lane - map.Route[k - 1].Lane) > 1e-3f)
                moving.Add((map.Route[k - 1].At, map.Route[k].At));
        foreach (var (start, end) in bars)
        {
            var from = start;
            foreach (var (a, b) in moving.Where(m => m.End > start && m.Start < end).OrderBy(m => m.Start))
            {
                if (a - from >= Every)
                    map.Bars.Add((from, a));
                from = Math.Max(from, b);
            }

            if (end - from >= Every)
                map.Bars.Add((from, end));
        }

        // (The label at the aspect change point: after the signal's lamp, before its tick, or over it, whichever's clear first; else the
        // nearest place clear of everything along the signal's side of its track, a little further each way; with none, no label.)
        if (look.Signals.Find(s => s.Ours && s.Distance > look.Front) is { Ours: true } next && map.Masts.FindIndex(m => m.Id == next.Id) is >= 0 and var found && map.Masts[found] is var mast && Math.Abs(mast.Lane) <= Shown)
        {
            var (x, y) = (X(mast.At), Line + Beside * mast.Lane - SignalRise);
            var width = PtcLayout.LabelWidth("ACP");
            var (after, before) = (mast.Way > 0 ? 14f : -14f - width, mast.Way > 0 ? -4f - width : 4f);
            var places = new List<(float, float)> { (after, 2f), (before, 2f), (mast.Way * 5f - width * 0.5f, -5.5f), (after, -5.5f), (before, -5.5f) };
            for (var further = 4f; further <= LabelReach; further += 4f)
                foreach (var dy in (ReadOnlySpan<float>)[2f, -5.5f])
                {
                    places.Add((after + mast.Way * further, dy));
                    places.Add((before - mast.Way * further, dy));
                }

            foreach (var (dx, dy) in places)
                if (!map.Blocks(x + dx, y + dy - PtcLayout.LabelHeight, x + dx + width, y + dy, mast))
                {
                    map.Label = (mast.Id, mast.At, mast.Lane, dx, dy - SignalRise, "ACP");
                    break;
                }
        }
    }

    /// The tracks beside our line, each in its lane (those there's room for), and each turnout's leg: from its points to the lane it
    /// leads to, an arrow at its end (over a crossover, none; to a lane there's no room for, a short arrow toward it); set against the
    /// train ahead of it, red and flashing.
    private static void Tracks(ImDrawListPtr d, PtcLayout map, bool flash)
    {
        foreach (var t in map.Tracks)
            if (Math.Abs(t.Lane) <= Shown)
                d.AddLine(P(X(t.Start), Line + Beside * t.Lane), P(X(t.End), Line + Beside * t.Lane), Beyond, 2.5f * K);

        foreach (var t in map.Turns)
        {
            if (Math.Abs(t.FromLane) > Shown)
                continue;
            var (x0, y0, x1, y1) = (X(t.From), Line + Beside * t.FromLane, X(t.To), Line + Beside * t.ToLane);
            var kind = t.Kind;
            var colour = t.Against && flash ? Red : Rgba.White;
            var (dx, dy) = (x1 - x0, y1 - y0);
            var length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 0.5f)
                continue;
            (dx, dy) = (dx / length, dy / length);
            if (kind == PtcLayout.TurnKind.Crossover)
            {
                d.AddLine(P(x0, y0), P(x1, y1), colour, 2f * K);
                continue;
            }

            var (bx, by) = (x1 - dx * Arrow, y1 - dy * Arrow);
            d.AddLine(P(x0, y0), P(bx + dx * 0.5f, by + dy * 0.5f), colour, 2f * K);
            d.AddTriangleFilled(P(x1, y1), P(bx - dy * Barb, by + dx * Barb), P(bx + dy * Barb, by - dx * Barb), colour);
        }

        // (A diamond: a line on the slant across the lanes there, on our line every lane; beside it, those on its side, from our line
        // out (at least one lane's).)
        foreach (var (at, side) in map.Diamonds)
        {
            var ours = map.LaneAt(at);
            var lanes = map.Tracks.Where(t => t.Start - 1.0 <= at && at <= t.End + 1.0 && Math.Abs(t.Lane) <= Shown && (side == 0 || (t.Lane - ours) * side > 0f)).Select(t => t.Lane)
                .Append(side == 0 ? ours : ours + side).ToList();
            var (near, far) = side == 0 ? (lanes.Min() - 0.8f, lanes.Max() + 0.8f) : side < 0 ? (lanes.Min() - 0.8f, ours - 0.4f) : (ours + 0.4f, lanes.Max() + 0.8f);
            var x = X(at);
            d.AddLine(P(x - 4f, Line + Beside * near), P(x + 4f, Line + Beside * far), Rgba.White, 2f * K);
        }
    }

    /// A speed restriction's or a work zone's bar over our line, from one place to another across (pixels), white ticks down from its
    /// ends to the line.
    private static void Bar(ImDrawListPtr d, Route route, float x0, float x1)
    {
        route.Draw(d, x0, x1, Red, 3f * K, -BarRise);
        d.AddLine(P(x0 - 2f, route.Y(x0)), P(x0, route.Y(x0) - BarRise), Rgba.White, 1.5f * K);
        d.AddLine(P(x1, route.Y(x1) - BarRise), P(x1 + 2f, route.Y(x1)), Rgba.White, 1.5f * K);
    }

    /// A signal over its track: a tick at its place, a stick from it the way it governs, and a lamp at the stick's end; a thin black edge
    /// round it, over whatever's drawn there.
    private static void Mast(ImDrawListPtr d, float x, float lane, int way)
    {
        var y = Line + Beside * lane - SignalRise;
        foreach (var (colour, edge) in (ReadOnlySpan<(Rgba, float)>)[(Rgba.Black, 1f), (Rgba.White, 0f)])
        {
            d.AddLine(P(x, y - 2.5f - edge * 0.5f), P(x, y + 2.5f + edge * 0.5f), colour, (1.5f + edge) * K);
            d.AddLine(P(x, y), P(x + way * 7.5f, y), colour, (1.5f + edge) * K);
            d.AddCircleFilled(P(x + way * 9.5f, y), (2.3f + edge * 0.5f) * K, colour);
        }
    }
}

/// The PTC map's track laid out along its strip (PtcScreen.Lay): what's drawn there, as plain data. Places along the strip are metres
/// from the cab (behind it, less than nought); lanes count from the middle one's down (up, less than nought), our line's moving
/// between them.
public sealed class PtcLayout
{
    /// A track drawn in a lane: its line (the least id of the segments it's made of), its lane, from and to where it's drawn, whether
    /// our line runs on it, and its segments.
    public readonly record struct Track(int Line, float Lane, double Start, double End, bool Ours, int[] Segments);

    /// What a turnout's leg is drawn as: from its points to the lane it leads to, an arrow at its end (Branch); from a crossover's points
    /// to its others (Crossover); a short arrow the way it goes, leading off the map's tracks (Stub).
    public enum TurnKind { Branch, Crossover, Stub }

    /// A turnout's leg: from its points (where, and in what lane) to where it's drawn to, what it's drawn as, its junction and its
    /// points' node, whether the turnout's set for it, whether our line takes it, and whether it's set against the train ahead of it.
    public readonly record struct Turn(double From, float FromLane, double To, float ToLane, TurnKind Kind, int Junction, int Node, bool Set, bool Taken, bool Against);

    /// A signal: where, the lane of the track it governs, the way it governs (1: on along the strip, -1 back), its id, and whether it's
    /// one of ours (for trains going the way the cab looks, on our line).
    public readonly record struct Mast(double At, float Lane, int Way, int Id, bool Ours);

    /// From and to where the strip has track, how far from the cab the train has its way, and how far the lanes are scrolled across
    /// (lanes, down) for our line under the cab to be on the strip.
    public double From { get; init; }
    public double To { get; init; }
    public double Held { get; set; }
    public float Scroll { get; set; }

    /// Our line's lane along the strip: knots (straight from one to the next; before the first and past the last, as they are).
    public List<(double At, float Lane)> Route { get; } = [];

    public List<Track> Tracks { get; } = [];
    public List<Turn> Turns { get; } = [];
    public List<Mast> Masts { get; } = [];

    /// Where another line crosses track near ours (a diamond): where along the strip, and which side of our line (-1 over, 1 under;
    /// nought, on it).
    public List<(double At, int Side)> Diamonds { get; } = [];

    /// Where a bar's drawn over our line: a speed restriction or a work zone.
    public List<(double Start, double End)> Bars { get; } = [];

    /// The aspect change point's label: the signal's, at its place and lane, so far across and down from there (layout units; down to
    /// its foot), and what it says.
    public (int Mast, double At, float Lane, float Dx, float Dy, string Text)? Label { get; set; }

    /// A label's size (layout units), how high its capitals stand, and about how wide it is.
    public const float LabelSize = 12f, LabelHeight = 9f;

    public static float LabelWidth(string text) => text.Length * LabelSize * 0.72f;

    /// Where things are drawn across the screen (layout units): a place along the strip, and a lane.
    public static float XOf(double at) => (float)((at + Ptc.Behind) / (Ptc.Behind + Ptc.Ahead) * 1024.0);

    public static float YOf(float lane) => 383f + 15.4f * lane;

    /// Whether a box on the screen (layout units) comes within a little of anything drawn: a track, a leg, our line, or a signal (but
    /// one).
    public bool Blocks(float left, float top, float right, float foot, Mast? but = null)
    {
        const float clear = 0.5f;
        (left, top, right, foot) = (left - clear, top - clear, right + clear, foot + clear);
        bool Line(float x0, float y0, float x1, float y1, float half)
        {
            var steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(x1 - x0), MathF.Abs(y1 - y0))) + 1;
            for (var k = 0; k <= steps; k++)
            {
                var (x, y) = (x0 + (x1 - x0) * k / steps, y0 + (y1 - y0) * k / steps);
                if (x >= left - half && x <= right + half && y >= top - half && y <= foot + half)
                    return true;
            }

            return false;
        }

        foreach (var t in Tracks)
            if (Line(XOf(t.Start), YOf(t.Lane), XOf(t.End), YOf(t.Lane), 1.25f))
                return true;
        foreach (var t in Turns)
            if (Line(XOf(t.From), YOf(t.FromLane), XOf(t.To), YOf(t.ToLane), 2.5f))
                return true;
        for (var k = 1; k < Route.Count; k++)
            if (Line(XOf(Route[k - 1].At), YOf(Route[k - 1].Lane), XOf(Route[k].At), YOf(Route[k].Lane), 1.5f))
                return true;
        foreach (var m in Masts)
            if (m != but && Line(XOf(m.At), YOf(m.Lane) - 5.5f, XOf(m.At) + m.Way * 12f, YOf(m.Lane) - 5.5f, 3f))
                return true;
        return false;
    }

    /// How far across each dispatch board page's strip's lanes were last moved to meet the rest (Lay), for them to stay where they were as the
    /// cab goes from one page onto the next.
    public sealed class Memory
    {
        public Dictionary<int, float> Lanes { get; } = [];

        public void Clear() => Lanes.Clear();
    }

    /// Our line's lane at a place along the strip.
    public float LaneAt(double at)
    {
        if (Route.Count == 0)
            return 0f;
        var k = Route.FindIndex(n => n.At > at);
        if (k == 0)
            return Route[0].Lane;
        if (k < 0)
            return Route[^1].Lane;
        var (a, b) = (Route[k - 1], Route[k]);
        return b.At - a.At < 1e-9 ? b.Lane : (float)(a.Lane + (b.Lane - a.Lane) * (at - a.At) / (b.At - a.At));
    }
}
