using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.Core.Settings;

namespace Highball.Screens;

/// Where the alerter's got to: quiet (timing), warning (its light flashing), alarm (sounding too), or penalty (it's taken the brakes).
public enum AlerterState { Quiet, Warning, Alarm, Penalty }

/// The alerter on the engine this player drives (Settings.Alerter), worked on their side as their controls are: it times from the last
/// time the driver touched a control (any of the train's controls changed, the horn blown, or the alerter reset, X) while the train's
/// moving; run out, its light flashes (Warning), then its alarm sounds too (Alarm: the Cab bank's Alerter1, then Alerter2), then it makes
/// a penalty application (Penalty: the driver's controls put to the automatic brake at full service, the throttle at idle and the
/// dynamic brake off, and held there, Alerter3 sounding) till the driver's put the automatic brake handle to full service (or the train in emergency) and
/// reset it. Realistic: its time before it warns shorter the faster the train goes (RealisticSeconds); simple, SimpleSeconds at any
/// speed. Stopped, it's quiet and times nothing (but a penalty holds till it's recovered from).
public sealed class Alerter : IDisposable
{
    public AlerterState State { get; private set; }

    /// Whether its penalty's on (the controls sent are Sent's, not the driver's).
    public bool Penalty => State == AlerterState.Penalty;

    /// How long it waits for the driver before it warns (seconds): simple, at any speed; realistic, 2400 over the speed in miles an
    /// hour (an alerter's usual rule), no longer than its most nor shorter than its least.
    private const double SimpleSeconds = 60.0, RealisticMost = 60.0, RealisticLeast = 25.0, RealisticRule = 2400.0;

    /// How long its light flashes alone before its alarm sounds, and how long its alarm sounds before its penalty (seconds; Alerter2
    /// from halfway through it).
    private const double WarningSeconds = 10.0, AlarmSeconds = 10.0;

    /// Below this the train's taken as stopped (metres a second: about a mile an hour).
    private const double Moving = 0.45;

    /// How long since it was last reset (seconds), and what the controls were last frame (a change is the driver's touch).
    private double _since;
    private object? _last;
    private int _train = -1;

    private const string Bank = "Cab";
    private bool _bank;
    private readonly Emitter?[] _alarms = new Emitter?[3];

    /// Brought up to date for a frame (seconds since the last; none while the game's paused) for the train this player drives (none,
    /// not driving) and their controls for it; reset, whether its reset key was pressed.
    public void Update(double dt, Train? train, TrainControls c, bool reset)
    {
        var mode = Settings.Current.Alerter;
        if (mode == AlerterMode.Off || train is null)
        {
            Quiet(null);
            _last = null;
            _train = -1;
            Sound(-1);
            return;
        }

        var now = (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell, c.LeadSand);
        var touched = reset || (_train == train.Id && _last is { } last && !last.Equals(now));
        if (_train != train.Id)
            Quiet(train.Id);
        _last = now;

        if (State == AlerterState.Penalty)
        {
            if (reset && (c.Automatic >= 0.995 || c.Emergency))
                Quiet(train.Id);
        }
        else if (Math.Abs(train.Speed) < Moving || touched)
            Quiet(train.Id);
        else
        {
            _since += dt;
            var mph = Math.Abs(train.Speed) * Units.MphPerMetrePerSecond;
            var wait = mode == AlerterMode.Simple ? SimpleSeconds : Math.Clamp(RealisticRule / Math.Max(mph, 1.0), RealisticLeast, RealisticMost);
            State = _since < wait ? AlerterState.Quiet
                : _since < wait + WarningSeconds ? AlerterState.Warning
                : _since < wait + WarningSeconds + AlarmSeconds ? AlerterState.Alarm
                : AlerterState.Penalty;
            _alarmed = _since - wait - WarningSeconds;
        }

        // (Through a penalty the driver's controls are put where it holds them, and held there: the throttle and the dynamic brake off,
        // the automatic brake at full service at least.)
        if (State == AlerterState.Penalty)
        {
            (c.Notch, c.Dynamic, c.Automatic) = (0, 0.0, Math.Max(c.Automatic, 1.0));
            _last = (c.Reverser, c.Notch, c.Dynamic, c.Automatic, c.Emergency, c.Independent, c.Sand, c.Front, c.Rear, c.Ditch, c.Bail, c.Horn, c.Bell, c.LeadSand);
        }

        Sound(State switch
        {
            AlerterState.Alarm => _alarmed < AlarmSeconds * 0.5 ? 0 : 1,
            AlerterState.Penalty => 2,
            _ => -1,
        });
    }

    /// How long its alarm's been sounding (seconds).
    private double _alarmed;

    /// Whether its light's lit this moment (flashing twice a second while it warns or sounds, steady through a penalty).
    public bool Lit => State == AlerterState.Penalty || State != AlerterState.Quiet && _since % 0.5 < 0.25;

    /// The controls to send for the driver's: through a penalty, the automatic brake at full service (at least) and the throttle at idle
    /// (the driver's controls are put there too: Update).
    public (int Notch, double Automatic) Sent(TrainControls c) => Penalty ? (0, Math.Max(c.Automatic, 1.0)) : (c.Notch, c.Automatic);

    private void Quiet(int? train)
    {
        (State, _since, _alarmed) = (AlerterState.Quiet, 0.0, 0.0);
        _train = train ?? -1;
    }

    /// One of its alarm's stages sounding (0 to 2), the others stopped; none, -1.
    private void Sound(int stage)
    {
        for (var k = 0; k < _alarms.Length; k++)
        {
            if (k != stage)
            {
                _alarms[k]?.Stop();
                continue;
            }

            if (!_bank)
            {
                AudioEngine.LoadBank(Bank);
                _bank = true;
            }

            (_alarms[k] ??= Emitter.Make($"event:/Cab/Alerter{k + 1}"))?.Start();
        }
    }

    public void Dispose()
    {
        foreach (var alarm in _alarms)
            alarm?.Dispose();
    }
}
