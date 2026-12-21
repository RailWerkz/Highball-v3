namespace Highball.Sim;

/// Where a distributed power remote stands with the lead: not set up as one (it takes no power, its brake valve cut out), set up and
/// waiting to be linked, being linked (the lead's asked and waits for its answer), or linked.
public enum DpLink : byte { NotSetUp, SetUp, Linking, Linked }

/// Synchronous: every remote does what the lead does. Independent: the remotes take their own throttle or dynamic brake, the brakes
/// still the lead's.
public enum DpMode : byte { Synchronous, Independent }

/// How the radio path between two antennas lies over the ground: clear; the ground inside the radio's Fresnel zone round the line
/// (some signal lost); or the ground across the line itself (only what bends over the top gets through).
public enum Sight : byte { Clear, Grazing, Blocked }

/// What a locomotive's asked to do (by the lead's controls, through its MU cable or by radio): its reverser and notch as the lead's cab
/// has them, its dynamic brake, its sanders; and the brake pipe its consist's brake valve is to hold, and whether it dumps it.
public readonly record struct PowerCommand(int Reverser, int Notch, double Dynamic, bool Sand, double BrakePipe, bool Emergency);

/// What a player asks of a train's distributed power (DpCommand): a remote set up or not, every remote linked or unlinked, every remote
/// set up and linked (Auto), the mode, the remotes' own throttle or dynamic brake (Independent).
public enum DpAction : byte { SetUp, LinkAll, UnlinkAll, Auto, Mode, RemoteNotch, RemoteDynamic }

/// A train's locomotives, worked from the lead (Locotrol-style): those coupled together are one consist, joined by MU cables, every unit
/// in it doing as its first is told; the consist with the train's first locomotive is the lead (its units take the lead's controls);
/// every other is a remote, once it's set up as one and the lead's linked it. The lead sends what the remotes are to do by radio
/// whenever it changes and every CommandEvery besides; each remote does as the last message it heard said, and answers. Its brake valve
/// holds the brake pipe the lead's does from where it is in the train (Train.Step: a reduction reaching the cars near it sooner).
///
/// The radio's a 450 MHz data link (run by the host alone: Radio). A message takes a few tenths of a second, and gets through or not as
/// the path allows: well within ClearRange in the open, less and less out to FullRange, and badly where the ground comes between the two
/// antennas (worked over the terrain, the earth's curve and all: Path). A remote that hears nothing for LostAfter takes the link's lost:
/// it idles and cuts its brake valve out, leaving the brakes to the lead through the pipe.
public sealed class DistributedPower
{
    /// One consist: its units (the train's cars), the first the one it's worked from.
    public sealed record Group(int[] Units)
    {
        public int Head => Units[0];
    }

    /// One remote consist and the radio path to it.
    public sealed class Remote(Group group)
    {
        public Group Group { get; } = group;
        public DpLink Link { get; internal set; }

        /// The link asked for got no answer in LinkTimeout (till it's asked for again).
        public bool Failed { get; internal set; }

        /// The path to it as last worked out: how far (metres), how clear, and the share of messages that get through.
        public double Distance { get; internal set; }
        public Sight Sight { get; internal set; }
        public double Signal { get; internal set; } = 1.0;

        /// Seconds from the lead's message going to the remote's answer coming back, last time one did.
        public double RoundTrip { get; internal set; }

        /// What it's doing, as it last heard.
        public PowerCommand Applied { get; internal set; }

        /// Seconds since the lead last heard from it, and since it last heard from the lead.
        public double Quiet { get; internal set; }
        public double Unheard { get; internal set; }

        /// It's heard nothing for so long it's taken the link as lost.
        public bool CommLost { get; internal set; }

        internal double LinkFor, AskedAgo;
        internal readonly List<(double Left, Message Message)> ToRemote = [], ToLead = [];
    }

    internal enum Kind : byte { Command, Status, LinkRequest, LinkAnswer }

    internal readonly record struct Message(Kind Kind, PowerCommand Command, double Age);

    /// How often the lead sends what it last sent, seconds; how long without a word before comm's shown interrupted, and before a
    /// remote takes it as lost; how long a link's waited for, and how often it's asked for meanwhile; how often the paths are worked out.
    public const double CommandEvery = 1.0, InterruptedAfter = 4.0, LostAfter = 45.0;
    private const double LinkTimeout = 20.0, AskEvery = 2.0, PathEvery = 0.25;

    /// The antennas' height over the railhead, the radio's wavelength (450 MHz), how far it gets through near all the time in the open
    /// and where it's lost altogether (metres), and the earth's radius as radio bends round it (four thirds its own).
    private const double AntennaHeight = 4.9, Wavelength = 0.66, ClearRange = 3500.0, FullRange = 14000.0, EarthRadius = 6371000.0 * 4.0 / 3.0;

    /// A message's least delay, and how much more it may take at random, and on a weak path (seconds).
    private const double LeastDelay = 0.25, MoreDelay = 0.25, WeakDelay = 0.8;

    private readonly Random _random;
    private PowerCommand _sent;
    private double _sentAgo = double.PositiveInfinity, _pathAgo = double.PositiveInfinity;
    private int _remoteNotch, _remoteDynamic;

    private readonly List<Group> _groups = [];

    public Group? Lead { get; private set; }
    public IReadOnlyList<Remote> Remotes { get; private set; } = [];
    public DpMode Mode { get; internal set; }

    /// The remotes' own throttle notch and dynamic brake notch (0 to TrainControls.Notches each), in Independent.
    public int RemoteNotch
    {
        get => _remoteNotch;
        internal set => _remoteNotch = Math.Clamp(value, 0, TrainControls.Notches);
    }

    public int RemoteDynamic
    {
        get => _remoteDynamic;
        internal set => _remoteDynamic = Math.Clamp(value, 0, TrainControls.Notches);
    }

    /// A train's: its consists found (runs of locomotives coupled together), the one with its lead engine (a car's place) the lead;
    /// each message's luck its own (seeded).
    public DistributedPower(IReadOnlyList<TrainCar> cars, int lead, int seed)
    {
        _random = new Random(seed);
        for (var i = 0; i < cars.Count; i++)
        {
            if (!cars[i].IsLocomotive)
                continue;
            var units = new List<int> { i };
            while (i + 1 < cars.Count && cars[i + 1].IsLocomotive)
                units.Add(++i);
            _groups.Add(new Group([.. units]));
        }

        LeadFrom(lead);
    }

    /// The consist with an engine (a car's place) made the lead, every other a remote, none set up yet (its lead's in another cab now).
    public void LeadFrom(int car)
    {
        Lead = _groups.FirstOrDefault(g => g.Units.Contains(car));
        Remotes = [.. _groups.Where(g => g != Lead).Select(g => new Remote(g))];
    }

    /// Every remote set up and linked at once, as a train's made up and tested before it's handed over: each already doing what the lead
    /// asks (so its brake valve holds the lead's pipe from the start, not none till the first message gets there).
    public void LinkAllNow(PowerCommand lead)
    {
        foreach (var remote in Remotes)
            (remote.Link, remote.Quiet, remote.Unheard, remote.CommLost, remote.Failed, remote.Applied) = (DpLink.Linked, 0.0, 0.0, false, false, ForRemotes(lead));
        _sentAgo = double.PositiveInfinity;
    }

    /// Each remote as it was (was: its link before): linked, linked again at once, doing what the lead asks; set up or being linked,
    /// set up; else not set up.
    public void Keep(Func<Remote, DpLink> was, PowerCommand lead)
    {
        foreach (var remote in Remotes)
            switch (was(remote))
            {
                case DpLink.Linked:
                    (remote.Link, remote.Quiet, remote.Unheard, remote.CommLost, remote.Failed, remote.Applied) = (DpLink.Linked, 0.0, 0.0, false, false, ForRemotes(lead));
                    break;
                case DpLink.SetUp or DpLink.Linking:
                    remote.Link = DpLink.SetUp;
                    break;
            }

        _sentAgo = double.PositiveInfinity;
    }

    /// A player's DP command carried out, with the lead's computer up or not (linking needs it).
    public void Do(DpAction action, int remote, int value, bool leadUp)
    {
        switch (action)
        {
            case DpAction.SetUp when remote >= 0 && remote < Remotes.Count:
                var r = Remotes[remote];
                (r.Link, r.Failed, r.CommLost) = (r.Link == DpLink.NotSetUp ? DpLink.SetUp : DpLink.NotSetUp, false, false);
                break;
            case DpAction.Auto or DpAction.LinkAll when leadUp:
                foreach (var asked in Remotes.Where(x => x.Link == DpLink.SetUp || (action == DpAction.Auto && x.Link == DpLink.NotSetUp)))
                    (asked.Link, asked.LinkFor, asked.AskedAgo, asked.Failed, asked.CommLost) = (DpLink.Linking, 0.0, double.PositiveInfinity, false, false);
                break;
            case DpAction.UnlinkAll:
                foreach (var linked in Remotes.Where(x => x.Link is DpLink.Linked or DpLink.Linking))
                    (linked.Link, linked.CommLost) = (DpLink.SetUp, false);
                break;
            case DpAction.Mode:
                Mode = value == (int)DpMode.Independent ? DpMode.Independent : DpMode.Synchronous;
                break;
            case DpAction.RemoteNotch:
                (RemoteNotch, RemoteDynamic) = (value, value > 0 ? 0 : RemoteDynamic);
                break;
            case DpAction.RemoteDynamic:
                (RemoteDynamic, RemoteNotch) = (value, value > 0 ? 0 : RemoteNotch);
                break;
        }
    }

    /// Whether a remote's working (linked, not lost, its computer up): it takes what it last heard, and its brake valve's cut in.
    public static bool Working(Remote remote, IReadOnlyList<TrainCar> cars) =>
        remote.Link == DpLink.Linked && !remote.CommLost && cars[remote.Group.Head].Systems?.ComputerReady == true;

    /// What the remotes are to do: the lead's, or in Independent their own power with the lead's brakes.
    public PowerCommand ForRemotes(PowerCommand lead) => Mode == DpMode.Independent
        ? lead with { Notch = RemoteDynamic > 0 ? 0 : RemoteNotch, Dynamic = RemoteDynamic / (double)TrainControls.Notches }
        : lead;

    /// The radio run on for a step of h seconds (the host's): the paths worked out every PathEvery (antennas, by car: where each is on
    /// the route; ground: the ground's height there), the lead's command sent when it's due, the lead's link requests, each remote's
    /// messages arrived and answered, those back at the lead taken in, links timed out and comm lost.
    public void Radio(double h, PowerCommand lead, IReadOnlyList<TrainCar> cars, Func<int, (double X, double Y, double Z)> antenna, Func<double, double, double>? ground)
    {
        if (Lead is not { } leadGroup || Remotes.Count == 0)
            return;
        _pathAgo += h;
        if (_pathAgo >= PathEvery)
        {
            _pathAgo = 0.0;
            foreach (var remote in Remotes)
                Path(remote, antenna(leadGroup.Head), antenna(remote.Group.Head), ground);
        }

        var command = ForRemotes(lead);
        var leadUp = cars[leadGroup.Head].Systems?.ComputerReady == true;
        _sentAgo += h;
        var due = leadUp && (command != _sent || _sentAgo >= CommandEvery);
        if (due)
            (_sent, _sentAgo) = (command, 0.0);

        foreach (var remote in Remotes)
        {
            (remote.Quiet, remote.Unheard, remote.AskedAgo) = (remote.Quiet + h, remote.Unheard + h, remote.AskedAgo + h);
            var remoteUp = cars[remote.Group.Head].Systems?.ComputerReady == true;
            if (due && remote.Link == DpLink.Linked)
                Send(remote.ToRemote, remote, new Message(Kind.Command, command, 0.0));
            if (remote.Link == DpLink.Linking)
            {
                remote.LinkFor += h;
                if (leadUp && remote.AskedAgo >= AskEvery)
                {
                    remote.AskedAgo = 0.0;
                    Send(remote.ToRemote, remote, new Message(Kind.LinkRequest, command, 0.0));
                }

                if (remote.LinkFor > LinkTimeout)
                    (remote.Link, remote.Failed) = (DpLink.SetUp, true);
            }

            foreach (var message in Arrived(remote.ToRemote, h))
            {
                if (!remoteUp)
                    continue;
                switch (message.Kind)
                {
                    case Kind.Command when remote.Link == DpLink.Linked:
                        (remote.Applied, remote.Unheard, remote.CommLost) = (message.Command, 0.0, false);
                        Send(remote.ToLead, remote, new Message(Kind.Status, message.Command, message.Age));
                        break;
                    case Kind.LinkRequest when remote.Link != DpLink.NotSetUp:
                        (remote.Applied, remote.Unheard) = (message.Command, 0.0);
                        Send(remote.ToLead, remote, new Message(Kind.LinkAnswer, message.Command, message.Age));
                        break;
                }
            }

            foreach (var message in Arrived(remote.ToLead, h))
            {
                if (!leadUp)
                    continue;
                (remote.Quiet, remote.RoundTrip) = (0.0, message.Age);
                if (message.Kind == Kind.LinkAnswer && remote.Link == DpLink.Linking)
                    (remote.Link, remote.Unheard) = (DpLink.Linked, 0.0);
            }

            if (remote.Link == DpLink.Linked && remote.Unheard > LostAfter)
                remote.CommLost = true;
        }
    }

    /// The messages on their way that have arrived after h seconds more (taken off the queue), each its age now.
    private static List<Message> Arrived(List<(double Left, Message Message)> queue, double h)
    {
        var arrived = new List<Message>();
        for (var k = 0; k < queue.Count; k++)
        {
            var (left, message) = queue[k];
            queue[k] = (left - h, message with { Age = message.Age + h });
            if (left - h > 0.0)
                continue;
            arrived.Add(queue[k].Message);
            queue.RemoveAt(k--);
        }

        return arrived;
    }

    /// A message on its way, if it gets through: a few tenths of a second, longer on a weak path.
    private void Send(List<(double Left, Message Message)> queue, Remote remote, Message message)
    {
        if (_random.NextDouble() > remote.Signal)
            return;
        queue.Add((LeastDelay + MoreDelay * _random.NextDouble() + (1.0 - remote.Signal) * WeakDelay * _random.NextDouble(), message));
    }

    /// Antenna to antenna, over the ground (each an antenna's foot on its car's railhead): the distance, the line of sight (the worst
    /// clearance along it as a share of the first Fresnel zone's radius there, the earth's bulge under it), and what share of messages
    /// get through (less and less past ClearRange; less again grazing; over a ridge only by diffraction, worse the deeper it's cut).
    private static void Path(Remote remote, (double X, double Y, double Z) from, (double X, double Y, double Z) to, Func<double, double, double>? ground)
    {
        var (ax, ay, az) = (from.X, from.Y + AntennaHeight, from.Z);
        var (dx, dy, dz) = (to.X - from.X, to.Y - from.Y, to.Z - from.Z);
        var d = Math.Sqrt(dx * dx + dz * dz);
        remote.Distance = Math.Sqrt(d * d + dy * dy);
        var worst = double.PositiveInfinity;
        if (ground is not null && d > 1.0)
        {
            var samples = Math.Clamp((int)(d / 20.0), 8, 96);
            for (var k = 1; k < samples; k++)
            {
                var t = (double)k / samples;
                var (d1, d2) = (d * t, d * (1.0 - t));
                var under = ground(ax + dx * t, az + dz * t) + d1 * d2 / (2.0 * EarthRadius);
                var zone = Math.Sqrt(Wavelength * d1 * d2 / d);
                worst = Math.Min(worst, (ay + dy * t - under) / Math.Max(zone, 0.5));
            }
        }

        remote.Sight = worst >= 0.6 ? Sight.Clear : worst >= 0.0 ? Sight.Grazing : Sight.Blocked;
        var range = Math.Clamp(1.0 - (remote.Distance - ClearRange) / (FullRange - ClearRange), 0.0, 1.0);
        var obstruction = remote.Sight switch
        {
            Sight.Clear => 1.0,
            Sight.Grazing => 0.6 + 0.4 * worst / 0.6,
            _ => Math.Clamp(0.3 + 0.15 * worst, 0.02, 0.3),
        };
        remote.Signal = Math.Clamp(range * obstruction, 0.0, 0.99);
    }

    /// Its state as a host's snapshot carries it (a joined player's copy runs no radio: it takes this), and back.
    public DpState Save() => new(Mode, RemoteNotch, RemoteDynamic,
        [.. Remotes.Select(r => new RemoteState(r.Link, r.Failed, r.Distance, r.Sight, r.Signal, r.RoundTrip, r.Applied, r.Quiet, r.Unheard, r.CommLost))]);

    public void Take(DpState s)
    {
        (Mode, RemoteNotch, RemoteDynamic) = (s.Mode, s.RemoteNotch, s.RemoteDynamic);
        for (var k = 0; k < Math.Min(Remotes.Count, s.Remotes.Length); k++)
        {
            var (r, t) = (Remotes[k], s.Remotes[k]);
            (r.Link, r.Failed, r.Distance, r.Sight, r.Signal, r.RoundTrip, r.Applied, r.Quiet, r.Unheard, r.CommLost) =
                (t.Link, t.Failed, t.Distance, t.Sight, t.Signal, t.RoundTrip, t.Applied, t.Quiet, t.Unheard, t.CommLost);
        }
    }
}

/// A train's distributed power as a host's snapshot carries it (DistributedPower.Save, Take).
public sealed record DpState(DpMode Mode, int RemoteNotch, int RemoteDynamic, RemoteState[] Remotes);

public readonly record struct RemoteState(DpLink Link, bool Failed, double Distance, Sight Sight, double Signal, double RoundTrip, PowerCommand Applied,
    double Quiet, double Unheard, bool CommLost);
