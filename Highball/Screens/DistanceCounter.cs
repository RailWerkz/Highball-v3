using Highball.Sim;

namespace Highball.Screens;

/// The distance counter on the engine this player drives, worked from its IFDs' keys on their side: F1 starts it, then resets it, then
/// starts it again; the 1 key under it switches it between counting up from nothing (on for ever) and counting down from the train's
/// length (reset as it's switched). It counts the distance the train's gone either way. It beeps (CounterBeep) counting up as it
/// reaches the train's length, and counting down as it reaches nothing, where it stops.
public sealed class DistanceCounter
{
    /// Whether it's counting, whether it counts down, and how far the train's gone since it started (metres).
    public bool Running { get; private set; }
    public bool Down { get; private set; }
    private double _gone;

    /// What it counts down from (feet; none, the train's length): its screen's preset.
    public double? PresetFeet { get; set; }

    /// The train it counts for, and where its odometer was last frame (none till it's counted a frame).
    private int _train = -1;
    private double? _last;

    private const double Feet = 3.2808399;

    /// F1: started from nothing, or, counting, reset.
    public void Press()
    {
        Running = !Running;
        (_gone, _last) = (0.0, null);
    }

    /// The 1 key: counting the other way, reset.
    public void Switch()
    {
        Down = !Down;
        (Running, _gone, _last) = (false, 0.0, null);
    }

    /// Counted on for the train driven (none: reset); whether it beeps this frame.
    public bool Update(Train? driven)
    {
        if (driven is null || driven.Id != _train)
        {
            (Running, _gone, _last, _train) = (false, 0.0, null, driven?.Id ?? -1);
            return false;
        }

        var length = PresetFeet is { } preset ? preset / Feet : Train.LengthOf(driven.Cars);
        var before = _gone;
        if (Running && _last is { } last)
            _gone += Math.Abs(driven.Odometer - last);
        _last = driven.Odometer;
        if (!Running || _gone == before)
            return false;
        if (!Down)
            return before < length && _gone >= length;
        if (_gone < length)
            return false;
        Running = false;
        _gone = length;
        return true;
    }

    /// What it shows for a train (feet: counting up, how far; down, how far left of its length), blank for any but the one driven.
    public double FeetFor(Train train) => train.Id != _train ? double.NaN
        : (Down ? Math.Max((PresetFeet is { } preset ? preset / Feet : Train.LengthOf(train.Cars)) - _gone, 0.0) : _gone) * Feet;
}
