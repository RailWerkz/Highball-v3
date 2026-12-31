using Highball.Sim;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Net;

/// A train a joined player's been told of but not yet seen in a snapshot: its owner, its driver and its cars.
public sealed record Placed(int Owner, int Driver, List<CarSpec> Cars);

/// What a message is (its first byte, past RakNet's own).
///
///   Hello        player -> host    the protocol it speaks
///   Welcome      host -> player    its player number, the route's name and its fingerprint (RouteFingerprint)
///   Refused      host -> player    why a command of theirs couldn't be carried out (a train that wouldn't fit), or they can't join
///   Command      player -> host    a Command (Simulation.Apply): controls, handbrakes, putting a train on the track, throwing a turnout
///   TrainPlaced  host -> players   a train put on the track: its id, its owner, its driver and its cars
///   TrainRemoved host -> players   a train taken off it
///   Snapshot     host -> player    the host's step, the trains due to that player (HostLink) where they are and what they're doing,
///                                  every turnout thrown and every grade crossing working (WriteSnapshot), SnapshotEvery
///   Ping         player -> host -> player   the player's clock, sent back as it came: how long a message takes there and back
///   Tags         host -> players   a train's symbol and its cars' road numbers and destinations, when they change (and to a player let in)
///   Looking      player -> host    the tile under the player's camera, when it changes: the host reads the track in round it
///   Driver       host -> players   who's driving a train now (taken or let go of)
///   Crew         host -> players   what a train's AI crew's doing and what it's stopped short of, when it changes (and every few seconds)
///   Permits      host -> players   the players who let others work their trains, and those who've left (and to a player let in)
///   Split        host -> players   a train split in two at a coupling: its id, the coupling, its parts' ids, and each part (as placed)
///   Joined       host -> players   two trains coupled: the one ahead's id and whether it was turned, the one behind's, the id kept,
///                                  and the train made (as placed)
///   Ptc          host -> players   the trains' PTC, and what the dispatcher's let their crews do, when they change (and to a player let in)
///   Sheet        host -> players   a train's sheet and the times it's passed control points, when they change (and to a player let in)
///   Blocks       host -> players   who blocked what, and when track and time was given, when they change (and to a player let in)
///   Dispatchers  host -> players   who's dispatching each subdivision, when it changes (and to a player let in)
///   Warrants     host -> players   the track warrants out, when they change (and to a player let in)
///   Schedule     host -> players   the schedule's runs: those made, waiting and on the route, when they change (and to a player let in)
///   Struck       host -> players   a train hit a road vehicle: the train's id and how heavy the vehicle was (kg), to jolt its cab
public enum Message : byte { Hello, Welcome, Refused, Command, TrainPlaced, TrainRemoved, Snapshot, Ping, Tags, Looking, Driver, Permits, Split, Joined, Struck, Orders, Ptc, Sheet, Blocks, Dispatchers, Crew, Warrants, Schedule }

/// The game's messages: commands, trains put on and taken off the track, and the host's snapshots written and read.
public static class Protocol
{
    /// Changed whenever a message changes, so a player and a host of different builds don't misread each other.
    public const int Version = 56;

    /// Every how many snapshots a train that's standing is sent to a player, and one moving that's far from them (not theirs, and more
    /// than NearTiles from the tile under their camera); a moving train near them, or theirs, is in every one. Every how many snapshots
    /// a train's details come with it (each car's brakes, load and systems: between them a player's copy runs its own).
    public const int QuietEvery = 10, FarEvery = 10, DetailEvery = 5;

    /// How many tiles from the one under a player's camera a train's near them.
    public const int NearTiles = 1;

    public const int DefaultPort = 27960;

    /// Where hosted games tell the local network they're there (LanAnnouncer), and joining players listen (LanServers).
    public const int DiscoveryPort = 27961;

    /// The port a game played alone takes TMDS on, from this PC only.
    public const int AlonePort = 27962;

    /// How many players a host takes, itself apart.
    public const int Players = 16;

    private enum CommandKind : byte { Controls, Handbrakes, Place, Throw, Loco, Dp, Lading, Lead, Tag, Retainers, Control, Permit, Remove, Cock, Hose, Uncouple, Signal, Knuckle, Wreck, Switch, Route, Block, Local, TrackTime, Order, Ptc, PtcPermit, EndDevice, TrainSheet, TrainOrder, BlockNotes, Subdivision, CrewOrder, Warrant, WarrantClear, Outbound, KnuckleOpen, Bleed, Bridge, Derail, PutBack, Gate, WorkSign }

    public static void Write(MessageWriter w, Command command)
    {
        w.Begin(Message.Command);
        switch (command)
        {
            case ControlsCommand c:
                w.U8((byte)CommandKind.Controls).I32(c.Train).I32(c.Reverser).I32(c.Notch).F32((float)c.Dynamic).F32((float)c.Automatic).Bool(c.Emergency)
                    .F32((float)c.Independent).Bool(c.Sand).U8((byte)c.Front).U8((byte)c.Rear).Bool(c.Ditch).Bool(c.Bail).Bool(c.Horn).Bool(c.Bell).Bool(c.LeadSand)
                    .Bool(c.DitchFlash).Bool(c.Crossing);
                break;
            case RetainersCommand t:
                w.U8((byte)CommandKind.Retainers).I32(t.Train).I32(t.Car).U8((byte)t.Retainer);
                break;
            case BleedCommand b:
                w.U8((byte)CommandKind.Bleed).I32(b.Train).I32(b.Car).Bool(b.On);
                break;
            case HandbrakesCommand h:
                w.U8((byte)CommandKind.Handbrakes).I32(h.Train).I32(h.Car).Bool(h.On);
                break;
            case LadingCommand d:
                w.U8((byte)CommandKind.Lading).I32(d.Train).I32(d.Car).F32((float)d.Lading);
                break;
            case LeadCommand e:
                w.U8((byte)CommandKind.Lead).I32(e.Train).I32(e.Car);
                break;
            case TagCommand g:
                w.U8((byte)CommandKind.Tag).I32(g.Train).I32(g.Car).U8((byte)g.Tag).Str(g.Text);
                break;
            case LocoCommand l:
                w.U8((byte)CommandKind.Loco).I32(l.Train).I32(l.Car).U8((byte)l.Action);
                break;
            case SwitchCommand s:
                w.U8((byte)CommandKind.Switch).I32(s.Train).I32(s.Car).U8((byte)s.Switch).U8((byte)Math.Clamp(s.Position, 0, 255));
                break;
            case DpCommand d:
                w.U8((byte)CommandKind.Dp).I32(d.Train).U8((byte)d.Action).I32(d.Remote).I32(d.Value);
                break;
            case PlaceCommand p:
                w.U8((byte)CommandKind.Place).I32(p.Segment).Bool(p.Forward).F64(p.Along).Str(p.Symbol).Bool(p.Hot);
                WriteCars(w, p.Cars);
                WriteStanding(w, p.At);
                break;
            case ThrowCommand t:
                w.U8((byte)CommandKind.Throw).I32(t.Junction);
                WriteNear(w, t.Near);
                w.Bool(t.Crew);
                break;
            case ControlCommand k:
                w.U8((byte)CommandKind.Control).I32(k.Train).Bool(k.Take);
                break;
            case PermitCommand m:
                w.U8((byte)CommandKind.Permit).Bool(m.Allow);
                break;
            case RemoveCommand v:
                w.U8((byte)CommandKind.Remove).I32(v.Train);
                break;
            case CockCommand k:
                w.U8((byte)CommandKind.Cock).I32(k.Train).I32(k.Car).Bool(k.Rear).U8((byte)k.Cock);
                break;
            case EndDeviceCommand e:
                w.U8((byte)CommandKind.EndDevice).I32(e.Train).U8((byte)e.Device);
                break;
            case HoseCommand o:
                w.U8((byte)CommandKind.Hose).I32(o.Train).I32(o.Coupling).Bool(o.Joined);
                break;
            case UncoupleCommand u:
                w.U8((byte)CommandKind.Uncouple).I32(u.Train).I32(u.Coupling);
                break;
            case SignalCommand s:
                w.U8((byte)CommandKind.Signal).I32(s.Signal).U8((byte)s.Control);
                WriteNear(w, s.Near);
                w.I32(s.Trains);
                break;
            case RouteCommand o:
                w.U8((byte)CommandKind.Route).I32(o.Signal).I32(o.ToSignal).I32(o.ToSegment).U8((byte)o.Control);
                WriteNear(w, o.Near);
                break;
            case BlockCommand b:
                w.U8((byte)CommandKind.Block).I32(b.Segment).I32(b.Junction).Bool(b.On);
                WriteNear(w, b.Near);
                w.I32(b.Signal);
                break;
            case LocalCommand l:
                w.U8((byte)CommandKind.Local).I32(l.Junction).Bool(l.On);
                WriteNear(w, l.Near);
                break;
            case TrackTimeCommand t:
                w.U8((byte)CommandKind.TrackTime).I32(t.Id).I32(t.Train).Str(t.Name).Str(t.Limits).F64(t.Seconds);
                WriteIds(w, t.Segments);
                break;
            case OrderCommand o:
                w.U8((byte)CommandKind.Order).I32(o.Id).U8((byte)o.Kind).I32(o.Mph).Str(o.Name).Str(o.Limits);
                WriteIds(w, o.Segments);
                break;
            case PtcCommand p:
                w.U8((byte)CommandKind.Ptc).I32(p.Train);
                WriteTrainPtc(w, p.Ptc);
                break;
            case TrainSheetCommand s:
                w.U8((byte)CommandKind.TrainSheet).I32(s.Train).Str(s.Symbol);
                WriteSheet(w, s.Sheet);
                break;
            case TrainOrderCommand o:
                w.U8((byte)CommandKind.TrainOrder).I32(o.Train).U8((byte)o.Order);
                break;
            case BlockNotesCommand n:
                w.U8((byte)CommandKind.BlockNotes).U8((byte)n.Kind).I32(n.Id).Str(n.Notes);
                break;
            case SubdivisionCommand s:
                w.U8((byte)CommandKind.Subdivision).Str(s.Subdivision).Bool(s.On).Str(s.Name);
                break;
            case OutboundCommand o:
                w.U8((byte)CommandKind.Outbound).I32(o.Train).I32(o.Entry);
                break;
            case CrewOrderCommand o:
                var order = o.Order;
                w.U8((byte)CommandKind.CrewOrder).I32(o.Train).Bool(order.Forward).U8((byte)order.How).U8((byte)order.Then).F64(order.Distance).I32(order.Leave)
                    .Bool(order.Place is not null).F64(order.Place?.From.X ?? 0.0).F64(order.Place?.From.Z ?? 0.0).F64(order.Place?.To.X ?? 0.0).F64(order.Place?.To.Z ?? 0.0)
                    .F64(order.Mph ?? -1.0);
                break;
            case WarrantCommand t:
                w.U8((byte)CommandKind.Warrant).I32(t.Train).I32(t.From).I32(t.To).Str(t.Track).U8((byte)t.Work).I32(t.Joint);
                break;
            case WarrantClearCommand c:
                w.U8((byte)CommandKind.WarrantClear).I32(c.Id);
                break;
            case PtcPermitCommand p:
                w.U8((byte)CommandKind.PtcPermit).I32(p.Train).U8((byte)p.Permit);
                break;
            case KnuckleCommand n:
                w.U8((byte)CommandKind.Knuckle).I32(n.Train).I32(n.Coupling);
                break;
            case KnuckleOpenCommand n:
                w.U8((byte)CommandKind.KnuckleOpen).I32(n.Train).I32(n.Car).Bool(n.Rear).Bool(n.Open);
                break;
            case BridgeCommand b:
                w.U8((byte)CommandKind.Bridge).I32(b.Bridge).U8((byte)b.Order).F64(b.Bearing);
                WriteNear(w, b.Near);
                break;
            case DerailCommand d:
                w.U8((byte)CommandKind.Derail).I32(d.Derail);
                WriteNear(w, d.Near);
                break;
            case GateCommand g:
                w.U8((byte)CommandKind.Gate).I32(g.Fence).I32(g.Gate);
                WriteNear(w, g.Near);
                break;
            case WorkSignCommand s:
                w.U8((byte)CommandKind.WorkSign).I32(s.Sign);
                WriteNear(w, s.Near);
                break;
            case PutBackCommand p:
                w.U8((byte)CommandKind.PutBack).I32(p.Train).I32(p.Car);
                break;
            case WreckCommand x:
                w.U8((byte)CommandKind.Wreck).I32(x.Wreck).I32(x.Site).U8((byte)x.Action).I32(x.Segment).Bool(x.Forward).F64(x.Along);
                break;
        }
    }

    /// So many ids.
    private static void WriteIds(MessageWriter w, int[] ids)
    {
        w.I32(ids.Length);
        foreach (var id in ids)
            w.I32(id);
    }

    private static int[] ReadIds(ref MessageReader r)
    {
        var ids = new int[Math.Clamp(r.I32(), 0, 8192)];
        for (var k = 0; k < ids.Length; k++)
            ids[k] = r.I32();
        return ids;
    }

    /// A command's tile to read in first (none: false alone).
    private static void WriteNear(MessageWriter w, Tile? near)
    {
        w.Bool(near is not null);
        if (near is { } tile)
            w.I32(tile.I).I32(tile.J);
    }

    private static Tile? ReadNear(ref MessageReader r) => r.Bool() ? new Tile(r.I32(), r.I32()) : null;

    private static CrewOrderCommand ReadCrewOrder(ref MessageReader r)
    {
        var (train, forward, how, then, distance, leave) = (r.I32(), r.Bool(), (CrewHow)r.U8(), (CrewThen)r.U8(), r.F64(), r.I32());
        var (placed, fromX, fromZ, toX, toZ, mph) = (r.Bool(), r.F64(), r.F64(), r.F64(), r.F64(), r.F64());
        ((double, double), (double, double))? place = placed ? ((fromX, fromZ), (toX, toZ)) : null;
        return new CrewOrderCommand(train, new CrewOrder(forward, Enum.IsDefined(how) ? how : CrewHow.ToLimit, Enum.IsDefined(then) ? then : CrewThen.Wait,
            double.IsFinite(distance) ? distance : 0.0, place, leave, mph > 0.0 && double.IsFinite(mph) ? mph : null));
    }

    public static Command? ReadCommand(ref MessageReader r) => (CommandKind)r.U8() switch
    {
        CommandKind.Controls => new ControlsCommand(r.I32(), r.I32(), r.I32(), r.F32(), r.F32(), r.Bool(), r.F32(), r.Bool(), (Headlight)r.U8(), (Headlight)r.U8(),
            r.Bool(), r.Bool(), r.Bool(), r.Bool(), r.Bool(), r.Bool(), r.Bool()),
        CommandKind.Retainers => new RetainersCommand(r.I32(), r.I32(), (Retainer)Math.Min(r.U8(), (byte)Retainer.HighPressure)),
        CommandKind.Bleed => new BleedCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Handbrakes => new HandbrakesCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Lading => new LadingCommand(r.I32(), r.I32(), r.F32()),
        CommandKind.Lead => new LeadCommand(r.I32(), r.I32()),
        CommandKind.Tag => new TagCommand(r.I32(), r.I32(), (Tag)r.U8(), r.Str()),
        CommandKind.Loco => new LocoCommand(r.I32(), r.I32(), (LocoAction)r.U8()),
        CommandKind.Switch => new SwitchCommand(r.I32(), r.I32(), (LocoSwitch)r.U8(), r.U8()),
        CommandKind.Dp => new DpCommand(r.I32(), (DpAction)r.U8(), r.I32(), r.I32()),
        CommandKind.Place => ReadPlace(ref r),
        CommandKind.Throw => new ThrowCommand(r.I32(), ReadNear(ref r), r.Bool()),
        CommandKind.Control => new ControlCommand(r.I32(), r.Bool()),
        CommandKind.Permit => new PermitCommand(r.Bool()),
        CommandKind.Remove => new RemoveCommand(r.I32()),
        CommandKind.Cock => new CockCommand(r.I32(), r.I32(), r.Bool(), (AngleCock)r.U8()),
        CommandKind.EndDevice => new EndDeviceCommand(r.I32(), (EndDevice)r.U8()),
        CommandKind.Hose => new HoseCommand(r.I32(), r.I32(), r.Bool()),
        CommandKind.Uncouple => new UncoupleCommand(r.I32(), r.I32()),
        CommandKind.Signal => new SignalCommand(r.I32(), (SignalControl)r.U8(), ReadNear(ref r), r.I32()),
        CommandKind.Route => new RouteCommand(r.I32(), r.I32(), r.I32(), (SignalControl)r.U8(), ReadNear(ref r)),
        CommandKind.Block => new BlockCommand(r.I32(), r.I32(), r.Bool(), ReadNear(ref r), r.I32()),
        CommandKind.Local => new LocalCommand(r.I32(), r.Bool(), ReadNear(ref r)),
        CommandKind.TrackTime => ReadTrackTime(ref r),
        CommandKind.Order => ReadOrder(ref r) is var o ? new OrderCommand(o.Id, o.Kind, o.Mph, o.Name, o.Limits, o.Segments) : null,
        CommandKind.Ptc => new PtcCommand(r.I32(), ReadTrainPtc(ref r)),
        CommandKind.PtcPermit => new PtcPermitCommand(r.I32(), (PtcPermit)r.U8()),
        CommandKind.TrainSheet => new TrainSheetCommand(r.I32(), r.Str(), ReadSheet(ref r)),
        CommandKind.TrainOrder => new TrainOrderCommand(r.I32(), (TrainOrder)r.U8()),
        CommandKind.BlockNotes => new BlockNotesCommand((BlockedKind)r.U8(), r.I32(), r.Str()),
        CommandKind.Subdivision => new SubdivisionCommand(r.Str(), r.Bool(), r.Str()),
        CommandKind.CrewOrder => ReadCrewOrder(ref r),
        CommandKind.Outbound => new OutboundCommand(r.I32(), r.I32()),
        CommandKind.Warrant => new WarrantCommand(r.I32(), r.I32(), r.I32(), r.Str(), (WarrantWork)r.U8(), r.I32()),
        CommandKind.WarrantClear => new WarrantClearCommand(r.I32()),
        CommandKind.Knuckle => new KnuckleCommand(r.I32(), r.I32()),
        CommandKind.KnuckleOpen => new KnuckleOpenCommand(r.I32(), r.I32(), r.Bool(), r.Bool()),
        CommandKind.Bridge => new BridgeCommand(r.I32(), (BridgeOrder)r.U8(), r.F64(), ReadNear(ref r)),
        CommandKind.Derail => new DerailCommand(r.I32(), ReadNear(ref r)),
        CommandKind.Gate => new GateCommand(r.I32(), r.I32(), ReadNear(ref r)),
        CommandKind.WorkSign => new WorkSignCommand(r.I32(), ReadNear(ref r)),
        CommandKind.PutBack => new PutBackCommand(r.I32(), r.I32()),
        CommandKind.Wreck => new WreckCommand(r.I32(), r.I32(), (WreckAction)Math.Min(r.U8(), (byte)WreckAction.Repair), r.I32(), r.Bool(), r.F64()),
        _ => null,
    };

    private static TrackOrder ReadOrder(ref MessageReader r)
    {
        var (id, kind, mph, name, limits) = (r.I32(), (OrderKind)r.U8(), r.I32(), r.Str(), r.Str());
        return new TrackOrder(id, kind, mph, name, limits, ReadIds(ref r));
    }

    /// The dispatcher's orders, and what the trains' clearance numbers are worked out from (Interlocking.Orders).
    public static void WriteOrders(MessageWriter w, Interlocking signals)
    {
        w.Begin(Message.Orders).I32(signals.Office).I32(signals.Orders.Count);
        foreach (var order in signals.Orders.Values)
        {
            w.I32(order.Id).U8((byte)order.Kind).I32(order.Mph).Str(order.Name).Str(order.Limits);
            WriteIds(w, order.Segments);
        }
    }

    public static void ReadOrders(ref MessageReader r, Interlocking signals)
    {
        var office = r.I32();
        var orders = new List<TrackOrder>();
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
            orders.Add(ReadOrder(ref r));
        signals.Take(office, orders);
    }

    private static void WriteTrainPtc(MessageWriter w, TrainPtc ptc) => w.U8((byte)ptc.State).Bool(ptc.Penalty).Str(ptc.At);

    private static TrainPtc ReadTrainPtc(ref MessageReader r) => new((PtcState)r.U8(), r.Bool(), r.Str());

    /// The trains' PTC, and what the dispatcher's let their crews do with it (Interlocking.Ptc, Permits).
    public static void WritePtc(MessageWriter w, Interlocking signals)
    {
        w.Begin(Message.Ptc).I32(signals.Ptc.Count);
        foreach (var (train, ptc) in signals.Ptc)
        {
            w.I32(train);
            WriteTrainPtc(w, ptc);
        }

        w.I32(signals.Permits.Count);
        foreach (var (train, let) in signals.Permits)
            w.I32(train).I32(let.Id).U8((byte)let.Permit);
    }

    public static void ReadPtc(ref MessageReader r, Interlocking signals)
    {
        var (ptc, permits) = (new Dictionary<int, TrainPtc>(), new Dictionary<int, (int Id, PtcPermit Permit)>());
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
        {
            var train = r.I32();
            ptc[train] = ReadTrainPtc(ref r);
        }

        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
        {
            var train = r.I32();
            permits[train] = (r.I32(), (PtcPermit)r.U8());
        }

        signals.TakePtc(ptc, permits);
    }

    private static void WriteSheet(MessageWriter w, TrainSheet s) => w.Str(s.Engine).Str(s.Direction).Str(s.Hotd).I32(s.MaxSpeed).I32(s.Tbop).I32(s.TotalHp)
        .U8((byte)s.Priority).Bool(s.HazMat).Bool(s.HighWide).Bool(s.KeyTrain).Bool(s.Helper).Text(s.Comments).Str(s.Engineer).Str(s.Conductor).Bool(s.Held);

    private static TrainSheet ReadSheet(ref MessageReader r) => new()
    {
        Engine = r.Str(), Direction = r.Str(), Hotd = r.Str(), MaxSpeed = r.I32(), Tbop = r.I32(), TotalHp = r.I32(),
        Priority = (TrainPriority)r.U8(), HazMat = r.Bool(), HighWide = r.Bool(), KeyTrain = r.Bool(), Helper = r.Bool(), Comments = r.Text(),
        Engineer = r.Str(), Conductor = r.Str(), Held = r.Bool(),
    };

    /// A train's sheet, and the times it's passed control points (Interlocking.SheetOf, OsOf).
    public static void WriteSheet(MessageWriter w, Interlocking signals, int train)
    {
        w.Begin(Message.Sheet).I32(train);
        WriteSheet(w, signals.SheetOf(train));
        var times = signals.OsOf(train);
        w.I32(times.Count);
        foreach (var os in times)
            w.Str(os.Time).Str(os.Location).Str(os.Subdivision).I32(os.Mph).Str(os.Direction);
    }

    public static void ReadSheet(ref MessageReader r, Interlocking signals)
    {
        var (train, sheet, times) = (r.I32(), ReadSheet(ref r), new List<TrainOs>());
        for (var k = Math.Clamp(r.I32(), 0, 1000); k > 0; k--)
            times.Add(new TrainOs(r.Str(), r.Str(), r.Str(), r.I32(), r.Str()));
        signals.TakeSheet(train, sheet, times);
    }

    /// Who's dispatching each subdivision (Simulation.Dispatchers).
    public static void WriteDispatchers(MessageWriter w, Dispatchers dispatchers)
    {
        w.Begin(Message.Dispatchers).I32(dispatchers.Had.Count);
        foreach (var (subdivision, who) in dispatchers.Had)
            w.Str(subdivision).I32(who.Player).Str(who.Name);
    }

    public static void ReadDispatchers(ref MessageReader r, Dispatchers dispatchers)
    {
        var had = new List<(string, int, string)>();
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
            had.Add((r.Str(), r.I32(), r.Str()));
        dispatchers.Take(had);
    }

    /// Who blocked what, and when, and when track and time was given and is till (Interlocking.DeviceBlocks, TimeWhen).
    public static void WriteBlocks(MessageWriter w, Interlocking signals)
    {
        w.Begin(Message.Blocks).I32(signals.DeviceBlocks.Count);
        foreach (var block in signals.DeviceBlocks.Values)
            w.U8((byte)block.Kind).I32(block.Id).I32(block.Player).Str(block.Time).Str(block.Notes);
        w.I32(signals.TimeWhen.Count);
        foreach (var (id, when) in signals.TimeWhen)
            w.I32(id).Str(when.Ok).Str(when.Until);
    }

    public static void ReadBlocks(ref MessageReader r, Interlocking signals)
    {
        var (blocks, times) = (new List<DeviceBlock>(), new List<(int, string, string)>());
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
            blocks.Add(new DeviceBlock((BlockedKind)r.U8(), r.I32(), r.I32(), r.Str(), r.Str()));
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
            times.Add((r.I32(), r.Str(), r.Str()));
        signals.TakeBlocks(blocks, times);
    }

    private static TrackTimeCommand ReadTrackTime(ref MessageReader r)
    {
        var (id, train, name, limits, seconds) = (r.I32(), r.I32(), r.Str(), r.Str(), r.F64());
        return new TrackTimeCommand(id, train, name, limits, ReadIds(ref r), seconds);
    }

    private static PlaceCommand ReadPlace(ref MessageReader r)
    {
        var (segment, forward, along, symbol, hot) = (r.I32(), r.Bool(), r.F64(), r.Str(), r.Bool());
        var cars = ReadCars(ref r);
        return new PlaceCommand(cars, segment, forward, along, symbol, hot, ReadStanding(ref r));
    }

    /// Where a saved train put on stands (none: false alone).
    private static void WriteStanding(MessageWriter w, Standing? at)
    {
        w.Bool(at is not null);
        if (at is null)
            return;
        w.F64(at.Rear).F64(at.X).F64(at.Z).F64(at.WayX).F64(at.WayZ).I32(at.Legs.Length);
        foreach (var leg in at.Legs)
            w.I32(leg.Segment).I32(leg.TileI).I32(leg.TileJ).Bool(leg.Forward);
    }

    private static Standing? ReadStanding(ref MessageReader r)
    {
        if (!r.Bool())
            return null;
        var (rear, x, z, wayX, wayZ) = (r.F64(), r.F64(), r.F64(), r.F64(), r.F64());
        var legs = new WorldLeg[Math.Clamp(r.I32(), 0, 8192)];
        for (var k = 0; k < legs.Length; k++)
            legs[k] = new WorldLeg(r.I32(), r.I32(), r.I32(), r.Bool());
        return new Standing(legs, rear, x, z, wayX, wayZ);
    }

    private static void WriteCars(MessageWriter w, IReadOnlyList<CarSpec> cars)
    {
        w.I32(cars.Count);
        foreach (var c in cars)
            w.Str(c.Vehicle).I32(c.Livery).Bool(c.Reversed).F64(c.Lading).Str(c.RoadNumber).Str(c.Destination).U8(c.Devices);
    }

    private static List<CarSpec> ReadCars(ref MessageReader r)
    {
        var count = Math.Clamp(r.I32(), 0, Train.MostCars);
        var cars = new List<CarSpec>(count);
        for (var k = 0; k < count; k++)
            cars.Add(new CarSpec(r.Str(), r.I32(), r.Bool(), r.F64(), r.Str(), r.Str(), r.U8()));
        return cars;
    }

    /// A train put on the track, as its players are told: its id, owner, driver and cars.
    public static void WritePlaced(MessageWriter w, Train train)
    {
        w.Begin(Message.TrainPlaced).I32(train.Id).I32(train.Owner).I32(train.Driver);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    public static (int Id, Placed Made) ReadPlaced(ref MessageReader r) => (r.I32(), new Placed(r.I32(), r.I32(), ReadCars(ref r)));

    private static void WriteMade(MessageWriter w, Train train)
    {
        w.I32(train.Owner).I32(train.Driver);
        WriteCars(w, [.. train.Cars.Select(CarSpec.Of)]);
    }

    private static Placed ReadMade(ref MessageReader r) => new(r.I32(), r.I32(), ReadCars(ref r));

    /// A train split in two, as its players are told.
    public static void WriteSplit(MessageWriter w, Train train, int coupling, Train front, Train rear)
    {
        w.Begin(Message.Split).I32(train.Id).I32(coupling).I32(front.Id).I32(rear.Id);
        WriteMade(w, front);
        WriteMade(w, rear);
    }

    public static (int Train, int Coupling, int FrontId, int RearId, Placed Front, Placed Rear) ReadSplit(ref MessageReader r)
    {
        var (train, coupling, frontId, rearId) = (r.I32(), r.I32(), r.I32(), r.I32());
        return (train, coupling, frontId, rearId, ReadMade(ref r), ReadMade(ref r));
    }

    /// Two trains coupled, as their players are told.
    public static void WriteJoined(MessageWriter w, Train ahead, bool aheadTurned, Train behind, bool behindTurned, Train made)
    {
        w.Begin(Message.Joined).I32(ahead.Id).Bool(aheadTurned).I32(behind.Id).Bool(behindTurned).I32(made.Id);
        WriteMade(w, made);
    }

    public static (int Ahead, bool AheadTurned, int Behind, bool BehindTurned, int Id, Placed Made) ReadJoined(ref MessageReader r)
    {
        var (ahead, aheadTurned, behind, behindTurned, id) = (r.I32(), r.Bool(), r.I32(), r.Bool(), r.I32());
        return (ahead, aheadTurned, behind, behindTurned, id, ReadMade(ref r));
    }

    /// The schedule (Scheduler.Entries) and its runs (Scheduler.Save), a time as seconds from DateTime's first.
    public static void WriteSchedule(MessageWriter w, Simulation simulation)
    {
        static double T(DateTime t) => (t - DateTime.MinValue).TotalSeconds;
        var s = simulation.Scheduler.Save();
        var entries = simulation.Scheduler.Entries(simulation);
        w.Begin(Message.Schedule).I32(entries.Count);
        foreach (var e in entries)
        {
            w.I32(e.Id).Str(e.Symbol).F64(e.Hour).U8((byte)e.Days).Str(e.Dates).Str(e.PowerTrain).I32(e.Units.Length);
            foreach (var u in e.Units)
                w.Str(u.Model).I32(u.Count);
            w.Str(e.CarsTrain).I32(e.Blocks.Length);
            foreach (var b in e.Blocks)
                w.I32(b.Cars).Str(b.Kind).Bool(b.Loaded).Str(b.To);
            w.I32(e.Stopping.Length);
            foreach (var stop in e.Stopping)
            {
                w.I32(stop.Place).U8((byte)stop.Work).I32(stop.Minutes).I32(stop.Helpers.Length);
                foreach (var u in stop.Helpers)
                    w.Str(u.Model).I32(u.Count);
            }

            w.Bool(e.Made is not null);
            if (e.Made is { } m)
            {
                w.U8((byte)m.Type).Bool(m.Loaded).Bool(m.ForIndustries).Str(m.Tags).Bool(m.RearDp).Bool(m.MidDp).F64(m.Least).F64(m.Most).I32(m.Cars.Length);
                foreach (var car in m.Cars)
                    w.Str(car);
                w.I32(m.Off.Length);
                foreach (var road in m.Off)
                    w.Str(road);
            }
        }

        w.Bool(s.Checked is not null).F64(s.Checked is { } c ? T(c) : 0.0).I32(s.Ran.Length);
        foreach (var (entry, day) in s.Ran)
            w.I32(entry).F64(T(day));
        w.I32(s.Waiting.Length);
        foreach (var run in s.Waiting)
            w.I32(run.Entry).F64(T(run.Day)).F64(T(run.Due));
        w.I32(s.Running.Length);
        foreach (var r in s.Running)
            w.I32(r.Train).I32(r.Run.Entry).F64(T(r.Run.Day)).F64(T(r.Run.Due)).F64(T(r.Appeared)).Bool(r.Off is not null)
                .F64(r.Off?.X ?? 0.0).F64(r.Off?.Z ?? 0.0).Bool(r.Reached);
    }

    public static void ReadSchedule(ref MessageReader r, Scheduler scheduler)
    {
        static DateTime T(double seconds) => double.IsFinite(seconds) && seconds is >= 0.0 and < 3.1e11 ? DateTime.MinValue.AddSeconds(seconds) : DateTime.MinValue;
        var entries = new List<ScheduledTrain>();
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
        {
            var (id, symbol, hour, days, dates, power) = (r.I32(), r.Str(), r.F64(), (RunDays)r.U8(), r.Str(), r.Str());
            var units = new ScheduledUnits[Math.Clamp(r.I32(), 0, 1000)];
            for (var u = 0; u < units.Length; u++)
                units[u] = new ScheduledUnits(r.Str(), r.I32());
            var cars = r.Str();
            var blocks = new ScheduledBlock[Math.Clamp(r.I32(), 0, 1000)];
            for (var b = 0; b < blocks.Length; b++)
                blocks[b] = new ScheduledBlock(r.I32(), r.Str(), r.Bool(), r.Str());
            var stops = new ScheduledStop[Math.Clamp(r.I32(), 0, 1000)];
            for (var s = 0; s < stops.Length; s++)
            {
                var (place, work, minutes) = (r.I32(), (StopWork)r.U8(), r.I32());
                var helpers = new ScheduledUnits[Math.Clamp(r.I32(), 0, 1000)];
                for (var u = 0; u < helpers.Length; u++)
                    helpers[u] = new ScheduledUnits(r.Str(), r.I32());
                stops[s] = new ScheduledStop(place, Enum.IsDefined(work) ? work : StopWork.CrewChange, minutes, helpers);
            }

            ScheduledMade? made = null;
            if (r.Bool())
            {
                var (type, loaded, industries, tags, rear, mid) = ((ScheduledType)r.U8(), r.Bool(), r.Bool(), r.Str(), r.Bool(), r.Bool());
                var (least, most) = (r.F64(), r.F64());
                var included = new string[Math.Clamp(r.I32(), 0, 4096)];
                for (var j = 0; j < included.Length; j++)
                    included[j] = r.Str();
                var off = new string[Math.Clamp(r.I32(), 0, 64)];
                for (var j = 0; j < off.Length; j++)
                    off[j] = r.Str();
                made = new ScheduledMade(Enum.IsDefined(type) ? type : ScheduledType.MixedFreight, included, loaded, industries, tags, rear, mid,
                    double.IsFinite(least) ? least : 0.0, double.IsFinite(most) ? most : 0.0, off);
            }

            entries.Add(new ScheduledTrain(id, symbol, double.IsFinite(hour) ? Math.Clamp(hour, 0.0, 24.0) : 0.0, Enum.IsDefined(days) ? days : RunDays.Daily, dates, power,
                units, cars, blocks, stops, made));
        }

        var (has, checkedAt) = (r.Bool(), r.F64());
        var ran = new (int, DateTime)[Math.Clamp(r.I32(), 0, 100000)];
        for (var k = 0; k < ran.Length; k++)
            ran[k] = (r.I32(), T(r.F64()));
        var waiting = new ScheduleRun[Math.Clamp(r.I32(), 0, 100000)];
        for (var k = 0; k < waiting.Length; k++)
            waiting[k] = new ScheduleRun(r.I32(), T(r.F64()), T(r.F64()));
        var running = new ScheduledRunning[Math.Clamp(r.I32(), 0, 100000)];
        for (var k = 0; k < running.Length; k++)
        {
            var (train, entry, day, due, appeared, off, x, z, reached) = (r.I32(), r.I32(), T(r.F64()), T(r.F64()), T(r.F64()), r.Bool(), r.F64(), r.F64(), r.Bool());
            running[k] = new ScheduledRunning(train, new ScheduleRun(entry, day, due), appeared, off ? (x, z) : null, reached);
        }

        scheduler.Take(new ScheduleState(ran, waiting, running, has ? T(checkedAt) : null));
        scheduler.Told(entries);
    }

    /// The track warrants out (Interlocking.Warrants).
    public static void WriteWarrants(MessageWriter w, Interlocking signals)
    {
        w.Begin(Message.Warrants).I32(signals.Warrants.Count);
        foreach (var t in signals.Warrants.Values)
        {
            w.I32(t.Id).I32(t.Train).I32(t.From).I32(t.To).Str(t.FromName).Str(t.ToName).Str(t.Line).Str(t.Track).U8((byte)t.Work).I32(t.Joint).Str(t.Issued)
                .Bool(t.Entered).I32(t.Spans.Length);
            foreach (var s in t.Spans)
                w.I32(s.Segment).F64(s.Lo).F64(s.Hi);
        }
    }

    public static void ReadWarrants(ref MessageReader r, Interlocking signals)
    {
        var warrants = new List<TrackWarrant>();
        for (var k = Math.Clamp(r.I32(), 0, 10000); k > 0; k--)
        {
            var (id, train, from, to, fromName, toName, line, track, work, joint, issued, entered) =
                (r.I32(), r.I32(), r.I32(), r.I32(), r.Str(), r.Str(), r.Str(), r.Str(), (WarrantWork)r.U8(), r.I32(), r.Str(), r.Bool());
            var spans = new TrackSpan[Math.Clamp(r.I32(), 0, 100000)];
            for (var s = 0; s < spans.Length; s++)
                spans[s] = new TrackSpan(r.I32(), r.F64(), r.F64());
            warrants.Add(new TrackWarrant(id, train, from, to, fromName, toName, line, track, Enum.IsDefined(work) ? work : WarrantWork.Proceed, joint, issued, spans, entered));
        }

        signals.TakeWarrants(warrants);
    }

    /// Who's driving a train, as its players are told.
    public static void WriteDriver(MessageWriter w, Train train) => w.Begin(Message.Driver).I32(train.Id).I32(train.Driver);

    /// What a train's AI crew's doing (Train.Crew), what it's stopped short of (255: nothing), and why the AI dispatcher's holding it.
    public static void WriteCrew(MessageWriter w, Train train) =>
        w.Begin(Message.Crew).I32(train.Id).U8((byte)train.Crew.State).U8(train.Crew.HeldBy is { } held ? (byte)held : (byte)255).Str(train.Crew.Why);

    public static (int Train, CrewStatus Status) ReadCrew(ref MessageReader r)
    {
        var (train, state, held, why) = (r.I32(), (CrewState)r.U8(), r.U8(), r.Str());
        return (train, new CrewStatus(Enum.IsDefined(state) ? state : CrewState.Waiting, Enum.IsDefined((StopKind)held) ? (StopKind)held : null, why));
    }

    /// The players who let others work their trains, and those who've left.
    public static void WritePermits(MessageWriter w, Simulation simulation)
    {
        w.Begin(Message.Permits).I32(simulation.Permits.Count);
        foreach (var player in simulation.Permits)
            w.I32(player);
        w.I32(simulation.Gone.Count);
        foreach (var player in simulation.Gone)
            w.I32(player);
    }

    public static void ReadPermits(ref MessageReader r, Simulation simulation)
    {
        simulation.Permits.Clear();
        for (var k = Math.Clamp(r.I32(), 0, 100000); k > 0; k--)
            simulation.Permits.Add(r.I32());
        simulation.Gone.Clear();
        for (var k = Math.Clamp(r.I32(), 0, 100000); k > 0; k--)
            simulation.Gone.Add(r.I32());
    }

    /// A train's tags, as its players are told: its id, its symbol, and each car's road number, destination, horn and bell, what's on its
    /// couplers, and what it carries.
    public static void WriteTags(MessageWriter w, Train train)
    {
        var tags = train.Tags;
        w.Begin(Message.Tags).I32(train.Id).Str(tags.Symbol).I32(tags.Numbers.Length);
        for (var k = 0; k < tags.Numbers.Length; k++)
        {
            w.Str(tags.Numbers[k]).Str(tags.Destinations[k]).Str(tags.Horns[k]).Str(tags.Bells[k]).U8(tags.Devices[k]);
            w.Str(tags.Commodities?[k] ?? "");
        }
    }

    public static (int Id, TrainTags Tags) ReadTags(ref MessageReader r)
    {
        var (id, symbol, count) = (r.I32(), r.Str(), Math.Clamp(r.I32(), 0, 1000));
        var (numbers, destinations, horns, bells, devices) = (new string[count], new string[count], new string[count], new string[count], new byte[count]);
        var commodities = new string[count];
        for (var k = 0; k < count; k++)
        {
            (numbers[k], destinations[k], horns[k], bells[k], devices[k]) = (r.Str(), r.Str(), r.Str(), r.Str(), r.U8());
            commodities[k] = r.Str();
        }

        return (id, new TrainTags(symbol, numbers, destinations, horns, bells, devices, commodities));
    }

    /// The host's snapshot for one player, as it was at its step (Simulation.Tick, and how far its clock's gone into the next: Alpha, in a
    /// byte): every turnout a train or a player has thrown (its
    /// junction, its route), every drawbridge and turntable not as it was placed (MovingBridges.States), every derail worked (Derails.States), every gate changed (Gates.States), every men at work sign worked or run into (WorkSigns.States), then the trains given (sent: HostLink's choice for that player), each its id, whether its details come too
    /// (detailed), the legs under it (each its segment, the tile it's filed in and the way it's run), how far along the first its rear is
    /// and the last its front, how far its front's gone (Train.Odometer), its controls, the engine it's driven from, how many cars it has,
    /// its front car's speed and each other's against it (Relative), each coupling's stretch (Stretch), and any of its trucks off the rails; with its details, each car's
    /// handbrake (set, and how far it's taken up), brake pipe and cylinder, how full it is, and an engine's loads and systems (ReadLoco),
    /// each car's angle cocks and each coupling's knuckles and hose,
    /// and its distributed power (ReadDp) (all a joined player's copy needs to run it on: Train.Take; between its details, it runs its
    /// own); then every grade crossing working or with its gates not yet up (its id, whether it's on, how far down its gates are).
    public static void WriteSnapshot(MessageWriter w, Simulation simulation, Func<Train, bool> sent, Func<Train, bool> detailed)
    {
        w.Begin(Message.Snapshot).I32(simulation.Tick).U8(Share(simulation.Alpha));
        var thrown = simulation.Railway.Thrown.ToList();
        w.I32(thrown.Count);
        foreach (var (junction, set) in thrown)
            w.I32(junction).U8((byte)set);
        var bridges = simulation.Railway.Bridges.States.ToList();
        w.I32(bridges.Count);
        foreach (var b in bridges)
            w.I32(b.Id).Bool(b.Turntable).I32(b.Tile.I).I32(b.Tile.J).F64(b.At).F32((float)b.Lock).F32((float)b.Speed).Bool(b.Target is not null).F64(b.Target ?? 0.0).U8((byte)(b.Held + 1));
        var derails = simulation.Railway.Derails.States.ToList();
        w.I32(derails.Count);
        foreach (var (derail, on) in derails)
            w.I32(derail).Bool(on);
        var gates = simulation.Railway.Gates.States.ToList();
        w.I32(gates.Count);
        foreach (var (fence, gate, stands) in gates)
            w.I32(fence).I32(gate).U8((byte)stands);
        var signs = simulation.Railway.WorkSigns.States.ToList();
        w.I32(signs.Count);
        foreach (var (sign, stands) in signs)
            w.I32(sign).U8((byte)stands);
        var trains = simulation.Trains.Where(sent).ToList();
        w.U16((ushort)trains.Count);
        foreach (var train in trains)
        {
            var detail = detailed(train);
            w.I32(train.Id).Bool(detail).U16((ushort)train.Path.Legs.Count);
            foreach (var leg in train.Path.Legs)
                w.I32(leg.Segment.Id).I16((short)leg.Segment.Tile.I).I16((short)leg.Segment.Tile.J).Bool(leg.Forward);
            w.F64(train.Path.Rear).F64(train.Path.Front).F64(train.Odometer);
            var c = train.Controls;
            w.U8((byte)(c.Reverser + 1)).U8((byte)c.Notch).U8(Share(c.Dynamic)).U8(Share(c.Automatic)).U8(Share(c.Independent)).U8((byte)c.Front)
                .U8((byte)c.Rear).U8((byte)((c.Emergency ? 1 : 0) | (c.Sand ? 2 : 0) | (c.Ditch ? 4 : 0) | (c.Bail ? 8 : 0) | (c.Horn ? 16 : 0) | (c.Bell ? 32 : 0) | (c.LeadSand ? 64 : 0) | (c.DitchFlash ? 128 : 0)))
                .Bool(c.Crossing);
            w.I16((short)train.LeadUnit).U16((ushort)train.Cars.Count).F32((float)train.Speed);
            for (var i = 1; i < train.Cars.Count; i++)
                w.I16(Relative(train.Velocity[i] - train.Speed));
            foreach (var x in train.Extension)
                w.I16(Stretch(x));
            // (Its cars' trucks off the rails, if any are.)
            var off = train.Cars.Exists(c => c.TrucksOff);
            w.Bool(off);
            if (off)
                foreach (var car in train.Cars)
                    w.F32((float)car.FrontOff.Out).U8((byte)(car.FrontOff.Way + 1)).F32((float)car.RearOff.Out).U8((byte)(car.RearOff.Way + 1));
            if (!detail)
                continue;

            foreach (var car in train.Cars)
            {
                var a = car.SaveAir();
                w.U8((byte)((car.Handbrake ? 1 : 0) | (car.Systems is not null ? 2 : 0))).U8(Share(car.HandbrakeTaken)).U8(Share(car.Lading))
                    .U8(Psi(a.BrakePipe)).U8(Psi(a.Auxiliary)).U8(Psi(a.Emergency)).U8(Psi(a.Cylinder)).U8((byte)((byte)a.Valve | (byte)a.Retainer << 2 | (a.BleedLeft > 0.0 ? 16 : 0)))
                    .U8(Quarters(a.VentLeft)).U8(Heat(car.WheelTemperature));
                if (car.Systems?.Save() is { } s)
                    w.U8((byte)Math.Round(Math.Clamp(car.Load, -1.0, 1.0) * 127.0 + 128.0)).U8(Share(car.DynamicLoad))
                        .U8((byte)((s.Battery ? 1 : 0) | (s.Control ? 2 : 0) | (s.FuelPump ? 4 : 0) | (s.Lights ? 8 : 0) | (s.OnLine ? 16 : 0) | (s.Sanding ? 32 : 0)
                            | (s.Slipping ? 64 : 0) | (a.Compressing ? 128 : 0)))
                        .U8((byte)s.State).U8(Quarters(s.StateLeft)).U16(Seconds(s.Booted / LocoSystems.BootScale)).U8(Share(s.Revs)).U8(Share(s.Charge)).F32((float)s.Sand)
                        .U8(Share(s.SlipControl)).U8(Share(s.WheelSlip)).U8((byte)s.Notice)
                        .F32((float)s.Fuel).U8(Warm(s.Water)).U8(Warm(s.Oil)).U8((byte)(Math.Clamp(s.FansOn, 0, 127) | (s.Shutters ? 128 : 0))).U8((byte)((byte)s.Faults | (s.Hep ? 128 : 0))).F32((float)s.Rpm)
                        .U8(Share(s.Boost)).U8(Warm(s.Manifold)).U8(Heat(s.Grid))
                        .U8(Psi(a.Pilot)).U8(Psi(a.Bailed)).U8(Pounds(a.MainReservoir)).U8(Psi(a.Equalizing))
                        .U8(Heat(car.MotorTemperature)).Bool(car.MotorCutOut).U8(Quarters(car.DynamicSetup))
                        .U8(Quarters(car.PowerSetup)).U8((byte)s.Switches.Length);
                if (car.Systems is not null)
                    foreach (var position in car.Systems.Save().Switches)
                        w.U8(position);
            }

            foreach (var car in train.Cars)
                w.U8((byte)((byte)car.FrontCock | (byte)car.RearCock << 2 | (car.FrontKnuckleBroken ? 16 : 0) | (car.RearKnuckleBroken ? 32 : 0)
                    | (car.FrontKnuckleOpen ? 64 : 0) | (car.RearKnuckleOpen ? 128 : 0)));
            for (var k = 0; k < train.Coupled.Length; k++)
                w.U8((byte)((train.Coupled[k] ? 1 : 0) | (train.Hose[k] ? 2 : 0) | (train.Apart[k] ? 4 : 0)));

            var dp = train.Dp.Save();
            w.U8((byte)dp.Mode).U8((byte)dp.RemoteNotch).U8((byte)dp.RemoteDynamic).U8((byte)dp.Remotes.Length);
            foreach (var r in dp.Remotes)
            {
                w.U8((byte)r.Link).Bool(r.Failed).F32((float)r.Distance).U8((byte)r.Sight).U8(Share(r.Signal)).F32((float)r.RoundTrip)
                    .U8(Quarters(r.Quiet)).U8(Quarters(r.Unheard)).Bool(r.CommLost);
                WritePower(w, r.Applied);
            }

            w.Bool(train.Air.PowerCutOff).U8(Quarters(train.Air.Eot));
        }

        var warnings = simulation.Crossings.Warnings;
        w.I32(warnings.Count);
        foreach (var (crossing, warning) in warnings)
            w.I32(crossing).Bool(warning.On).F32((float)warning.Gates);

        // (The control points the dispatcher's set other than at stop, those holding traffic on single track, what's blocked, the signals
        // running time and those fleeted for so many trains, the turnouts in local control, the track and time out, the switches just thrown.)
        var signals = simulation.Signals;
        w.I32(signals.Controls.Count);
        foreach (var (signal, control) in signals.Controls)
            w.I32(signal).U8((byte)control);
        w.I32(signals.Traffic.Count);
        foreach (var signal in signals.Traffic)
            w.I32(signal);
        w.I32(signals.BlockedSegments.Count);
        foreach (var segment in signals.BlockedSegments)
            w.I32(segment);
        w.I32(signals.BlockedSwitches.Count);
        foreach (var junction in signals.BlockedSwitches)
            w.I32(junction);
        w.I32(signals.BlockedSignals.Count);
        foreach (var signal in signals.BlockedSignals)
            w.I32(signal);
        w.I32(signals.Running.Count);
        foreach (var (signal, left) in signals.Running)
            w.I32(signal).F32((float)left);
        w.I32(signals.FleetFor.Count);
        foreach (var (signal, left) in signals.FleetFor)
            w.I32(signal).I32(left);
        WriteIds(w, [.. signals.Unlocked]);
        w.I32(signals.TrackTimes.Count);
        foreach (var time in signals.TrackTimes.Values)
        {
            w.I32(time.Id).I32(time.Train).Str(time.Name).Str(time.Limits).F64(time.Given).F32((float)signals.TimeLeft(time.Id));
            WriteIds(w, time.Segments);
        }

        w.I32(signals.JustThrown.Count);
        foreach (var (junction, left) in signals.JustThrown)
            w.I32(junction).F32((float)left);

        // (The weather, the host's: Weather.)
        var weather = simulation.Weather.State;
        w.F32(weather.Temperature).F32(weather.DewPoint).F32(weather.WindSpeed).F32(weather.WindFrom).U8(Share(weather.Gustiness)).U8((byte)weather.Falling)
            .U8(Share(weather.Rate)).U8(Share(weather.Fog)).F32(weather.FogHeight).U8(CloudIndex(weather.Clouds))
            .F32(weather.SnowDepth).U8(Share(weather.Wetness)).F32(weather.SinceFalling).U8(Share(weather.Grease)).F32(weather.Ice)
            .U8(CloudIndex(weather.CloudsFrom)).F32(weather.CloudsBlend).F64(simulation.Weather.Clock);

        // (The world's date and time of day, the host's: SkyClock; and the physics it runs with, and its Wrecks setting: Tuning.)
        var sky = SkyClock.Now;
        w.Str(sky.SkyRegion).I32(sky.SkyYear).U8((byte)sky.SkyMonth).U8((byte)sky.SkyDay).F32(sky.SkyHour);
        var tuning = Tuning.Now;
        w.F64(tuning.BreakSpeed).F64(tuning.CrashSpeed).F64(tuning.FreeSlack).F64(tuning.BrakeAdhesion).F64(tuning.SandGrip).F64(tuning.FadeFrom)
            .F64(tuning.PipeLeak).F64(tuning.NadalLimit).F64(tuning.OffEndSpeed).F64(tuning.WreckSpeed).F64(tuning.FaultHours).U8((byte)Tuning.Wrecks);

        // (The wrecked cars, the host's: Wrecks.)
        var wrecks = simulation.Wrecks.Shown;
        w.I32(wrecks.Count);
        foreach (var wreck in wrecks)
            w.I32(wreck.Id).I32(wreck.Site).Str(wreck.Car.Def.Id).U8((byte)wreck.Car.LiveryIndex).Str(wreck.Car.RoadNumber).Bool(wreck.Car.Reversed)
                .F64(wreck.At.X).F64(wreck.At.Y).F64(wreck.At.Z).F32(wreck.Turn.X).F32(wreck.Turn.Y).F32(wreck.Turn.Z).F32(wreck.Turn.W)
                .U8(Share(wreck.Fire)).U8(Share(wreck.Leak)).U8(Share(wreck.Dust)).U8(Share(wreck.Blast));

        // (The track the wrecks have torn up, the host's: Railway.Damage. Each stretch its segment's id, metres along it, its wreck.)
        var torn = simulation.Railway.Damage;
        w.I32(torn.Count);
        foreach (var (segment, lo, hi, site) in torn.Spans)
            w.I32(segment).F64(lo).F64(hi).I32(site);
        WriteTraffic(w, simulation);
    }

    /// The road vehicles (the host's: RoadTraffic), after the wrecks.
    private static void WriteTraffic(MessageWriter w, Simulation simulation)
    {
        var shown = simulation.Traffic.Shown;
        w.I32(shown.Count);
        foreach (var v in shown)
        {
            w.I32(v.Id).Str(v.Vehicle).F64(v.At.X).F64(v.At.Y).F64(v.At.Z).F32(v.Turn.X).F32(v.Turn.Y).F32(v.Turn.Z).F32(v.Turn.W).Bool(v.Trailer is not null);
            if (v.Trailer is var ((x, y, z), turn))
                w.F64(x).F64(y).F64(z).F32(turn.X).F32(turn.Y).F32(turn.Z).F32(turn.W);
        }
    }

    private static void ReadTraffic(ref MessageReader r, Simulation simulation, bool newest)
    {
        var count = Math.Clamp(r.I32(), 0, 10000);
        var shown = new List<RoadVehiclePose>(count);
        for (var k = 0; k < count; k++)
        {
            var (id, vehicle, at) = (r.I32(), r.Str(), (r.F64(), r.F64(), r.F64()));
            var turn = System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(r.F32(), r.F32(), r.F32(), r.F32()));
            ((double, double, double), System.Numerics.Quaternion)? trailer = null;
            if (r.Bool())
                trailer = ((r.F64(), r.F64(), r.F64()), System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion(r.F32(), r.F32(), r.F32(), r.F32())));
            shown.Add(new RoadVehiclePose(id, vehicle, at, turn, trailer));
        }

        if (!newest)
            return;
        simulation.Traffic.Shown.Clear();
        simulation.Traffic.Shown.AddRange(shown);
    }

    /// The cars of the wrecks a joined player's been sent, kept by their wreck's id so each isn't made again every snapshot; and the
    /// simulation they were made for (another game's, joined since, starts them afresh: its wrecks' ids start again).
    private static readonly Dictionary<int, TrainCar> WreckedCars = [];
    private static Simulation? _wreckedFor;
    private static readonly HashSet<int> WrecksShown = [];
    private static readonly List<int> WrecksGone = [];

    /// Which of the sky's presets clouds are (CloudPreset.All: the first, if none is).
    private static byte CloudIndex(string clouds)
    {
        for (var k = 0; k < CloudPreset.All.Length; k++)
            if (CloudPreset.All[k].Id == clouds)
                return (byte)k;
        return 0;
    }

    /// A struck road vehicle told to the players (Message.Struck): the train that hit it, and the vehicle's mass (kg).
    public static void WriteStruck(MessageWriter w, Train train, double mass) => w.Begin(Message.Struck).I32(train.Id).F64(mass);

    /// A car's speed against its train's front car's in two bytes, to a millimetre a second (to 32 m/s apart), and back.
    private static short Relative(double v) => (short)Math.Round(Math.Clamp(v * 1000.0, short.MinValue, short.MaxValue));

    private static double Relative(short s) => s / 1000.0;

    /// A coupling's stretch in two bytes, to a twentieth of a millimetre (to 1.6 m either way: far past its gear's travel), and back.
    private static short Stretch(double x) => (short)Math.Round(Math.Clamp(x * 20000.0, short.MinValue, short.MaxValue));

    private static double Stretch(short s) => s / 20000.0;

    /// A share (0 to 1) in a byte, and back.
    private static byte Share(double share) => (byte)Math.Round(Math.Clamp(share, 0.0, 1.0) * 255.0);

    private static double Share(byte b) => b / 255.0;

    /// A pressure (psi) in a byte, to half a pound, and back.
    private static byte Psi(double psi) => (byte)Math.Round(Math.Clamp(psi, 0.0, 127.5) * 2.0);

    private static double Psi(byte b) => b / 2.0;

    /// A temperature (°C) in a byte, to four degrees (up to about 1000), and back.
    private static byte Heat(double celsius) => (byte)Math.Round(Math.Clamp(celsius, 0.0, 1020.0) / 4.0);

    private static double Heat(byte b) => b * 4.0;

    /// An engine's water or oil temperature, to half a degree (°C, 0 to 127.5).
    private static byte Warm(double celsius) => (byte)Math.Round(Math.Clamp(celsius, 0.0, 127.5) * 2.0);

    private static double Warm(byte b) => b / 2.0;

    /// A main reservoir's pressure (psi) in a byte, to a pound, and back.
    private static byte Pounds(double psi) => (byte)Math.Round(Math.Clamp(psi, 0.0, 255.0));

    private static double Pounds(byte b) => b;

    /// Seconds in a byte, to a quarter (up to a minute or so), and back.
    private static byte Quarters(double seconds) => (byte)Math.Round(Math.Clamp(seconds, 0.0, 63.75) * 4.0);

    private static double Quarters(byte b) => b / 4.0;

    /// A longer time sent in whole seconds (a computer's time booting: longer than Quarters holds; held at about 18 hours).
    private static ushort Seconds(double seconds) => (ushort)Math.Clamp(Math.Floor(seconds), 0.0, ushort.MaxValue);

    /// What a DP remote's doing, as a snapshot carries it, and back.
    private static void WritePower(MessageWriter w, PowerCommand p) =>
        w.U8((byte)(p.Reverser + 1)).U8((byte)p.Notch).U8(Share(p.Dynamic)).Bool(p.Sand).U8(Psi(p.BrakePipe)).Bool(p.Emergency);

    private static PowerCommand ReadPower(ref MessageReader r) =>
        new(Math.Clamp(r.U8() - 1, -1, 1), Math.Clamp((int)r.U8(), 0, TrainControls.Notches), Share(r.U8()), r.Bool(), Psi(r.U8()), r.Bool());

    /// A train's distributed power as a snapshot carries it.
    private static DpState ReadDp(ref MessageReader r)
    {
        var (mode, notch, dynamic, count) = ((DpMode)r.U8(), (int)r.U8(), (int)r.U8(), (int)r.U8());
        var remotes = new RemoteState[count];
        for (var k = 0; k < count; k++)
        {
            var (link, failed, distance, sight, signal, roundTrip, quiet, unheard, lost) =
                ((DpLink)r.U8(), r.Bool(), (double)r.F32(), (Sight)r.U8(), Share(r.U8()), (double)r.F32(), Quarters(r.U8()), Quarters(r.U8()), r.Bool());
            remotes[k] = new RemoteState(Enum.IsDefined(link) ? link : DpLink.NotSetUp, failed, double.IsFinite(distance) ? distance : 0.0,
                Enum.IsDefined(sight) ? sight : Sight.Blocked, signal, double.IsFinite(roundTrip) ? roundTrip : 0.0, ReadPower(ref r), quiet, unheard, lost);
        }

        return new DpState(Enum.IsDefined(mode) ? mode : DpMode.Synchronous, notch, dynamic, remotes);
    }

    /// A locomotive's systems as a snapshot carries them (after their switches, a byte of flags), and whether its compressor's pumping
    /// (the flags' last).
    private static (LocoState Loco, bool Compressing) ReadLoco(ref MessageReader r)
    {
        var flags = r.U8();
        var state = (EngineState)r.U8();
        var (left, booted, revs, charge, sand, cut, slip) = (Quarters(r.U8()), r.U16() * LocoSystems.BootScale, Share(r.U8()), Share(r.U8()), (double)r.F32(), Share(r.U8()),
            Share(r.U8()));
        var notice = (LocoNotice)r.U8();
        var (fuel, water, oil, fans, faults) = ((double)r.F32(), Warm(r.U8()), Warm(r.U8()), r.U8(), (LocoFault)r.U8());
        var rpm = (double)r.F32();
        var (boost, manifold, grid) = (Share(r.U8()), Warm(r.U8()), Heat(r.U8()));
        return (new LocoState((flags & 1) != 0, (flags & 2) != 0, (flags & 4) != 0, (flags & 8) != 0, (flags & 16) != 0, charge, booted,
            Enum.IsDefined(state) ? state : EngineState.Stopped, left, revs, double.IsFinite(sand) ? Math.Max(sand, 0.0) : 0.0, (flags & 32) != 0, (flags & 64) != 0,
            Math.Max(cut, 0.2), slip, Enum.IsDefined(notice) ? notice : LocoNotice.None, double.IsFinite(fuel) ? Math.Max(fuel, 0.0) : 0.0, water, oil, fans & 127,
            (fans & 128) != 0, faults & (LocoFault.Turbo | LocoFault.Alternator | LocoFault.DynamicBrake | LocoFault.Fan), ((byte)faults & 128) != 0, double.IsFinite(rpm) ? Math.Clamp(rpm, 0.0, 3000.0) : 0.0, [])
            { Boost = boost, Manifold = manifold, Grid = grid }, (flags & 128) != 0);
    }

    /// A host's snapshot taken into a joined player's copy (this player's, theirs to drive), each train run on by as many steps as the
    /// snapshot's behind it (clock: HostClock, from the host's step it's stamped with): its turnouts thrown, and each train it knows
    /// (TrainPlaced) put right as the host has it (Train.Take), if the track under it's read in (else its tiles wanted, and it's left
    /// running as it was, or not drawn yet). Trains it doesn't know yet are made from those placed but not yet seen (pending). How far
    /// out each train taken in was (its id, metres, whether it jumped: Train.Take, and its speed, metres a second). Several come in at
    /// once (a long frame, the network held up), they're read newest first: the newest's turnouts, crossings and clock are taken, and each
    /// train from the newest that carries it (taken: those already), not put back and run on again by every older one.
    public static List<(int Train, double Error, bool Jumped, double Speed, bool Watched)> ReadSnapshot(ref MessageReader r, Simulation simulation,
        Dictionary<int, Placed> pending, int player, HostClock clock, double arrived, HashSet<int> taken, bool newest)
    {
        // (How far into its next step the host was, read as less than a whole one: Alpha's always under one, and one sent as 255 read as a
        // whole step would put the snapshot a step on, its trains a step behind.)
        var tick = r.I32();
        var steps = clock.Behind(tick + r.U8() / 256.0, arrived, simulation.Tick, kept: newest);
        var railway = simulation.Railway;
        var thrown = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < thrown; k++)
        {
            var (junction, set) = (r.I32(), r.U8());
            if (newest && railway.Network.Junctions.TryGetValue(junction, out var j))
                railway.Throw(j, set);
        }

        // (Before the trains: one on a turntable's run on over the track it's lined up with.)
        var bridges = new List<BridgeState>();
        var bridgeCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < bridgeCount; k++)
        {
            var (id, turntable, tile, at, locked, speed) = (r.I32(), r.Bool(), new Tile(r.I32(), r.I32()), r.F64(), (double)r.F32(), (double)r.F32());
            var (going, target, held) = (r.Bool(), r.F64(), r.U8() - 1);
            if (double.IsFinite(at + locked + speed + target))
                bridges.Add(new BridgeState(id, turntable, tile, at, Math.Clamp(locked, 0.0, 1.0), speed, going ? target : null, Math.Clamp(held, -1, 1)));
        }

        if (newest)
            railway.Bridges.Take(bridges, steps, simulation.Trains);

        var derails = new List<(int, bool)>();
        var derailCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < derailCount; k++)
            derails.Add((r.I32(), r.Bool()));
        if (newest)
            railway.Derails.Take(derails);

        var gates = new List<(int, int, GateStands)>();
        var gateCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < gateCount; k++)
            gates.Add((r.I32(), r.I32(), (GateStands)Math.Min(r.U8(), (byte)GateStands.KnockedRight)));
        if (newest)
            railway.Gates.Take(gates);

        var signs = new List<(int, SignStands)>();
        var signCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < signCount; k++)
            signs.Add((r.I32(), (SignStands)Math.Min(r.U8(), (byte)SignStands.Front)));
        if (newest)
            railway.WorkSigns.Take(signs);

        var corrections = new List<(int, double, bool, double, bool)>();
        if (newest)
            simulation.Wanted.Clear();
        var count = (int)r.U16();
        for (var k = 0; k < count; k++)
        {
            var (id, detailed) = (r.I32(), r.Bool());
            var legCount = (int)r.U16();
            var legs = new List<Leg>(legCount);
            var whole = true;
            for (var l = 0; l < legCount; l++)
            {
                var (segment, tile, forward) = (r.I32(), new Tile(r.I16(), r.I16()), r.Bool());
                if (railway.Network.Segments.TryGetValue(segment, out var s))
                    legs.Add(new Leg(s, forward));
                else
                {
                    whole = false;
                    simulation.Wanted.Add(tile);
                }
            }

            var (rear, front, odometer) = (r.F64(), r.F64(), r.F64());
            var controls = new TrainControls
            {
                Reverser = Math.Clamp(r.U8() - 1, -1, 1), Notch = Math.Clamp((int)r.U8(), 0, TrainControls.Notches), Dynamic = Share(r.U8()),
                Automatic = Share(r.U8()), Independent = Share(r.U8()), Front = Lit(r.U8()), Rear = Lit(r.U8()),
            };
            var switches = r.U8();
            (controls.Emergency, controls.Sand, controls.Ditch, controls.Bail) = ((switches & 1) != 0, (switches & 2) != 0, (switches & 4) != 0, (switches & 8) != 0);
            (controls.Horn, controls.Bell, controls.LeadSand) = ((switches & 16) != 0, (switches & 32) != 0, (switches & 64) != 0);
            (controls.DitchFlash, controls.Crossing) = ((switches & 128) != 0, r.Bool());

            // (Read whether or not there's a train to take it in, so the next train's read from its own place.)
            var (lead, carCount) = ((int)r.I16(), Math.Min((int)r.U16(), Train.MostCars));
            var velocity = new double[carCount];
            var speed = (double)r.F32();
            speed = double.IsFinite(speed) ? speed : 0.0;
            for (var c = 0; c < carCount; c++)
                velocity[c] = c == 0 ? speed : speed + Relative(r.I16());
            var extension = new double[Math.Max(carCount - 1, 0)];
            for (var c = 0; c < extension.Length; c++)
                extension[c] = Stretch(r.I16());
            var off = r.Bool() ? new (TruckOff, TruckOff)[carCount] : null;
            for (var c = 0; c < off?.Length; c++)
                off[c] = (ReadOff(ref r), ReadOff(ref r));
            var detail = detailed ? ReadDetail(ref r, carCount) : null;

            // (Where it was at the host's step heard, older snapshots' too: what another player's train's drawn between.)
            if (whole && legs.Count > 0 && simulation.Trains.FirstOrDefault(t => t.Id == id) is { } heard && heard.Cars.Count == carCount)
                heard.Hear(new Heard(tick, TrackPath.Of(railway, legs, rear, front), odometer, extension));

            if (!taken.Add(id) || !whole || legs.Count == 0)
                continue;
            var train = simulation.Trains.FirstOrDefault(t => t.Id == id);
            var made = train is null;
            if (train is null && pending.Remove(id, out var placed))
            {
                var madeCars = placed.Cars.Select(c => c.Make()).OfType<TrainCar>().ToList();
                if (madeCars.Count == placed.Cars.Count)
                    simulation.Add(train = new Train(id, placed.Owner, madeCars, TrackPath.Of(railway, legs, rear, front)) { Driver = placed.Driver });
            }

            if (train is null || train.Cars.Count != carCount)
                continue;

            // (A train just made here takes all the host has of it, its controls and handbrakes too, even if this player's to drive it:
            // nothing of theirs is set on it yet, and what they'd send back would be a blank copy's.)
            var (error, jumped) = train.Take(new TrainState(TrackPath.Of(railway, legs, rear, front), odometer, controls, lead, velocity, extension, detail, off),
                train.Driver == player && !made, steps, railway);
            corrections.Add((id, error, jumped, train.Speed, train.Driver != player));
        }

        var told = new List<(int, bool, double)>();
        var crossings = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < crossings; k++)
            told.Add((r.I32(), r.Bool(), r.F32()));
        if (newest)
            simulation.Crossings.Take(told);

        var signalControls = new List<(int, SignalControl)>();
        var controlCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < controlCount; k++)
            signalControls.Add((r.I32(), (SignalControl)r.U8()));
        var traffic = new List<int>();
        var holding = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < holding; k++)
            traffic.Add(r.I32());
        var blockedSegments = new List<int>();
        var blockedCount = Math.Clamp(r.I32(), 0, 1000000);
        for (var k = 0; k < blockedCount; k++)
            blockedSegments.Add(r.I32());
        var blockedSwitches = new List<int>();
        blockedCount = Math.Clamp(r.I32(), 0, 1000000);
        for (var k = 0; k < blockedCount; k++)
            blockedSwitches.Add(r.I32());
        var blockedSignals = new List<int>();
        blockedCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < blockedCount; k++)
            blockedSignals.Add(r.I32());
        var running = new List<(int, double)>();
        var runningCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < runningCount; k++)
            running.Add((r.I32(), r.F32()));
        var fleetFor = new List<(int, int)>();
        var fleetCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < fleetCount; k++)
            fleetFor.Add((r.I32(), r.I32()));
        var unlocked = ReadIds(ref r);
        var times = new List<(TrackTime, double)>();
        var timeCount = Math.Clamp(r.I32(), 0, 10000);
        for (var k = 0; k < timeCount; k++)
        {
            var (timeId, timeTrain, timeName, limits, given, left) = (r.I32(), r.I32(), r.Str(), r.Str(), r.F64(), r.F32());
            times.Add((new TrackTime(timeId, timeTrain, timeName, limits, ReadIds(ref r), given), left));
        }

        var justThrown = new List<(int, double)>();
        var justCount = Math.Clamp(r.I32(), 0, 100000);
        for (var k = 0; k < justCount; k++)
            justThrown.Add((r.I32(), r.F32()));

        if (newest)
            simulation.Signals.Take(signalControls, traffic, blockedSegments, blockedSwitches, blockedSignals, running, fleetFor, unlocked, times, justThrown);

        var weather = new WeatherState(r.F32(), r.F32(), r.F32(), r.F32(), (float)Share(r.U8()), (Precipitation)Math.Min(r.U8(), (byte)Precipitation.FreezingRain), (float)Share(r.U8()),
            (float)Share(r.U8()), r.F32(), CloudPreset.All[Math.Min((int)r.U8(), CloudPreset.All.Length - 1)].Id, r.F32(), (float)Share(r.U8()), r.F32(), (float)Share(r.U8()), r.F32(),
            CloudPreset.All[Math.Min((int)r.U8(), CloudPreset.All.Length - 1)].Id, Math.Clamp(r.F32(), 0f, 1f));
        var weatherClock = r.F64();
        if (newest)
            simulation.Weather.Take(weather, weatherClock);

        var region = r.Str();
        var (year, month, day, hour) = (r.I32(), (int)r.U8(), (int)r.U8(), r.F32());
        var tuned = new PhysicsTuning
        {
            BreakSpeed = r.F64(), CrashSpeed = r.F64(), FreeSlack = r.F64(), BrakeAdhesion = r.F64(), SandGrip = r.F64(), FadeFrom = r.F64(),
            PipeLeak = r.F64(), NadalLimit = r.F64(), OffEndSpeed = r.F64(), WreckSpeed = r.F64(), FaultHours = r.F64(),
        };
        var wrecksSetting = (int)r.U8();
        if (newest)
        {
            month = Math.Clamp(month, 1, 12);
            year = Math.Clamp(year, 1900, 2100);
            SkyClock.Take(new SkyMoment(year, month, Math.Clamp(day, 1, DateTime.DaysInMonth(year, month)), Math.Clamp(hour, 0f, 24f), region));
            Tuning.Take(tuned, Math.Clamp(wrecksSetting, 0, 1));
        }

        if (!ReferenceEquals(_wreckedFor, simulation))
        {
            WreckedCars.Clear();
            _wreckedFor = simulation;
        }

        var wreckCount = Math.Clamp(r.I32(), 0, 10000);
        var shown = new List<WreckPose>(wreckCount);
        for (var k = 0; k < wreckCount; k++)
        {
            var (id, site, vehicle, livery, number, reversed) = (r.I32(), r.I32(), r.Str(), r.U8(), r.Str(), r.Bool());
            var at = (r.F64(), r.F64(), r.F64());
            var turn = new System.Numerics.Quaternion(r.F32(), r.F32(), r.F32(), r.F32());
            var (fire, leak, dust, blast) = (r.U8() / 255f, r.U8() / 255f, r.U8() / 255f, r.U8() / 255f);
            if (!WreckedCars.TryGetValue(id, out var car) || car.Def.Id != vehicle || car.LiveryIndex != livery || car.RoadNumber != number)
            {
                if (new CarSpec(vehicle, livery, reversed, 0.0, number, TrainCar.NoDestination).Make() is not { } made)
                    continue;
                WreckedCars[id] = car = made;
            }

            shown.Add(new WreckPose(id, site, car, at, System.Numerics.Quaternion.Normalize(turn), fire, leak, dust, blast));
        }

        if (newest)
        {
            simulation.Wrecks.Shown.Clear();
            simulation.Wrecks.Shown.AddRange(shown);
            WrecksShown.Clear();
            foreach (var pose in shown)
                WrecksShown.Add(pose.Id);
            WrecksGone.Clear();
            foreach (var id in WreckedCars.Keys)
                if (!WrecksShown.Contains(id))
                    WrecksGone.Add(id);
            foreach (var gone in WrecksGone)
                WreckedCars.Remove(gone);
        }

        var tornCount = Math.Clamp(r.I32(), 0, 100000);
        var torn = new List<(int Segment, double Lo, double Hi, int Site)>(tornCount);
        for (var k = 0; k < tornCount; k++)
            torn.Add((r.I32(), r.F64(), r.F64(), r.I32()));
        if (newest)
            simulation.Railway.Damage.Take(torn);

        ReadTraffic(ref r, simulation, newest);

        return corrections;
    }

    /// A car's truck off the rails, or on them.
    private static TruckOff ReadOff(ref MessageReader r)
    {
        var (aside, way) = ((double)r.F32(), Math.Clamp(r.U8() - 1, -1, 1));
        return way != 0 && double.IsFinite(aside) ? new TruckOff(aside, way) : default;
    }

    /// A train's details as a snapshot carries them (WriteSnapshot).
    private static TrainDetail ReadDetail(ref MessageReader r, int carCount)
    {
        var (handbrakes, lading) = (new bool[carCount], new double[carCount]);
        var cars = new (double, double, AirState, double)[carCount];
        var wheels = new double[carCount];
        var motors = Enumerable.Repeat((Train.Ambient, false, 0.0, MotorsDef.Usual.DynamicSetup), carCount).ToArray();
        var locos = new LocoState?[carCount];
        for (var c = 0; c < carCount; c++)
        {
            var flags = r.U8();
            var taken = Share(r.U8());
            (handbrakes[c], lading[c]) = ((flags & 1) != 0, Share(r.U8()));
            var (pipe, auxiliary, emergency, cylinder, valves, vent) = (Psi(r.U8()), Psi(r.U8()), Psi(r.U8()), Psi(r.U8()), r.U8(), Quarters(r.U8()));
            wheels[c] = Heat(r.U8());
            var (valve, retainer) = ((BrakeValve)(valves & 3), (Retainer)Math.Min((valves >> 2) & 3, (int)Retainer.HighPressure));
            var air = new AirState(pipe, auxiliary, emergency, cylinder, valve, retainer, vent, 0.0, 0.0, AirBrake.MainCharged, AirBrake.Charged, false,
                (valves & 16) != 0 ? AirBrake.BleedSeconds : 0.0);
            var (load, dynamic) = (0.0, 0.0);
            if ((flags & 2) != 0)
            {
                (load, dynamic) = ((r.U8() - 128.0) / 127.0, Share(r.U8()));
                var (loco, compressing) = ReadLoco(ref r);
                locos[c] = loco;
                air = air with { Pilot = Psi(r.U8()), Bailed = Psi(r.U8()), MainReservoir = Pounds(r.U8()), Equalizing = Psi(r.U8()), Compressing = compressing };
                motors[c] = (Heat(r.U8()), r.Bool(), Quarters(r.U8()), Quarters(r.U8()));
                var switches = new byte[r.U8()];
                for (var k = 0; k < switches.Length; k++)
                    switches[k] = r.U8();
                locos[c] = loco with { Switches = switches };
            }

            cars[c] = (load, dynamic, air, taken);
        }

        var cocks = new (AngleCock, AngleCock)[carCount];
        var knuckles = new byte[carCount];
        for (var c = 0; c < carCount; c++)
        {
            var b = r.U8();
            cocks[c] = (Cock(b & 3), Cock((b >> 2) & 3));
            knuckles[c] = (byte)((b >> 4) & 15);
        }

        var couplings = new byte[Math.Max(carCount - 1, 0)];
        for (var k = 0; k < couplings.Length; k++)
            couplings[k] = r.U8();
        var dp = ReadDp(ref r);
        var (cutOff, eot) = (r.Bool(), Quarters(r.U8()));
        return new TrainDetail(handbrakes, lading, cars, locos, dp, cutOff, eot, wheels, motors, cocks, couplings, knuckles);
    }

    private static AngleCock Cock(int b) => Enum.IsDefined((AngleCock)b) ? (AngleCock)b : AngleCock.Closed;

    private static Headlight Lit(byte b) => Enum.IsDefined((Headlight)b) ? (Headlight)b : Headlight.Off;
}
