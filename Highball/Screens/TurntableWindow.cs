using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A turntable clicked in a game, down the right of the screen where a vehicle's window is (SidePanel): the table drawn from above, north
/// up, its bridge as it's turned and what's standing on it and round it, and every track on its rim numbered clockwise, each clicked to
/// turn the bridge to it (green, lined up; amber, on its way there; red, a train on it); how it stands; and the bridge turned by hand while
/// a key's held, round end for end, or stopped. Each is a command to the host.
public sealed class TurntableWindow
{
    private const float Wide = SidePanel.Wide, Margin = SidePanel.Margin, PlanTall = 440f, PlanRim = 122f, PlanOut = 182f, PlanDisc = 13f;

    /// How often a held key's sent (seconds: sooner than MovingBridges gives up on it).
    private const double Resend = 0.2;

    /// The operator's house on the bridge (metres, in its model's axes: across, along), and half its bridge's width.
    private const double HouseX0 = 2.4, HouseX1 = 3.8, HouseZ0 = 7.8, HouseZ1 = 10.0, HalfWide = 1.9;

    private readonly SidePanel _panel = new();
    private RouteObject? _shown;
    private BridgeOrder? _held;
    private double _sentAt;

    /// How much of the screen's right it covers.
    public float Covers => _panel.Covers;

    /// A vehicle by it, from its middle (east, south; metres), the way it faces, how long it is, and whether it's an engine.
    public readonly record struct Near(double X, double Z, double WayX, double WayZ, double Length, bool Engine);

    /// Drawn for a turntable (none: slid out), with the vehicles by it, what's done with a command, what's done when it's closed, and the
    /// room down the screen it fills.
    public void Draw(float2 size, RouteObject? table, Simulation simulation, IReadOnlyList<Near> near, Action<Command> send, Action close, float top, float bottom)
    {
        var showing = table is not null;
        if (showing)
            _shown = table;
        if (!_panel.Update(showing) || _shown is not { } shown || MovingModels.Of(shown) is not { Rim: { } rim })
        {
            _held = null;
            return;
        }

        var bridges = simulation.Railway.Bridges;
        var state = bridges.StateOf(shown.Id);
        var tracks = bridges.RimOf(shown);
        var (first, last) = state is { Lock: < 1.0 } ? (null, null) : bridges.LinedUp(shown);
        void Order(BridgeOrder order, double bearing = 0.0) => send(new BridgeCommand(shown.Id, order, bearing, shown.Tile));

        _panel.Draw("##turntable", size, top, bottom, showing, (draw, at, k, box) =>
        {
            if (Head(draw, at, k, tracks, state, first, last) && showing)
                close();
            Plan(draw, at + new float2(Margin, 92f) * k, k, shown, rim, tracks, simulation, near, state, first, last, bearing => Order(BridgeOrder.To, bearing));
            _panel.Page("##turntablepage", at, box, k, 92f + PlanTall, page =>
            {
                BridgeOrder? holding = null;
                page.Pair(a => Hold(a, "left", "Turn left", BridgeOrder.Left), b => Hold(b, "right", "Turn right", BridgeOrder.Right));
                void Hold(Column on, string id, string words, BridgeOrder order)
                {
                    on.Keys(id, new KeyOf(words, _held == order));
                    if (ImGui.IsItemActive())
                        holding = order;
                }

                // (Told over and over while it's held; let go, stopped.)
                var now = ImGui.GetTime();
                if (holding is { } turning && (_held != turning || now - _sentAt > Resend))
                {
                    _sentAt = now;
                    Order(turning);
                }
                else if (holding is null && _held is not null)
                    Order(BridgeOrder.Stop);
                _held = holding;
                switch (page.Keys("table", new KeyOf("Turn end for end"), new KeyOf("Stop", Enabled: state is { Target: not null } or { Speed: not 0.0 }, Look: KeyLook.Danger)))
                {
                    case 0:
                        Order(BridgeOrder.Round);
                        break;
                    case 1:
                        Order(BridgeOrder.Stop);
                        break;
                }
            });
        });
    }

    /// A track's number round the rim, and its name if it has one.
    private static string NameOf(List<TrackNetwork.RimEnd> tracks, TrackNetwork.RimEnd end)
    {
        var number = string.Create(CultureInfo.InvariantCulture, $"Track {tracks.FindIndex(t => t.Node == end.Node) + 1}");
        return end.Segment.Name is { Length: > 0 } name ? $"{number}, {name}" : number;
    }

    /// Which track of the rim's a bridge going to an angle is going to (either end's).
    private static TrackNetwork.RimEnd? Going(RouteObject table, List<TrackNetwork.RimEnd> tracks, BridgeState? state)
    {
        if (state?.Target is not { } target)
            return null;
        foreach (var end in tracks)
            if (Math.Abs(Math.IEEERemainder(end.Bearing - table.Heading - target, 180.0)) < 0.2)
                return end;
        return null;
    }

    private bool Head(ImDrawListPtr draw, float2 at, float k, List<TrackNetwork.RimEnd> tracks, BridgeState? state, TrackNetwork.RimEnd? first, TrackNetwork.RimEnd? last)
    {
        var (min, max) = (at + new float2(Margin, Margin) * k, at + new float2(Wide - Margin, 86f) * k);
        Bevel(draw, min, max, Well, true);
        var going = Going(_shown!, tracks, state);
        var (words, colour) = state switch
        {
            { Lock: < 1.0, Speed: 0.0, Target: null, Held: 0 } => ("Stopped, not lined up", Stop),
            { Lock: > 0.0 and < 1.0 } => (going is { } to ? $"Turning to {Lower(NameOf(tracks, to))}" : "Turning", Accent),
            { Lock: <= 0.0 } or { Target: not null } or { Held: not 0 } => (going is { } to ? $"Turning to {Lower(NameOf(tracks, to))}" : "Turning", Accent),
            _ => (first, last) switch
            {
                ({ } a, { } b) => ($"Locked, {Lower(NameOf(tracks, a))} and {Lower(NameOf(tracks, b))}", Clear),
                ({ } a, null) => ($"Locked, {Lower(NameOf(tracks, a))}", Clear),
                (null, { } b) => ($"Locked, {Lower(NameOf(tracks, b))}", Clear),
                _ => ("Not lined up with a track", Stop),
            },
        };
        var type = 26f * k * HeadingScale;
        var tall = Canvas.TextSize(PlateFont, type, "Turntable").Y;
        var y = (min.Y + max.Y - tall - 2f * k - Canvas.TextSize(WordFont, 14f * k, words).Y) * 0.5f;
        draw.AddText(PlateFont, type, new float2(min.X + 16f * k, y), Text, "Turntable");
        Instruments.Words(draw, 14f * k, new float2(min.X + 16f * k, y + tall + 2f * k), colour, words);
        return SidePanel.Cross(draw, new float2(max.X, min.Y), k);

        static string Lower(string name) => "t" + name[1..];
    }

    /// The table from above.
    private static void Plan(ImDrawListPtr draw, float2 at, float k, RouteObject table, double rim, List<TrackNetwork.RimEnd> tracks, Simulation simulation, IReadOnlyList<Near> near,
        BridgeState? state, TrackNetwork.RimEnd? first, TrackNetwork.RimEnd? last, Action<double> to)
    {
        var (min, max) = (at, at + new float2(Wide - Margin * 2f, PlanTall - 6f) * k);
        Bevel(draw, min, max, Well, true);
        var middle = (min + max) * 0.5f;
        var metre = PlanRim * k / (float)rim;
        float2 Point(double x, double z) => middle + new float2((float)x, (float)z) * metre;
        float2 Out(double bearing, float far) => TrackNetwork.WayOf(bearing) is var (x, z) ? middle + new float2((float)x, (float)z) * far : middle;
        draw.PushClipRect(min + new float2(k, k), max - new float2(k, k), true);

        // (Which track the pointer's on: its number, or anywhere along it.)
        var going = Going(table, tracks, state);
        var pointer = ImGui.GetIO().MousePos - middle;
        var over = -1;
        ImGui.SetCursorScreenPos(min);
        var clicked = ImGui.InvisibleButton("##plan", max - min);
        if (ImGui.IsItemHovered() && Length(pointer) is var off && off > PlanRim * k && off < (PlanOut + PlanDisc + 4f) * k)
        {
            var least = 14f * k;
            for (var i = 0; i < tracks.Count; i++)
            {
                var away = Length(Out(tracks[i].Bearing, off) - middle - pointer);
                if (away < least)
                    (over, least) = (i, away);
            }
        }

        // (The pit, its walls, and the ring rail round it.)
        draw.AddCircleFilled(middle, PlanRim * k, Surface, 96);
        draw.AddCircle(middle, PlanRim * k, BevelLight, 96, 3f * k);
        draw.AddCircle(middle, PlanRim * 0.91f * k, BevelLight, 96, k);

        var occupied = simulation.Trains.SelectMany(t => t.Path.Legs).Select(l => l.Segment.Id).ToHashSet();
        for (var i = 0; i < tracks.Count; i++)
        {
            var end = tracks[i];
            var lined = first?.Node == end.Node || last?.Node == end.Node;
            var colour = occupied.Contains(end.Segment.Id) ? Stop : lined ? Clear : going?.Node == end.Node ? Accent : TextDim;
            var way = Out(end.Bearing, 1f) - middle;
            var side = new float2(-way.Y, way.X) * (0.8f * metre);
            foreach (var by in (ReadOnlySpan<float2>)[side, float2.Zero - side])
                draw.AddLine(middle + way * (PlanRim + 2f) * k + by, middle + way * (PlanOut - PlanDisc) * k + by, colour, 1.6f * k);
        }

        // (The bridge: its deck, its two rails out to its ends, and its operator's house, which shows which way round it is.)
        var (wx, wz) = TrackNetwork.WayOf(table.Heading + simulation.Railway.Bridges.Drawn(table.Id));
        float2 On(double x, double z) => Point(wz * x + wx * z, -wx * x + wz * z);
        void Box(double x0, double z0, double x1, double z1, Rgba fill, Rgba edge)
        {
            var (a, b, c, d) = (On(x0, z0), On(x1, z0), On(x1, z1), On(x0, z1));
            draw.AddQuadFilled(a, b, c, d, fill);
            draw.AddQuad(a, b, c, d, edge, k);
        }

        var locked = state is null or { Lock: >= 1.0 } && (first ?? last) is not null;
        var railed = locked ? Clear : state is { Target: not null } or { Speed: not 0.0 } or { Held: not 0 } ? Accent : Stop;
        Box(-HalfWide, -rim + 0.3, HalfWide, rim - 0.3, Well, BevelLight);
        Box(HouseX0, HouseZ0, HouseX1, HouseZ1, TextDim, Text);
        foreach (var x in (ReadOnlySpan<double>)[-0.8, 0.8])
            draw.AddLine(On(x, -rim + 0.1), On(x, rim - 0.1), railed, 1.8f * k);

        // (What's standing there, an engine's front pointed.)
        foreach (var car in near)
        {
            var half = car.Length * 0.5 - 0.3;
            float2 At(double x, double z) => Point(car.X + car.WayZ * x + car.WayX * z, car.Z - car.WayX * x + car.WayZ * z);
            var nose = car.Engine ? 2.2 : 0.0;
            var (a, b, c, d) = (At(-1.5, -half), At(1.5, -half), At(1.5, half - nose), At(-1.5, half - nose));
            var body = car.Engine ? Accent : TextDim;
            draw.AddQuadFilled(a, b, c, d, body);
            if (car.Engine)
                draw.AddTriangleFilled(d, c, At(0.0, half), body);
            draw.AddQuad(a, b, c, d, Well, k);
        }

        for (var i = 0; i < tracks.Count; i++)
        {
            var end = tracks[i];
            var lined = first?.Node == end.Node || last?.Node == end.Node;
            var colour = occupied.Contains(end.Segment.Id) ? Stop : lined ? Clear : going?.Node == end.Node ? Accent : TextDim;
            var disc = Out(end.Bearing, PlanOut * k);
            draw.AddCircleFilled(disc, PlanDisc * k, i == over ? colour : Well, 32);
            draw.AddCircle(disc, PlanDisc * k, colour, 32, (i == over ? 2.4f : 1.6f) * k);
            var number = (i + 1).ToString(CultureInfo.InvariantCulture);
            var tall = Canvas.TextSize(Mono, 14f * k, number).Y;
            Instruments.Figures(draw, 14f * k, new float2(disc.X, disc.Y - tall * 0.5f), i == over ? Well : Text, number, Align.Center);
        }

        // (Which way's north.)
        var north = min + new float2(20f, 34f) * k;
        draw.AddTriangleFilled(north + new float2(0f, -20f) * k, north + new float2(6f, -6f) * k, north + new float2(-6f, -6f) * k, TextDim);
        Instruments.Words(draw, 14f * k, north + new float2(0f, -4f) * k, TextDim, "N", Align.Center);
        draw.PopClipRect();

        if (over < 0)
            return;
        ImGui.SetTooltip(NameOf(tracks, tracks[over]) + (occupied.Contains(tracks[over].Segment.Id) ? ", occupied" : ""));
        if (!clicked)
            return;
        to(tracks[over].Bearing);
        Sfx.Toggle();
    }

    private static float Length(float2 v) => MathF.Sqrt(v.X * v.X + v.Y * v.Y);
}
