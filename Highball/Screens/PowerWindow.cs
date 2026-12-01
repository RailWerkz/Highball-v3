using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F3 in a game: the driven train's engines, each its own (LocoSystems), named with its place in its consist (lead, trailing, remote):
/// its battery switch and breakers, its isolation switch, its engine started or shut down, and what it's doing (its engine, its supply,
/// its computer, its sand, why it last stopped); every engine started (a little apart, each on line once it runs) or shut down at once;
/// and, with remotes, its distributed power (DistributedPower). Every switch is a command (LocoCommand, DpCommand).
public sealed class PowerWindow
{
    public bool Shown { get; private set; }

    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F3, false))
            Shown = !Shown;
    }

    public void Draw(float2 size, Train? train, Action<Command> send)
    {
        if (!Shown || train is null)
            return;
        var width = S(340f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.2f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(28f), 0f), ImGuiCond.Always);
        var shown = Shown;
        if (!ImGui.Begin("Power###power", ref shown, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            Shown = shown;
            ImGui.End();
            return;
        }

        Shown = shown;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(6f)));
        var half = new float2((width - S(6f)) * 0.5f, 0f);
        if (ImGui.Button("Start all", half))
            send(new LocoCommand(train.Id, LocoCommand.AllEngines, LocoAction.Start));
        ImGui.SameLine();
        if (ImGui.Button("Shut down all", half))
            send(new LocoCommand(train.Id, LocoCommand.AllEngines, LocoAction.Stop));

        if (train.Dp.Remotes.Count > 0)
            Distributed(train, width, send);
        for (var i = 0; i < train.Cars.Count; i++)
            if (train.Cars[i].Systems is { } systems)
                Engine(train, i, systems, width, send);
        ImGui.PopStyleVar();
        ImGui.End();
    }

    /// The train's distributed power: its mode (and in Independent the remotes' own throttle or dynamic brake), every remote linked or
    /// unlinked, and each remote set up or not, with how its link stands, its radio path, and what it's doing.
    private static void Distributed(Train train, float width, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        var dp = train.Dp;
        void Do(DpAction action, int remote = 0, int value = 0) => send(new DpCommand(train.Id, action, remote, value));

        ImGui.Separator();
        ImGui.Text("Distributed power");
        var half = new float2((width - S(6f)) * 0.5f, 0f);
        if (Segment("Synchronous##dpmode", dp.Mode == DpMode.Synchronous, half, Accent))
            Do(DpAction.Mode, value: (int)DpMode.Synchronous);
        ImGui.SameLine();
        if (Segment("Independent##dpmode", dp.Mode == DpMode.Independent, half, Accent))
            Do(DpAction.Mode, value: (int)DpMode.Independent);
        if (dp.Mode == DpMode.Independent)
        {
            var (notch, dynamic) = (dp.RemoteNotch, dp.RemoteDynamic);
            ImGui.SetNextItemWidth(half.X);
            if (ImGui.SliderInt("##dpnotch", ref notch, 0, TrainControls.Notches, notch == 0 ? "Remote idle" : "Remote notch %d"))
                Do(DpAction.RemoteNotch, value: notch);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(half.X);
            if (ImGui.SliderInt("##dpdynamic", ref dynamic, 0, TrainControls.Notches, dynamic == 0 ? "Remote dynamic off" : "Remote dynamic %d"))
                Do(DpAction.RemoteDynamic, value: dynamic);
        }

        if (ImGui.Button("Link all", half))
            Do(DpAction.LinkAll);
        ImGui.SameLine();
        if (ImGui.Button("Unlink all", half))
            Do(DpAction.UnlinkAll);

        for (var k = 0; k < dp.Remotes.Count; k++)
        {
            var r = dp.Remotes[k];
            if (Segment(string.Create(inv, $"Remote at car {r.Group.Head + 1}##dpsetup{k}"), r.Link != DpLink.NotSetUp, new float2(width, 0f), Accent))
                Do(DpAction.SetUp, k);
            var link = r.Link switch
            {
                DpLink.Linked when r.CommLost => "Comm lost: idling, brake valve cut out",
                DpLink.Linked when r.Quiet >= DistributedPower.InterruptedAfter => string.Create(inv, $"Linked, comm interrupted {r.Quiet:0} s"),
                DpLink.Linked => string.Create(inv, $"Linked, {r.RoundTrip:0.0} s round trip"),
                DpLink.Linking => "Linking",
                DpLink.SetUp when r.Failed => "Link failed: no answer",
                DpLink.SetUp => "Set up, not linked",
                _ => "Not set up",
            };
            var sight = r.Sight switch { Sight.Clear => "line of sight clear", Sight.Grazing => "ground close under the path", _ => "terrain in the way" };
            var applied = r.Applied;
            var doing = applied.Emergency ? "Emergency" : applied.Dynamic > 0.0 ? string.Create(inv, $"Dynamic {applied.Dynamic * 100.0:0}%")
                : applied.Notch > 0 ? string.Create(inv, $"Notch {applied.Notch}") : "Idle";
            Say(r.CommLost || r.Failed ? Stop : TextDim, link);
            Say(TextDim, string.Create(inv, $"{Units.Length(r.Distance)}, {r.Signal * 100.0:0}% signal, {sight}"));
            if (r.Link == DpLink.Linked)
                Say(TextDim, string.Create(inv, $"{doing}    Brake pipe {applied.BrakePipe:0} psi"));
        }
    }

    /// An engine's place in the train's consists: the lead's first unit, a unit trailing it, or a remote's (its first, or trailing it).
    private static string RoleOf(Train train, int car)
    {
        if (train.Dp.Lead is { } lead && lead.Units.Contains(car))
            return car == lead.Head ? "Lead" : "Trailing";
        for (var k = 0; k < train.Dp.Remotes.Count; k++)
            if (train.Dp.Remotes[k].Group is var g && g.Units.Contains(car))
                return car == g.Head ? $"Remote {k + 1}" : $"Remote {k + 1}, trailing";
        return "";
    }

    /// One engine: its switches, its engine's start and stop, and what it's doing.
    private static void Engine(Train train, int car, LocoSystems s, float width, Action<Command> send)
    {
        var inv = CultureInfo.InvariantCulture;
        void Do(LocoAction action) => send(new LocoCommand(train.Id, car, action));

        ImGui.Separator();
        ImGui.Text(string.Create(inv, $"{car + 1}  {train.Cars[car].Def.Name}    {RoleOf(train, car)}"));
        var quarter = new float2((width - S(18f)) / 4f, 0f);
        foreach (var (label, on, action) in new[] { ("Battery", s.Battery, LocoAction.Battery), ("Control", s.ControlBreaker, LocoAction.Control),
                     ("Fuel pump", s.FuelPumpBreaker, LocoAction.FuelPump), ("Lights", s.LightsBreaker, LocoAction.Lights) })
        {
            if (action != LocoAction.Battery)
                ImGui.SameLine();
            if (Segment($"{label}##{action}{car}", on, quarter, Accent))
                Do(action);
        }

        if (Segment($"Start/stop##isolate{car}", !s.OnLine, quarter, Accent) && s.OnLine)
            Do(LocoAction.Isolation);
        ImGui.SameLine();
        if (Segment($"Run##isolate{car}", s.OnLine, quarter, Accent) && !s.OnLine)
            Do(LocoAction.Isolation);
        ImGui.SameLine();
        if (ImGui.Button($"Start##start{car}", quarter))
            Do(LocoAction.Start);
        ImGui.SameLine();
        if (ImGui.Button($"Shut down##stop{car}", quarter))
            Do(LocoAction.Stop);

        var engine = s.State switch
        {
            EngineState.Running => string.Create(inv, $"Running  {s.Rpm:0} rpm"),
            EngineState.Priming => string.Create(inv, $"Priming  {s.StateLeft:0} s"),
            EngineState.Cranking => string.Create(inv, $"Cranking  {s.StateLeft:0} s"),
            EngineState.Stopping => "Shutting down",
            _ => "Stopped",
        };
        var computer = s.ComputerReady ? "Computer ready" : s.ControlPowered ? "Computer booting" : "Computer off";
        Say(TextDim, string.Create(inv, $"{engine}    {s.Volts:0} V  {s.Amps:0} A  {s.Charge * 100.0:0}%"));
        Say(TextDim, string.Create(inv, $"{computer}    Sand {s.SandShare * 100.0:0}%"));
        if (NoticeOf(s.Notice) is { } notice)
            Say(Stop, notice);
    }

    /// A line of text in a colour, as it is (ImGui takes text as a printf format: its percent signs doubled, so "87% signal" isn't read
    /// as one).
    private static void Say(Rgba colour, string text) => ImGui.TextColored(colour.Float4, text.Replace("%", "%%"));

    /// What a notice says.
    private static string? NoticeOf(LocoNotice notice) => notice switch
    {
        LocoNotice.ControlPowerLost => "Control power lost: engine shut down",
        LocoNotice.FuelPumpOff => "Fuel pump off: engine shut down",
        LocoNotice.NoBattery => "Can't start: battery off",
        LocoNotice.NoControlPower => "Can't start: no control power",
        LocoNotice.ComputerBooting => "Can't start: computer booting",
        LocoNotice.NoFuelPump => "Can't start: fuel pump breaker out",
        LocoNotice.OnLine => "Can't start: isolation switch at run",
        _ => null,
    };
}
