using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The coupling selected in a game (a coupler clicked within GameScreen's reach), down the right of the screen where a vehicle's window
/// is (SidePanel). At its head which it is, and a picture of its two cars' ends as they stand, apart as far as they are; the end towards
/// the lead unit on the left, as in the train's pictures (TrainStrips). Between two cars: whether they're coupled and what they're
/// carrying, the pin lifted to uncouple them, and uncoupled, each knuckle opened or shut; the brake pipe drawn across it, its angle
/// cocks as they're turned and its hose joined or parted, each worked under its own car; and each car's own air, let out by its bleed
/// rod. At a train's end: its angle cock and whether it's venting, its car's air, and its knuckle; at its rear, the EOT or flag hung on
/// it. Each is a command (only for whoever may work the train: Simulation.May).
public sealed class CouplingWindow
{
    private const float Wide = SidePanel.Wide, Margin = SidePanel.Margin;
    private readonly SidePanel _panel = new();

    /// The coupling shown (its train, and the coupling: car Coupling and the next; -1 the train's front, its last car its rear), kept
    /// while it slides out; and how much of the screen's right it covers.
    private (Train Train, int Coupling)? _shown;
    public float Covers => _panel.Covers;

    /// One of the cars either side of a coupling: its place, and which of its ends is there (its train's rear's, or its front's).
    private readonly record struct Side(int Car, bool Rear);

    /// Drawn for a coupling of a train (none: slid out), whether the player may work it, what's done with a command, what's done when
    /// it's closed, and the room down the screen it fills (top to bottom).
    public void Draw(float2 size, Train? train, int coupling, bool worked, Action<Command> send, Action close, float top, float bottom)
    {
        var showing = train is not null && coupling >= -1 && coupling < train.Cars.Count;
        if (showing)
            _shown = (train!, coupling);
        if (!_panel.Update(showing) || _shown is not var (shownTrain, shownCoupling) || shownCoupling >= shownTrain.Cars.Count)
            return;
        (train, coupling) = (shownTrain, shownCoupling);

        // (What's on the left and on the right of it: nothing past the train's ends.)
        Side? left = coupling < 0 ? null : new Side(coupling, true), right = coupling >= train.Cars.Count - 1 ? null : new Side(coupling + 1, false);
        var flipped = TrainStrips.Flipped(train);
        if (flipped)
            (left, right) = (right, left);
        _panel.Draw("##coupling", size, top, bottom, showing, (draw, at, k, box) =>
        {
            if (Head(draw, at, k, train, coupling) && showing)
                close();
            Ends(draw, at + new float2(Margin, 92f) * k, k, train, coupling, left, right, flipped);
            _panel.Page("##couplingpage", at, box, k, 230f, page =>
            {
                ImGui.BeginDisabled(!worked);
                if (left is { } a && right is { } b)
                    Between(page, k, train, coupling, a, b, send);
                else
                    End(page, k, train, left, right, send);
                ImGui.EndDisabled();
            });
        });
    }

    private static bool Head(ImDrawListPtr draw, float2 at, float k, Train train, int coupling)
    {
        var inv = CultureInfo.InvariantCulture;
        var (min, max) = (at + new float2(Margin, Margin) * k, at + new float2(Wide - Margin, 86f) * k);
        Bevel(draw, min, max, Well, true);
        var (front, rear) = (coupling < 0, coupling >= train.Cars.Count - 1);
        var name = front ? "Front of train" : rear ? "Rear of train" : string.Create(inv, $"Cars {coupling + 1} and {coupling + 2}");
        var under = front || rear ? string.Create(inv, $"Car {(front ? 1 : coupling + 1)}, {VehicleWindow.NameOf(train.Cars[front ? 0 : coupling])}")
            : $"{VehicleWindow.NameOf(train.Cars[coupling])} and {VehicleWindow.NameOf(train.Cars[coupling + 1])}";
        var type = 26f * k * HeadingScale;
        var tall = Canvas.TextSize(PlateFont, type, name).Y;
        var y = (min.Y + max.Y - tall - 2f * k - Canvas.TextSize(WordFont, 14f * k, under).Y) * 0.5f;
        draw.AddText(PlateFont, type, new float2(min.X + 16f * k, y), Text, name);
        Instruments.Words(draw, 14f * k, new float2(min.X + 16f * k, y + tall + 2f * k), TextDim, under);
        return SidePanel.Cross(draw, new float2(max.X, min.Y), k);
    }

    /// The cars' ends there, at one scale, meeting in the middle; uncoupled, as far apart as they are, and how far.
    private static void Ends(ImDrawListPtr draw, float2 at, float k, Train train, int coupling, Side? left, Side? right, bool flipped)
    {
        const float Metre = 20f, Farthest = 14f;
        var (min, max) = (at, at + new float2(Wide - Margin * 2f, 138f) * k);
        Bevel(draw, min, max, Well, true);
        var both = left is not null && right is not null;
        var apart = both && !train.Coupled[coupling] ? Math.Max(train.Extension[coupling], 0.0) : 0.0;
        var half = MathF.Min((float)apart, Farthest) * Metre * k * 0.5f;
        var (middle, foot) = ((min.X + max.X) * 0.5f, max.Y - 9f * k);
        draw.PushClipRect(min + new float2(k, k), max - new float2(k, k), true);
        draw.AddRectFilled(new float2(min.X, foot - 2f * k), new float2(max.X, foot + k), BevelLight);
        if (left is { } a)
        {
            var car = train.Cars[a.Car];
            VehiclePictures.Draw(draw, car, new float2(middle - half - (float)car.Def.Length * Metre * k, foot), Metre * k, frontRight: car.Reversed != flipped);
        }

        if (right is { } b)
            VehiclePictures.Draw(draw, train.Cars[b.Car], new float2(middle + half, foot), Metre * k, frontRight: train.Cars[b.Car].Reversed != flipped);
        if (apart > 0.05)
        {
            var y = min.Y + 20f * k;
            draw.AddLine(new float2(middle - half, y), new float2(middle + half, y), TextDim, k);
            foreach (var x in new[] { middle - half, middle + half })
                draw.AddLine(new float2(x, y - 6f * k), new float2(x, y + 6f * k), TextDim, k);
            // (Under the line where there's room between them; else over their roofs, on a plate.)
            var words = Units.Length(apart);
            var wide = Canvas.TextSize(Mono, 14f * k, words);
            var under = new float2(middle, y + 8f * k);
            if (wide.X > half * 2f - 6f * k)
                draw.AddRectFilled(under - new float2(wide.X * 0.5f + 5f * k, k), under + new float2(wide.X * 0.5f + 5f * k, wide.Y + k), Well);
            Instruments.Figures(draw, 14f * k, under, Text, words, Align.Center);
        }

        draw.PopClipRect();
    }

    // --- Between two cars. ---

    private static void Between(Column page, float k, Train train, int coupling, Side left, Side right, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var (coupled, hose) = (train.Coupled[coupling], train.Hose[coupling]);
        if (coupled)
        {
            var force = train.CouplerForce[coupling];
            var amount = Units.Imperial ? string.Create(inv, $"{Math.Abs(force) / 4448.2216:0} klbs") : string.Create(inv, $"{Math.Abs(force) / 1000.0:0} kN");
            page.State("Coupled", Clear, force > 1.0 ? "Pulling " + amount : force < -1.0 ? "Pushing " + amount : "Slack");
            if (page.Keys("uncouple", new KeyOf("Uncouple")) == 0)
                send(new UncoupleCommand(train.Id, coupling));
        }
        else
        {
            page.State("Uncoupled", Accent, "");
            // (Each knuckle opened or shut by hand: one open, they couple as they meet.)
            if (train.KnuckleBrokenAt(coupling))
                page.Heading("Knuckles", "Broken", Stop);
            else
                page.Heading("Knuckles");
            page.Pair(a => Knuckle(a, train, left, true, send), b => Knuckle(b, train, right, true, send));
            Fit(page, train, coupling, train.KnuckleBrokenAt(coupling), send);
        }

        var (a, b) = (Cock(train, left), Cock(train, right));
        var venting = !hose && (Venting(train, left) || Venting(train, right));
        var (words, colour) = venting ? ("Venting", Stop)
            : !hose || a == AngleCock.Closed || b == AngleCock.Closed ? ("Cut off here", Accent)
            : a == AngleCock.Partial || b == AngleCock.Partial ? ("Throttled", Accent)
            : ("Air through", Clear);
        page.Heading("Brake pipe", words, colour);
        Pipe(page, k, train, left, right, hose);
        page.Pair(p => Cocks(p, train, left, true, send), p => Cocks(p, train, right, true, send));
        page.Space(3f);
        var far = !hose && Math.Abs(train.Extension[coupling]) > Simulation.HoseJoins;
        if (page.Keys("hose", new KeyOf(hose ? "Part the hose" : far ? "Too far apart to join" : "Join the hose", Enabled: !far)) == 0)
            send(new HoseCommand(train.Id, coupling, !hose));

        page.Heading("Car air");
        page.Pair(p => Air(p, train, left, true, send), p => Air(p, train, right, true, send));
    }

    // --- A train's end. ---

    private static void End(Column page, float k, Train train, Side? left, Side? right, Action<Command> send)
    {
        var side = left ?? right!.Value;
        var vehicle = train.Cars[side.Car];
        if (side.Rear)
        {
            var hung = vehicle.DeviceAt(rear: true);
            var devices = new[] { EndDevice.None, EndDevice.Eot, EndDevice.Flag };
            page.Heading("End of train");
            if (page.Keys("device", new KeyOf("None", hung == EndDevice.None), new KeyOf("EOT", hung == EndDevice.Eot), new KeyOf("Flag", hung == EndDevice.Flag)) is var device and >= 0
                && devices[device] != hung)
                send(new EndDeviceCommand(train.Id, devices[device]));
        }

        var open = Cock(train, side) != AngleCock.Closed;
        page.Heading("Brake pipe", !open ? "Closed" : Venting(train, side) ? "Open, venting" : "Open", !open ? Clear : Stop);
        Pipe(page, k, train, left, right, false);
        Cocks(page, train, side, false, send);
        page.Heading("Car air");
        Air(page, train, side, false, send);

        // (One broken where the train parted stays broken at the end it's left on.)
        var broken = vehicle.KnuckleBroken(side.Rear);
        page.Heading("Knuckle", broken ? "Broken" : "Good", broken ? Stop : Clear);
        Knuckle(page, train, side, false, send);
        Fit(page, train, side.Rear ? train.Cars.Count - 1 : -1, broken, send);
    }

    // --- What's either side. ---

    private static string Named(Side side) => string.Create(CultureInfo.InvariantCulture, $"Car {side.Car + 1}");
    private static AngleCock Cock(Train train, Side side) => train.Cars[side.Car].CockAt(side.Rear);

    /// Whether its angle cock, with no hose on it, is letting its pipe out.
    private static bool Venting(Train train, Side side) => Cock(train, side) != AngleCock.Closed && train.Cars[side.Car].BrakePipe >= 1.0;

    /// A car's angle cock there: closed, partly open or open.
    private static void Cocks(Column page, Train train, Side side, bool named, Action<Command> send)
    {
        page.Label(named ? Named(side) + " angle cock" : "Angle cock");
        var now = Cock(train, side);
        if (page.Keys($"cock{side.Car}", new KeyOf("Closed", now == AngleCock.Closed), new KeyOf("Partial", now == AngleCock.Partial), new KeyOf("Open", now == AngleCock.Open)) is var set and >= 0
            && (AngleCock)set != now)
            send(new CockCommand(train.Id, side.Car, side.Rear, (AngleCock)set));
    }

    /// A car's knuckle there: shut or open.
    private static void Knuckle(Column page, Train train, Side side, bool named, Action<Command> send)
    {
        if (named)
            page.Label(Named(side));
        var open = train.Cars[side.Car].KnuckleOpen(side.Rear);
        if (page.Keys($"knuckle{side.Car}", new KeyOf("Shut", !open), new KeyOf("Open", open)) is var set and >= 0 && set == 1 != open)
            send(new KnuckleOpenCommand(train.Id, side.Car, side.Rear, set == 1));
    }

    private static void Fit(Column page, Train train, int coupling, bool broken, Action<Command> send)
    {
        if (broken && page.Keys("fit", new KeyOf("Fit a new knuckle", Look: KeyLook.Primary)) == 0)
            send(new KnuckleCommand(train.Id, coupling));
    }

    /// A car's own air: its reservoirs (its auxiliary's and its emergency's, where they differ) and its brake cylinder, and its bleed
    /// rod; an engine's main reservoir, with no rod.
    private static void Air(Column page, Train train, Side side, bool named, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var car = train.Cars[side.Car];
        if (named)
            page.Label(Named(side), bright: true);
        if (car.Systems is not null)
            page.Reading("Main reservoir", string.Create(inv, $"{car.MainReservoir:0} psi"));
        else
            page.Reading("Reservoirs", Math.Abs(car.Auxiliary - car.EmergencyReservoir) < 1.0 ? string.Create(inv, $"{car.Auxiliary:0} psi")
                : string.Create(inv, $"{car.Auxiliary:0} / {car.EmergencyReservoir:0} psi"));
        page.Reading("Brake cylinder", string.Create(inv, $"{car.Cylinder:0} psi"), car.Cylinder >= 1.0 ? Stop : null);
        if (car.Systems is null)
            VehicleWindow.Bleed(page, train, side.Car, send);
    }

    /// The brake pipe drawn across it: each car's, lit with air in it and its pressure over it, its angle cock as it's turned (along the
    /// pipe open, across it shut), and its hose, joined to the other's or hanging, what it's venting under it.
    private static void Pipe(Column page, float k, Train train, Side? left, Side? right, bool hose)
    {
        var draw = ImGui.GetWindowDrawList();
        var (from, to, y) = (page.X, page.X + SidePanel.Inside * k, page.Y + 34f * k);
        var middle = (from + to) * 0.5f;
        Rgba Lit(Side side) => train.Cars[side.Car].BrakePipe >= 1.0 ? Clear : TextFaint;
        void Half(Side side, float end, float way)
        {
            // (way: towards the middle from its end, +1 or -1.)
            var (cock, lit) = (Cock(train, side), Lit(side));
            var valve = middle - way * 96f * k;
            var bend = valve + way * 22f * k;
            draw.AddRectFilled(new float2(MathF.Min(end, bend), y - 4f * k), new float2(MathF.Max(end, bend), y + 4f * k), lit);
            var through = cock != AngleCock.Closed ? lit : TextFaint;
            draw.AddRectFilled(new float2(MathF.Min(valve, bend), y - 4f * k), new float2(MathF.Max(valve, bend), y + 4f * k), through);
            if (hose)
                draw.AddBezierCubic(new float2(bend, y), new float2(bend + way * 28f * k, y), new float2(bend + way * 34f * k, y + 28f * k), new float2(middle, y + 28f * k), through, 8f * k);
            else
            {
                var tip = new float2(bend + way * 26f * k, y + 38f * k);
                draw.AddBezierCubic(new float2(bend, y), new float2(bend + way * 20f * k, y), new float2(bend + way * 24f * k, y + 12f * k), tip, through, 8f * k);
                if (Venting(train, side))
                    for (var d = -1; d <= 1; d++)
                        draw.AddLine(tip + new float2(d * 8f, 6f) * k, tip + new float2(d * 13f, 15f) * k, Stop, 2.5f * k);
            }

            var centre = new float2(valve, y);
            draw.AddCircleFilled(centre, 13f * k, Raised, 32);
            draw.AddCircle(centre, 13f * k, BevelLight, 32, k);
            var turned = cock switch { AngleCock.Open => 0f, AngleCock.Partial => MathF.PI * 0.25f, _ => MathF.PI * 0.5f };
            var along = new float2(MathF.Cos(turned), MathF.Sin(turned)) * 12f * k;
            draw.AddLine(centre - along, centre + along, cock == AngleCock.Open ? lit : Accent, 7f * k);
            Instruments.Figures(draw, 14f * k, new float2(end, page.Y + 6f * k), Text, string.Create(CultureInfo.InvariantCulture, $"{train.Cars[side.Car].BrakePipe:0} psi"),
                way > 0f ? Align.Left : Align.Right);
        }

        if (left is { } a)
            Half(a, from, 1f);
        if (right is { } b)
            Half(b, to, -1f);
        if (hose)
            Bevel(draw, new float2(middle - 10f * k, y + 20f * k), new float2(middle + 10f * k, y + 36f * k), Raised, false);
        page.Space(92f);
    }
}
