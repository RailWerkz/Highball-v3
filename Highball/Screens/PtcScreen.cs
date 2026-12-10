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
///   the map: the track strip, Behind to Ahead along the track (the way on as its turnouts are set), the cab a fifth of the way across:
///   its curves along a line at the top, its height as a filled profile with the train on it, the train's length under a grey box, the
///   tracks close beside the line and a tick to each from where it leaves the line, the grade crossings (cyan ticks), the named places,
///   where the train would stop braking now and where it would be warned from (a red line and a yellow: SD and WD ahead); each lower
///   limit ahead than the train's under a red bar over the line (one of nothing, hatched red); the mileposts along the profile's foot
///   (each whole mile, from the milepost signs by the track: Ptc.Look.WholeMiles); under it SD and WD (feet, or miles from a mile on),
///   the milepost
///   the train's front is at and what track it's on, and the next target (that lower limit);
///   its distances blank, and it grey and hatched over, while it's not enforcing; not yet told which track it's on, no map;
///   the consist: what the crew have the train as; and the pages it's started up through (PtcPage).
///   its signals (Ptc.See), a mast and head each; past one at restricted speed, the line yellow and hatched about; past one at stop,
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
                    Map(d, font, railway, look with { Track = on.OnTrack }, active, on.Stopping, on.Warned);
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
    private static void Map(ImDrawListPtr d, ImFontPtr font, Railway railway, Ptc.Look look, bool active, double? sd, double? wd)
    {
        foreach (var y in (ReadOnlySpan<float>)[335.5f, 430f])
            d.AddRectFilled(P(0f, y - 0.625f), P(Size.X, y + 0.625f), Rule, 0f, ImDrawFlags.None);

        // (The strip, from the cab: its own front, the way it faces.)
        var (ahead, behind) = (look.Ahead, look.Behind);
        var heights = Profile(d, railway, look, active ? Cyan : Idle);
        var (from, to) = (behind.Count > 0 ? Math.Max(-behind[^1].End, -Behind) : 0.0, ahead.Count > 0 ? Math.Min(ahead[^1].End, Ahead) : 0.0);
        d.AddLine(P(X(from), Line), P(X(to), Line), active ? Green : Beyond, 3f * K);
        Curves(d, look, X(from), X(to));
        if (active)
            Limits(d, look);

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

        Tracks(d, railway, look, from, to);

        // (The signals: a mast and its head, below the line for trains this way, above for the other; the next one's the one to watch.)
        var next = true;
        foreach (var signal in look.Signals)
        {
            var (x, way) = (X(signal.Distance), signal.Ours ? 1f : -1f);
            if (x >= 0f && x <= Size.X)
            {
                var y = Line + way * 13f;
                d.AddLine(P(x, y - 5f), P(x, y + 5f), Rgba.White, 1.5f * K);
                d.AddLine(P(x, y), P(x + way * 10f, y), Rgba.White, 1.5f * K);
                d.AddCircleFilled(P(x + way * 12f, y), 4f * K, Rgba.White);
                if (next && signal.Ours && signal.Distance > look.Front)
                    Text(d, font, 15f, x + 20f, y + 5f, Rgba.White, "ACP");
            }

            next &= !signal.Ours || signal.Distance <= look.Front;
        }

        // (A switch to see to: flashing.)
        if (active && System.Environment.TickCount64 / 500 % 2 == 0)
            foreach (var stop in look.Stops)
                if (stop.Kind == TargetKind.Switch && X(stop.Distance) is >= 0f and var x && x <= Size.X)
                    d.AddCircleFilled(P(x, Line), 7f * K, Ours);

        // (The grade crossings, and the named places.)
        foreach (var at in look.Crossings)
            if (X(at) is >= 0f and var x && x <= Size.X)
                d.AddLine(P(x, Line - 9f), P(x, Line + 9f), Cyan, 2f * K);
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

    /// The dispatcher's orders. What the signals hold the train to: restricted speed, the line yellow and hatched about; a stop, red and hatched on from it.
    /// Each lower limit ahead of the train than the one it's under (or any, where it's under none): a red bar over the line; one of
    /// nothing, marked off in red, hatched, the line under it red.
    private static void Limits(ImDrawListPtr d, Ptc.Look look)
    {
        foreach (var (start, end, order) in look.Orders)
        {
            var (x0, x1) = (Math.Clamp(X(start), 0f, Size.X), Math.Clamp(X(end), 0f, Size.X));
            if (x1 <= x0)
                continue;
            if (order.Kind == OrderKind.Slow)
                d.AddLine(P(x0, Line), P(x1, Line), Ours, 3f * K);
            else
                d.AddLine(P(x0, Line - 26f), P(x1, Line - 26f), Red, 4f * K);
        }

        foreach (var (start, end) in look.Slow)
        {
            var (x0, x1) = (Math.Clamp(X(start), 0f, Size.X), Math.Clamp(X(end), 0f, Size.X));
            if (x1 <= x0)
                continue;
            Hatch(d, x0, x1, Ours, Line - 23f, Line + 23f);
            d.AddLine(P(x0, Line), P(x1, Line), Ours, 3f * K);
        }

        if (!look.Reversing && look.Stops.Find(s => s.Kind is TargetKind.Stop or TargetKind.Authority) is { Kind: TargetKind.Stop or TargetKind.Authority } stop && X(stop.Distance + Ptc.StopShort) is var from && from < Size.X)
        {
            Hatch(d, Math.Max(from, 0f), Size.X, Red);
            d.AddLine(P(Math.Max(from, 0f), Line), P(look.Ahead.Count > 0 ? Math.Min(X(look.Ahead[^1].End), Size.X) : Size.X, Line), Red, 3f * K);
        }

        foreach (var limit in look.Limits)
        {
            var (x0, x1) = (Math.Clamp(X(limit.Start), 0f, Size.X), Math.Clamp(X(limit.End), 0f, Size.X));
            if (limit.Start <= look.Front || limit.Mph >= (look.Current ?? double.MaxValue) || x1 <= x0 || limit.Restricted)
                continue;
            if (limit.Mph > 0.0)
            {
                d.AddLine(P(x0, Line - 26f), P(x1, Line - 26f), Red, 4f * K);
                continue;
            }

            Hatch(d, x0, x1, Red);
            d.AddLine(P(x0, Line), P(x1, Line), Red, 3f * K);
        }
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

    /// How far along the line a tick from it to a track beside it goes, and how far to the side that's drawn (pixels).
    private const float Splay = 9f, Beside = 15.4f;

    /// How close to the line a track off it's followed beside it, and how far apart they're looked at to tell (metres).
    private const double Close = 60.0, Every = 25.0;

    /// A stretch of the line along the strip, the way the strip runs: its leg (that way), from and to (metres from the cab), how far
    /// along its leg it starts, and whether it runs to its leg's end (a node).
    private readonly record struct Run(Leg Leg, double Start, double End, double Along, bool AtEnd);

    /// Every turnout on the line (from the strip's start to its end, metres from the cab), facing or trailing: a tick from it to the track
    /// off it, and that beside the line, to its side, as far as it keeps close or comes back to the line (a siding).
    private static void Tracks(ImDrawListPtr d, Railway railway, Ptc.Look look, double from, double to)
    {
        var runs = new List<Run>();
        for (var k = look.Behind.Count - 1; k >= 0; k--)
        {
            var s = look.Behind[k];
            if (s.Start < -from)
                runs.Add(new Run(s.Leg.Reversed, -s.End, -s.Start, s.Leg.Length - s.To, s.From <= 1e-6));
        }

        foreach (var s in look.Ahead)
            if (s.Start < to)
                runs.Add(new Run(s.Leg, s.Start, s.End, s.From, s.To >= s.Leg.Length - 1e-6));

        // (Where the line passes each node, metres from the cab; and where it goes, a place every so often.)
        var nodes = new Dictionary<int, double>();
        var line = new List<(double At, double X, double Z)>();
        foreach (var r in runs)
        {
            if (r.AtEnd)
                nodes[r.Leg.End.Id] = r.End;
            for (var m = Math.Max(r.Start, line.Count > 0 ? line[^1].At + Every : r.Start); m < r.End; m += Every)
            {
                var p = railway.Place(r.Leg, r.Along + m - r.Start).At;
                line.Add((m, p.X, p.Z));
            }
        }

        var sides = new List<(float X0, float X1, float Side)>();
        var ticks = new List<(float X, float Way, float Side)>();
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var on = i + 1 < runs.Count ? runs[i + 1].Leg : railway.Onward(run.Leg, look: true);
            if (!run.AtEnd || run.End < from || run.End > to || on is not { } next)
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
                var (end, back) = Follow(railway, other, nodes, line, run.End, 1, to);
                sides.Add((x + Splay, back ? X(end) - Splay : X(end), side));
                ticks.Add((x, 1f, side));
            }
            else if (railway.Branches(next.Reversed) is { Count: 2 } backs)
            {
                // (Trailing: the other way back, and the track off it behind.)
                var other = backs[0] == run.Leg.Reversed ? backs[1] : backs[0];
                var side = Lean(other) - Lean(run.Leg.Reversed) >= 0.0 ? -1f : 1f;
                var (end, back) = Follow(railway, other, nodes, line, run.End, -1, from);
                sides.Add((back ? X(end) + Splay : X(end), x - Splay, side));
                ticks.Add((x, -1f, side));
            }
        }

        // (The tracks on each side, those that run on from one another or over each other one; then the ticks to them.)
        foreach (var of in (float[])[-1f, 1f])
        {
            (float From, float To)? open = null;
            void Put()
            {
                if (open is { } one)
                    d.AddLine(P(Math.Max(one.From, 0f), Line + of * Beside), P(Math.Min(one.To, Size.X), Line + of * Beside), Beyond, 2.5f * K);
            }

            foreach (var (x0, x1, _) in sides.Where(s => s.Side == of && s.X1 > s.X0 && s.X1 > 0f && s.X0 < Size.X).OrderBy(s => s.X0))
                if (open is { } one && x0 <= one.To + 1f)
                    open = (one.From, Math.Max(one.To, x1));
                else
                {
                    Put();
                    open = (x0, x1);
                }

            Put();
        }

        foreach (var (x, way, side) in ticks)
            d.AddLine(P(x, Line), P(x + way * Splay, Line + side * (Beside + 1f)), Rgba.White, 2.5f * K);
    }

    /// Where along the line (metres from the cab) a track off it at a turnout stops keeping close beside it, followed ahead (1) or back
    /// (-1) to a limit, as its turnouts are set; and whether that's where it comes back to the line.
    private static (double End, bool Back) Follow(Railway railway, Leg leg, Dictionary<int, double> nodes, List<(double At, double X, double Z)> line,
        double start, int way, double limit)
    {
        var end = start;
        if (line.Count == 0)
            return (end, false);
        // (The place on the line it's beside, kept up with as it's followed.)
        var by = line.FindIndex(p => p.At >= start) is >= 0 and var first ? first : line.Count - 1;
        double Off(int k, double x, double z) => (line[k].X - x) * (line[k].X - x) + (line[k].Z - z) * (line[k].Z - z);
        foreach (var s in Ptc.Walk(railway, leg, 0.0, Math.Abs(limit - start) + Close))
        {
            for (var along = Every * 0.5; along < s.To; along += Every)
            {
                var p = railway.Place(s.Leg, along).At;
                while (by + way >= 0 && by + way < line.Count && Off(by + way, p.X, p.Z) <= Off(by, p.X, p.Z))
                    by += way;
                if (Off(by, p.X, p.Z) > Close * Close)
                    return (end, false);
                end = way > 0 ? Math.Max(end, line[by].At) : Math.Min(end, line[by].At);
            }

            if (s.To >= s.Leg.Length - 1e-6 && nodes.TryGetValue(s.Leg.End.Id, out var m) && way * (m - start) > 1e-6)
                return (m, true);
        }

        return (end, false);
    }
}
