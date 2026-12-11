using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Sim;

/// What the dispatcher has written on a train's sheet. A figure at nought, or a name left empty, goes by the train itself. Held: the
/// train's kept stopped (Simulation.Halt).
public sealed record TrainSheet
{
    public string Engine { get; init; } = "";
    public string Direction { get; init; } = "";
    public string Hotd { get; init; } = "";
    public int MaxSpeed { get; init; }
    public int Tbop { get; init; }
    public int TotalHp { get; init; }
    public TrainPriority Priority { get; init; } = TrainPriority.Normal;
    public bool HazMat { get; init; }
    public bool HighWide { get; init; }
    public bool KeyTrain { get; init; }
    public bool Helper { get; init; }
    public string Comments { get; init; } = "";
    public string Engineer { get; init; } = "";
    public string Conductor { get; init; } = "";
    public bool Held { get; init; }

    public static readonly TrainSheet Blank = new();

    /// The longest its names and its comments may be.
    public const int LongestName = 32, LongestComments = 2000;
}

public enum TrainPriority : byte { Low, Normal, High }

/// A train seen at a control point: the railroad's time (23:59), the control point, its subdivision, how fast it was going (mph), and
/// which way (WEST).
public sealed record TrainOs(string Time, string Location, string Subdivision, int Mph, string Direction);

/// What's blocked (its circuit's, switch's or signal's id), as the dispatcher's board lists it: who by (their number), the railroad's
/// time, and what they've noted of it.
public enum BlockedKind : byte { Track, Switch, Signal }

public sealed record DeviceBlock(BlockedKind Kind, int Id, int Player, string Time, string Notes);

/// The train sheets, the times trains pass the control points, and who blocked what and gave track and time when: the host's, told to a
/// joined player's copy as each changes (Protocol.WriteSheet, WriteBlocks). Kept for the session, as track and time is.
public sealed partial class Interlocking
{
    /// The most times kept for each train, how fast it's going to be taken as passing (metres a second), and the longest a block's notes
    /// may be.
    private const int MostOs = 60;
    private const double OsMoving = 0.3;
    public const int LongestNotes = 60;

    private readonly Dictionary<int, TrainSheet> _sheets = [];
    private readonly Dictionary<int, List<TrainOs>> _os = [];

    /// The circuit each train's leading end was in when last looked at.
    private readonly Dictionary<int, int> _osIn = [];
    private readonly Dictionary<(BlockedKind, int), DeviceBlock> _deviceBlocks = [];

    /// When each track and time was given, and when it's till.
    private readonly Dictionary<int, (string Ok, string Until)> _timeWhen = [];

    /// Each control point's circuits, and a turnout in each (found with the hand-thrown switches: HandThrown).
    private readonly Dictionary<int, int> _controlPointIn = [];

    /// The trains whose sheets or times have changed, to be told (the host's link empties it).
    public HashSet<int> SheetsToTell { get; } = [];

    /// Changes whenever what's blocked, or its notes, or track and time given, does.
    public int BlocksVersion { get; private set; }

    public TrainSheet SheetOf(int train) => _sheets.GetValueOrDefault(train, TrainSheet.Blank);

    /// The times a train's passed control points, the newest last.
    public IReadOnlyList<TrainOs> OsOf(int train) => _os.TryGetValue(train, out var times) ? times : [];

    /// The trains with a sheet or times.
    public IEnumerable<int> Sheeted => _sheets.Keys.Union(_os.Keys);

    public IReadOnlyDictionary<(BlockedKind, int), DeviceBlock> DeviceBlocks => _deviceBlocks;

    public IReadOnlyDictionary<int, (string Ok, string Until)> TimeWhen => _timeWhen;

    /// The railroad's time so many seconds on.
    private static string Clock(double on = 0.0)
    {
        var minutes = (int)Math.Floor(SkyClock.Now.SkyHour * 60.0 + on / 60.0) % 1440;
        return $"{minutes / 60:00}:{minutes % 60:00}";
    }

    /// A train's sheet written (the host's).
    public void Write(int train, TrainSheet sheet)
    {
        if (SheetOf(train) == sheet)
            return;
        _sheets[train] = sheet;
        SheetsToTell.Add(train);
    }

    /// The host's word of a train's sheet and times taken in.
    public void TakeSheet(int train, TrainSheet sheet, List<TrainOs> times)
    {
        _sheets[train] = sheet;
        _os[train] = times;
    }

    /// The trains going by control points seen (the host's: Look's circuits just found): each whose leading end has come onto one's circuit
    /// since it was last looked at.
    private void NoticeOs(IReadOnlyList<Train> trains)
    {
        HandThrown();
        foreach (var train in trains)
        {
            if (Math.Abs(train.Speed) < OsMoving || train.Path.Legs.Count == 0)
                continue;
            var ahead = train.Speed > 0.0;
            var segment = train.Path.Legs[ahead ? ^1 : 0].Segment;
            var circuit = Network.CircuitOf(segment).Key;
            var was = _osIn.GetValueOrDefault(train.Id, circuit);
            _osIn[train.Id] = circuit;
            if (was == circuit || !_controlPointIn.TryGetValue(circuit, out var at) || !Network.Junctions.TryGetValue(at, out var junction))
                continue;
            if (!_os.TryGetValue(train.Id, out var times))
                _os[train.Id] = times = [];
            var os = new TrainOs(Clock(), CallOf(junction), (segment.Name ?? "").ToUpperInvariant(), (int)Math.Round(Math.Abs(train.Speed) * Units.MphPerMetrePerSecond), WayOf(train, ahead));
            if (times.Count > 0 && times[^1] is var last && (last.Location, last.Direction) == (os.Location, os.Direction))
                continue;
            times.Add(os);
            if (times.Count > MostOs)
                times.RemoveAt(0);
            SheetsToTell.Add(train.Id);
        }

        if (_osIn.Count > trains.Count || _sheets.Count > trains.Count || _os.Count > trains.Count)
            foreach (var gone in _osIn.Keys.Union(Sheeted).Where(id => !trains.Any(t => t.Id == id)).ToList())
            {
                _osIn.Remove(gone);
                _sheets.Remove(gone);
                _os.Remove(gone);
            }
    }

    /// Which way a train's going: the way it lies, mostly, from its end behind to its end ahead.
    private string WayOf(Train train, bool ahead)
    {
        var (frontLeg, frontAlong) = train.Path.At(0.0);
        var (rearLeg, rearAlong) = train.Path.At(train.Path.Length);
        var (front, rear) = (railway.Place(frontLeg, frontAlong).At, railway.Place(rearLeg, rearAlong).At);
        var (x, z) = ahead ? (front.X - rear.X, front.Z - rear.Z) : (rear.X - front.X, rear.Z - front.Z);
        return Math.Abs(x) > Math.Abs(z) ? x > 0.0 ? "EAST" : "WEST" : z < 0.0 ? "NORTH" : "SOUTH";
    }

    /// Something blocked or let be (Block, done) set down, by who (the host's).
    public void NoteBlock(int segment, int junction, int signal, bool on, int player)
    {
        var key = signal >= 0 ? (BlockedKind.Signal, signal) : junction >= 0 ? (BlockedKind.Switch, junction)
            : (BlockedKind.Track, Network.Segments.TryGetValue(segment, out var s) ? Network.WholeCircuit(s).Key : segment);
        if (on)
            _deviceBlocks.TryAdd(key, new DeviceBlock(key.Item1, key.Item2, player, Clock(), ""));
        // (A circuit's let be whole, whatever it was called when it was blocked.)
        foreach (var gone in _deviceBlocks.Keys.Where(k => !(k.Item1 switch { BlockedKind.Track => _blockedSegments, BlockedKind.Switch => _blockedSwitches, _ => _blockedSignals }).Contains(k.Item2)).ToList())
            _deviceBlocks.Remove(gone);
        BlocksVersion++;
    }

    /// A block's notes written (the host's).
    public void WriteNotes(BlockedKind kind, int id, string notes)
    {
        if (!_deviceBlocks.TryGetValue((kind, id), out var block) || block.Notes == notes)
            return;
        _deviceBlocks[(kind, id)] = block with { Notes = notes };
        BlocksVersion++;
    }

    /// Track and time given (or changed), or ended, set down.
    private void NoteTime(int id, double seconds)
    {
        _timeWhen[id] = (_timeWhen.TryGetValue(id, out var was) ? was.Ok : Clock(), Clock(seconds));
        BlocksVersion++;
    }

    private void ForgetTime(int id)
    {
        if (_timeWhen.Remove(id))
            BlocksVersion++;
    }

    /// The host's word of what's blocked, and of track and time, taken in.
    public void TakeBlocks(IEnumerable<DeviceBlock> blocks, IEnumerable<(int Id, string Ok, string Until)> times)
    {
        _deviceBlocks.Clear();
        foreach (var block in blocks)
            _deviceBlocks[(block.Kind, block.Id)] = block;
        _timeWhen.Clear();
        foreach (var (id, ok, until) in times)
            _timeWhen[id] = (ok, until);
        BlocksVersion++;
    }
}
