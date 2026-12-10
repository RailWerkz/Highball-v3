namespace Highball.Sim;

/// Where a train's PTC has got to (Screens.Ptc): starting itself up, cut out, being initialized by its crew, initialized but not
/// enforcing, enforcing, or holding the train to restricted speed and no more.
public enum PtcState : byte { SelfTest, CutOut, Initializing, Disengaged, Active, Restricted }

/// What the dispatcher lets a train's crew do with its PTC: cut it out, or run in restricted mode.
public enum PtcPermit : byte { CutOut, Restricted }

/// A train's PTC as its driver's game told it: how it's getting on, and whether it's braking the train, and where it began to (the milepost).
public sealed record TrainPtc(PtcState State, bool Penalty = false, string At = "");

/// The trains' PTC as the dispatcher sees it, and what they've let their crews do: the host's, told to a joined player's copy when
/// it changes (Protocol.WritePtc).
public sealed partial class Interlocking
{
    private readonly Dictionary<int, TrainPtc> _ptc = [];
    private readonly Dictionary<int, (int Id, PtcPermit Permit)> _permits = [];
    private int _nextPermit = 1;
    private bool _ptcTaken;

    public IReadOnlyDictionary<int, TrainPtc> Ptc => _ptc;

    /// What each train's crew have been let do, not yet done (each with its own number).
    public IReadOnlyDictionary<int, (int Id, PtcPermit Permit)> Permits => _permits;

    /// Changes whenever any train's PTC does, or what's let.
    public int PtcVersion { get; private set; }

    /// A train's PTC told of by its driver (the host's): one that's gone's forgotten.
    public void Report(int train, TrainPtc ptc, IReadOnlyList<Train> trains)
    {
        var was = _ptc.GetValueOrDefault(train);
        if (was == ptc)
            return;
        foreach (var gone in _ptc.Keys.Concat(_permits.Keys).Where(id => id != train && !trains.Any(t => t.Id == id)).ToList())
        {
            _ptc.Remove(gone);
            _permits.Remove(gone);
        }

        _ptc[train] = ptc;
        // (What it was let do, done.)
        if (_permits.TryGetValue(train, out var let) && ptc.State == (let.Permit == PtcPermit.CutOut ? PtcState.CutOut : PtcState.Restricted))
            _permits.Remove(train);
        PtcVersion++;
        if (ptc.Penalty && was is not { Penalty: true })
            Happened?.Invoke(new SignalEvent(SignalEventKind.PtcPenalty, train, 0));
    }

    /// Whether a train's crew can be let do something with its PTC.
    public bool MayPermit(Train train, PtcPermit permit) => train.Driver != Train.NoDriver && _ptc.TryGetValue(train.Id, out var ptc)
        && (ptc.State is PtcState.Active or PtcState.Disengaged || ptc.State == PtcState.Restricted && permit == PtcPermit.CutOut);

    /// A train's crew let do something with its PTC (the host's). Why not, if they can't be.
    public string? LetPtc(Train train, PtcPermit permit)
    {
        if (!Enum.IsDefined(permit) || !MayPermit(train, permit))
            return "That train's PTC isn't running";
        _permits[train.Id] = (_nextPermit++, permit);
        PtcVersion++;
        Happened?.Invoke(new SignalEvent(SignalEventKind.PtcPermitted, train.Id, (int)permit));
        return null;
    }

    /// The host's word of the trains' PTC, and what's let, taken in.
    public void TakePtc(Dictionary<int, TrainPtc> ptc, Dictionary<int, (int Id, PtcPermit Permit)> permits)
    {
        var events = new List<SignalEvent>();
        if (_ptcTaken)
        {
            events.AddRange(ptc.Where(p => p.Value.Penalty && _ptc.GetValueOrDefault(p.Key) is not { Penalty: true }).Select(p => new SignalEvent(SignalEventKind.PtcPenalty, p.Key, 0)));
            events.AddRange(permits.Where(p => _permits.GetValueOrDefault(p.Key).Id != p.Value.Id).Select(p => new SignalEvent(SignalEventKind.PtcPermitted, p.Key, (int)p.Value.Permit)));
        }

        _ptcTaken = true;
        _ptc.Clear();
        _permits.Clear();
        foreach (var (train, own) in ptc)
            _ptc[train] = own;
        foreach (var (train, let) in permits)
            _permits[train] = let;
        PtcVersion++;
        foreach (var e in events)
            Happened?.Invoke(e);
    }
}
