using Highball.World;

namespace Highball.Sim;

/// A subdivision activated or let go of by a player, who's called so.
public sealed record SubdivisionCommand(string Subdivision, bool On, string Name) : Command;

/// Who's dispatching each subdivision (the name its track carries): one player at a time, theirs till they let it go or leave. Only they
/// work what's on it; one nobody has, anyone works. The host's, told to a joined player's copy when it changes (Protocol.WriteDispatchers).
public sealed class Dispatchers
{
    /// The longest a subdivision's or a dispatcher's name may be, and the most subdivisions had at once.
    public const int LongestName = 80;
    private const int Most = 1000;

    /// How much track's looked over for the nearest that's named.
    private const int MostTrack = 400;

    private readonly Dictionary<string, (int Player, string Name)> _had = new(StringComparer.OrdinalIgnoreCase);

    /// The subdivisions somebody has, and who.
    public IReadOnlyDictionary<string, (int Player, string Name)> Had => _had;

    /// Changes whenever they do.
    public int Version { get; private set; }

    public int? PlayerOf(string subdivision) => _had.TryGetValue(subdivision, out var who) ? who.Player : null;

    /// A subdivision activated by a player, or let go of (the host's). Why not, if it can't be.
    public string? Set(string subdivision, bool on, int player, string name)
    {
        if (_had.TryGetValue(subdivision, out var who) && who.Player != player)
            return on ? $"{subdivision}: {NameOf(who)} has it" : null;
        if (on && (subdivision.Length == 0 || _had.Count >= Most))
            return "That subdivision can't be activated";
        if (on)
            _had[subdivision] = (player, name);
        else
            _had.Remove(subdivision);
        Version++;
        return null;
    }

    /// A player gone: theirs let go of.
    public void Left(int player)
    {
        foreach (var subdivision in _had.Where(h => h.Value.Player == player).Select(h => h.Key).ToList())
            _had.Remove(subdivision);
        Version++;
    }

    /// The host's word of them taken in.
    public void Take(IEnumerable<(string Subdivision, int Player, string Name)> had)
    {
        _had.Clear();
        foreach (var (subdivision, player, name) in had)
            _had[subdivision] = (player, name);
        Version++;
    }

    public static string NameOf((int Player, string Name) who) => who.Name.Length > 0 ? who.Name : $"PLAYER {who.Player}";

    /// Why a player can't give a dispatcher's command: somebody else has the subdivision it's on (none, they can; or it's not a dispatcher's).
    public string? Refuses(Command command, int player, TrackNetwork network, Interlocking signals, IReadOnlyList<Train> trains)
    {
        if (_had.Count == 0)
            return null;
        // (A train's on any of the subdivisions it's over: one of them's enough.)
        var on = SubdivisionsOf(command, network, signals, trains);
        if (OfTrain(command) is not null && on.Any(s => PlayerOf(s) is not { } p || p == player))
            return null;
        foreach (var subdivision in on)
            if (_had.TryGetValue(subdivision, out var who) && who.Player != player)
                return $"{NameOf(who)} has the {subdivision}";
        return null;
    }

    /// The train a dispatcher's command's to, if it's to one.
    public static int? OfTrain(Command command) => command switch
    {
        TrainOrderCommand c => c.Train,
        TrainSheetCommand c => c.Train,
        PtcPermitCommand c => c.Train,
        _ => null,
    };

    /// The subdivisions a dispatcher's command works something on (none, where it's not a dispatcher's, or what it's on isn't known).
    public static List<string> SubdivisionsOf(Command command, TrackNetwork network, Interlocking signals, IReadOnlyList<Train> trains)
    {
        IEnumerable<int> Signal(int id) => network.Signals.TryGetValue(id, out var signal) && network.FacingSegment(signal) is { } faced ? [faced.Id] : [];
        IEnumerable<int> Junction(int id) => network.Junctions.TryGetValue(id, out var junction) ? junction.Legs.Where(network.Segments.ContainsKey).Take(1) : [];
        IEnumerable<int> on = OfTrain(command) is { } train ? trains.FirstOrDefault(t => t.Id == train)?.Path.Legs.Select(l => l.Segment.Id) ?? [] : command switch
        {
            SignalCommand c => Signal(c.Signal),
            RouteCommand c => Signal(c.Signal),
            ThrowCommand { Crew: false } c => Junction(c.Junction),
            LocalCommand c => Junction(c.Junction),
            BlockCommand c => c.Signal >= 0 ? Signal(c.Signal) : c.Junction >= 0 ? Junction(c.Junction) : [c.Segment],
            // (A drawbridge's the dispatcher's; a turntable's anyone's.)
            BridgeCommand c => network.Objects.TryGetValue(c.Bridge, out var bridge) && MovingModels.Of(bridge) is { Turntable: false } ? network.TrackOf(bridge).Select(s => s.Id) : [],
            BlockNotesCommand c => c.Kind switch { BlockedKind.Signal => Signal(c.Id), BlockedKind.Switch => Junction(c.Id), _ => [c.Id] },
            TrackTimeCommand c => [.. c.Segments, .. signals.TrackTimes.GetValueOrDefault(c.Id)?.Segments ?? []],
            OrderCommand c => [.. c.Segments, .. signals.Orders.GetValueOrDefault(c.Id)?.Segments ?? []],
            _ => [],
        };
        return [.. on.Distinct().Select(id => network.Segments.TryGetValue(id, out var segment) ? SubdivisionOf(segment) : "")
            .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// The subdivision a segment's on: its name, else the nearest named track's along the track (as far as it's read in).
    public static string SubdivisionOf(TrackSegment segment)
    {
        var seen = new HashSet<TrackSegment>();
        var queue = new PriorityQueue<TrackSegment, double>([(segment, 0.0)]);
        while (seen.Count < MostTrack && queue.TryDequeue(out var at, out var along))
        {
            if (!seen.Add(at))
                continue;
            if (at.Name is { Length: > 0 } name)
                return name;
            foreach (var node in (ReadOnlySpan<TrackNode>)[at.From, at.To])
                foreach (var next in node.Segments)
                    if (!seen.Contains(next))
                        queue.Enqueue(next, along + next.Part.Length);
        }

        return "";
    }
}
