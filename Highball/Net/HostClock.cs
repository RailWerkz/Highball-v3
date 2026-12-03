using Highball.Sim;

namespace Highball.Net;

/// Where the host's simulation is, as a joined player's copy follows it. Each snapshot's stamped with the host's clock (its step,
/// Simulation.Tick, and how far into the next, Alpha), and how far that's ahead of this copy's own clock as it came in (its lead, in
/// steps: when it arrived, as the network's thread took it, not when this player's frame got round to it) is kept for the last Window
/// of them. The most it's been ahead is the snapshot that came quickest, held up least on the way; every
/// snapshot's held up by that and half the quickest recent ping (timed by when it went and when it came back, the
/// host sending it straight back as it arrives, so neither game's frames are in it), and one that
/// came slower by as much more. So each is run on by as many steps as it's really behind (Behind), not a guess from the ping alone: at
/// speed, a guess out by a step is a jump. Both clocks are read to a fraction of a step, so the step a snapshot's run on to doesn't
/// flip with where in their steps the two games happened to be. The most it's been ahead (and half the ping, followed once it's
/// changed by more than a step) gives the whole steps the host's clock is ahead of this copy's (Offset), every snapshot run on by
/// that: it's moved only once they've been more than Drift away from it for Hold snapshots running, or at once ClockMove or more, so
/// one snapshot that came quicker than the rest (the most it's been ahead up, and down again once it's out of the Window) doesn't run
/// every train on a step further and then a step less (at speed, each a correction of a step's travel); the clocks drifting apart
/// still moves it, a step at a time. The ping's the quickest of the last Pings, so one held up by a frozen frame isn't taken as the
/// network's.
public sealed class HostClock
{
    /// How many snapshots' leads are kept (two seconds' worth), how many pings (one a second); how many running the clocks have to be
    /// more than Drift steps away from Offset for it to be moved (three seconds' worth: longer than one quick snapshot's kept in the
    /// Window), and how far away moves it at once (steps).
    private const int Window = 40, Pings = 10, Hold = 60;
    private const double Drift = 0.75;
    public const int ClockMove = 6;

    private readonly double[] _leads = new double[Window];
    private readonly double[] _pings = new double[Pings];
    private int _count, _at, _pingCount, _pingAt, _latency, _away;
    private double _most = double.NegativeInfinity;
    private int? _offset;

    /// How long a message takes there and back: the quickest of the last pings (seconds; none yet, 0).
    public double RoundTrip { get; private set; }

    /// How old the last snapshot was (seconds: how far it was run on), and how unevenly they're coming (seconds: how far apart the
    /// quickest and the slowest kept came).
    public double Age { get; private set; }
    public double Spread { get; private set; }

    /// The last snapshot's age in steps, and the most the host's clock has lately been ahead of this copy's (steps: a sudden change in it,
    /// one game or the other hitched, or its clock ran on at another rate).
    public int Steps { get; private set; }
    public double Lead => _most;

    /// The whole steps the host's clock is taken to be ahead of this copy's (and a snapshot's on its way), what every snapshot's run
    /// on by past its stamp.
    public int Offset => _offset ?? 0;

    /// Whether a snapshot's been kept yet (Offset worked out).
    public bool Known => _offset is not null;

    /// How far behind the host's clock other players' trains are drawn (steps: TrainPoses.Between): long enough for the snapshot after
    /// the step drawn to be in, two of them apart and as unevenly as they come. The most its clock's run faster or slower to keep there.
    public const double ShownBehind = 0.125 / Simulation.Step;
    private const double Slew = 0.01;

    /// The host's step other players' trains are drawn at (steps, to a fraction), once a snapshot's been kept: ShownBehind its clock,
    /// run on with this copy's and kept there by running a little faster or slower (Slew), never jumping, so the clocks drifting apart
    /// or a snapshot coming quicker than the rest doesn't move them; put there at once only when it's out by more than ShownBehind.
    public double? Shown { get; private set; }

    /// Once a frame: Shown run on by so many seconds, this copy's clock where it is (steps).
    public void Show(double local, double seconds)
    {
        if (!Known)
            return;
        var target = local + _most + _latency - ShownBehind;
        var run = seconds / Simulation.Step;
        if (Shown is not { } shown || Math.Abs(target - (shown + run)) > ShownBehind)
        {
            Shown = target;
            return;
        }

        Shown = shown + run * (1.0 + Math.Clamp((target - (shown + run)) * 0.05, -Slew, Slew));
    }

    /// A ping back from the host, so many seconds after it went.
    public void Pinged(double took)
    {
        _pings[_pingAt] = took;
        (_pingAt, _pingCount) = ((_pingAt + 1) % Pings, Math.Min(_pingCount + 1, Pings));
        RoundTrip = _pings.Take(_pingCount).Min();
    }

    /// How many steps a snapshot stamped with the host's clock (steps) is behind this copy's step now, where this copy's clock was when
    /// it arrived (steps). Not kept (an older one that came in the same frame as a newer, kept already), it's only worked out: it says
    /// nothing of how quick they come.
    public int Behind(double host, double arrived, int now, bool kept = true)
    {
        if (kept)
        {
            _leads[_at] = host - arrived;
            (_at, _count) = ((_at + 1) % Window, Math.Min(_count + 1, Window));
            var least = double.PositiveInfinity;
            _most = double.NegativeInfinity;
            for (var k = 0; k < _count; k++)
                (_most, least) = (Math.Max(_most, _leads[k]), Math.Min(least, _leads[k]));
            var latency = (int)Math.Round(RoundTrip * 0.5 / Simulation.Step);
            if (Math.Abs(latency - _latency) > 1)
                _latency = latency;
            Spread = (_most - least) * Simulation.Step;

            var ahead = _most + _latency;
            var away = _offset is { } offset ? Math.Abs(ahead - offset) : double.PositiveInfinity;
            _away = away > Drift ? _away + 1 : 0;
            if (_away >= Hold || away >= ClockMove)
                (_offset, _away) = ((int)Math.Round(ahead), 0);
        }

        // (Run on to the host's step at this copy's own: its clock's whole steps, as its trains are.)
        var steps = now + Offset - (int)Math.Floor(host);
        if (kept)
            (Steps, Age) = (steps, steps * Simulation.Step);
        return steps;
    }
}
