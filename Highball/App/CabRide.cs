using System.Numerics;
using Highball.Sim;

namespace Highball.App;

/// What the engineer feels riding in the cab, and so what the cab camera does: the car's body (CarMotion) carries the cab floor; on it an
/// air-ride seat (a spring and damper up and down, with so much travel and a bump at either end); on that the upper body, swaying and
/// leaning as two damped pendulums the floor's acceleration swings (thrown to the left in a right-hand curve, back as it pulls away); and
/// the head on top, which holds itself partly level (Head stabilisation: the share of the body's roll and pitch it takes out). A
/// tremble with speed, and knocks (joints, frogs, crossings, couplings) kicked into the seat; and its own engine's shake through the
/// floor (CabEngine). An isolated cab (its file's Cab Isolated) sits on mounts off the frame: what comes up through them filtered (the
/// floor's quick jerks smoothed, the knocks, the track's vibration and the engine's shake softened), its sway and lean as before. All
/// scaled by Cab motion (0: the camera fixed in the cab, as it was).
public sealed class CabRide
{
    /// The seat's spring (hertz), its damping (share of critical) and its travel either way (metres).
    private const double SeatHz = 1.6, SeatDamping = 0.35, SeatTravel = 0.045;

    /// The upper body as a pendulum: its length (hips to eyes, metres), how quickly it sways side to side and leans fore and aft
    /// (hertz), and its damping (a share of critical).
    private const double TorsoLength = 0.62, SwayHz = 1.1, LeanHz = 1.0, TorsoDamping = 0.45;

    /// The cab floor's vibration from the track at 60 mph on typical track (m/s² RMS: up, across, along), growing with speed and how
    /// rough the track is (taken no rougher than MostRough); and how much bigger it's shown than it is (a real cab's is about a
    /// millimetre; shown much bigger, its quick shake reads on screen as the view jittering up and down).
    private const double VibrationUp = 0.18, VibrationAcross = 0.12, VibrationAlong = 0.05, VibrationAt = 26.8, VibrationShown = 1.5, MostRough = 1.5;

    /// Its own engine's shake through the floor (m/s² up; across, EngineAcross of it; along, EngineAlong), kept to about what the track's
    /// gives at a walking pace to 30 mph: at idle (lumpy, its firing uneven, EngineLumpy of it coming and going), at notch 8 (smooth);
    /// cranking (its cylinders' compressions, slow and uneven); firing up just after it catches (EngineCatch more, dying away over
    /// CatchSettle seconds); and the knocks into the seat as it catches and as it rocks to a stop (m/s).
    private const double EngineIdle = 0.06, EngineFull = 0.09, EngineCrank = 0.10, EngineAcross = 0.6, EngineAlong = 0.3, EngineLumpy = 0.35,
        EngineCatch = 1.2, CatchSettle = 1.5, CatchKnock = 0.025, StopKnock = 0.018;

    /// Its engine as it was last frame, and how long since it last caught (seconds).
    private EngineState _engineWas = EngineState.Stopped;
    private double _sinceCatch = double.PositiveInfinity;

    /// An isolated cab's mounts: the floor's motion passed through them only below MountHz (hertz: its sway and lean, not its jerks), and
    /// how much of the knocks, the track's vibration and the engine's shake gets through them.
    private const double MountHz = 4.0, IsolatedKnock = 0.45, IsolatedVibration = 0.4, IsolatedEngine = 0.35;

    /// The floor's acceleration as it's come through an isolated cab's mounts.
    private Vector3 _mounted;

        /// How far it may sway or lean (radians).
    private const double MostSway = 0.12;

    /// The seat's travel and its rate (up), and the upper body's sway (top to the left) and lean (top back), and their rates.
    private double _seat, _seatD, _sway, _swayD, _lean, _leanD;

    /// The cab's roll lately (radians, as Roll), what it's settled at: its cant's and its steady lean's, not its rocking.
    private float _cabRoll;
    private bool _cabRollSet;

    /// How long the cab's roll takes to count as where it's settled (seconds): longer than its rock (about a second a swing), shorter
    /// than a curve's spiral takes to tip it.
    private const float CabRollSettle = 1.2f;
    private double _clock;

    /// The eye moved off where it sits (body metres: X to the left, Y up, Z ahead), and the view's roll (plus: right side down) and
    /// pitch (plus: up) to add, worked out last Step.
    public (double X, double Y, double Z) Eye { get; private set; }
    public float Roll { get; private set; }
    public float Pitch { get; private set; }

    /// A hard knock through the cab (the train hitting something: a road vehicle at a crossing), as hard as what it hit was heavy (kg):
    /// thrown forward in the seat.
    public void Jolt(double mass) => _leanD -= Math.Min(mass / 2000.0, 6.0) * 0.4;

    /// Back at rest: a new cab ridden in.
    public void Restart() => (_seat, _seatD, _sway, _swayD, _lean, _leanD, Eye, Roll, Pitch, _cabRollSet, _engineWas, _sinceCatch, _mounted) =
        (0, 0, 0, 0, 0, 0, default, 0f, 0f, false, EngineState.Stopped, double.PositiveInfinity, Vector3.Zero);

    /// One frame (seconds) riding a body (null: no car motion: only the tremble) turned as it is, at a speed (m/s), its own engine as it
    /// runs (none, a car's or no engine's), its cab isolated or not; gain is Cab motion, steady Head stabilisation.
    public void Step(CarMotion.Body? body, Quaternion turn, double speed, double dt, float gain, float steady, CabEngine? engine = null,
        bool isolated = false)
    {
        // (The cab's roll: on a cant, the cab and the engineer in it lean together, the view with them.)
        var across = Vector3.Transform(Vector3.UnitX, turn);
        var bodyRoll = MathF.Asin(Math.Clamp(across.Y, -1f, 1f));
        if (gain <= 0f || dt <= 0.0)
        {
            // (No cab motion: the camera fixed in the cab, tipped as it is.)
            Restart();
            Roll = bodyRoll;
            return;
        }

        dt = Math.Min(dt, 0.1);
        _clock += dt;
        var floor = body?.Floor ?? Vector3.Zero;
        var soften = isolated ? IsolatedKnock : 1.0;
        var knock = (body?.Knock ?? 0.0) * soften;
        // (Stepped in pieces no longer than a 240th of a second, so the stiffest of it stays steady at any frame rate.)
        var steps = Math.Max(1, (int)Math.Ceiling(dt * 240.0));
        var h = dt / steps;
        var (ws, wsw, wl) = (2.0 * Math.PI * SeatHz, 2.0 * Math.PI * SwayHz, 2.0 * Math.PI * LeanHz);
        _seatD -= knock * 0.012;
        // (Its engine catching, a knock up through the seat; and coming to a stop, it rocks once on its mounts.)
        var state = engine?.State ?? EngineState.Stopped;
        if (state == EngineState.Running && _engineWas == EngineState.Cranking)
            (_seatD, _swayD, _sinceCatch) = (_seatD + CatchKnock * soften, _swayD + CatchKnock * soften * 0.3 / TorsoLength, 0.0);
        if (state == EngineState.Stopped && _engineWas == EngineState.Stopping)
            (_seatD, _swayD) = (_seatD - StopKnock * soften, _swayD - StopKnock * soften * 0.3 / TorsoLength);
        _engineWas = state;
        _sinceCatch += dt;
        _swayD += (body?.KnockSide ?? 0.0) * soften * 0.012 / TorsoLength;
        // (Its plow hitting deeper snow: thrown forward in the seat, a few degrees at the hardest.)
        _leanD -= (body?.KnockAlong ?? 0.0) * soften * 0.12;
        var mount = 1.0 - Math.Exp(-2.0 * Math.PI * MountHz * h);
        var raw = floor;
        for (var k = 0; k < steps; k++)
        {
            // (Through an isolated cab's mounts, the floor's quick jerks smoothed away.)
            if (isolated)
            {
                _mounted += (raw - _mounted) * (float)mount;
                floor = _mounted;
            }

            // (The floor rising leaves the seat behind, squashed: so its acceleration up pushes the seat's travel down.)
            _seatD += (-ws * ws * _seat - 2.0 * SeatDamping * ws * _seatD - floor.Y) * h;
            _seat += _seatD * h;
            if (Math.Abs(_seat) > SeatTravel)
            {
                // (At the end of its travel: a bump, and it comes back off the stop.)
                _seat = Math.CopySign(SeatTravel, _seat);
                _seatD = -0.3 * _seatD;
            }

            _swayD += (-wsw * wsw * _sway - 2.0 * TorsoDamping * wsw * _swayD + floor.X / TorsoLength) * h;
            _sway = Math.Clamp(_sway + _swayD * h, -MostSway, MostSway);
            _leanD += (-wl * wl * _lean - 2.0 * TorsoDamping * wl * _leanD + floor.Z / TorsoLength) * h;
            _lean = Math.Clamp(_lean + _leanD * h, -MostSway, MostSway);
        }

        // (The track's vibration through the floor, each way as hard as it is at 60 mph on typical track, more with speed (as its
        // square root past there) and roughness: a few frequencies the wheels and the body's panels ring at, each way its own, turned
        // from acceleration into how far the eye moves at them, and shown VibrationShown times as big.)
        var v = Math.Abs(speed);
        var bySpeed = v < VibrationAt ? v / VibrationAt : Math.Sqrt(v / VibrationAt);
        var rough = Math.Clamp(body?.Roughness ?? 1.0, 0.3, MostRough);
        var t = _clock;
        double Ring(double phase) =>
            (Math.Sin(t * Math.Tau * 4.1 + phase) * 0.7 + Math.Sin(t * Math.Tau * 7.3 + phase * 1.7) * 0.3)
            / Math.Pow(Math.Tau * 5.0, 2.0) * 1.414;
        // (And the shudder of the snow its plow's cutting, on top: Body.Shudder.)
        var vibration = (bySpeed * rough + (body?.Shudder ?? 0.0)) * VibrationShown * (isolated ? IsolatedVibration : 1.0);
        var (shakeUp, shakeAcross, shakeAlong) = (VibrationUp * vibration * Ring(0.0), VibrationAcross * vibration * Ring(1.9), VibrationAlong * vibration * Ring(4.4));
        if (engine is { } e && EngineShake(e, t) is var (hard, hz) && hard > 0.0)
        {
            // (Its engine's: so hard, at its own frequencies (a firing one and one under it), turned into how far the eye moves as the
            // track's is, so the two weigh alike.)
            double Firing(double phase) =>
                (Math.Sin(t * Math.Tau * hz + phase) * 0.7 + Math.Sin(t * Math.Tau * hz * 0.53 + phase * 1.3) * 0.3) / Math.Pow(Math.Tau * 5.0, 2.0) * 1.414;
            var shown = hard * VibrationShown * (isolated ? IsolatedEngine : 1.0);
            (shakeUp, shakeAcross, shakeAlong) = (shakeUp + shown * Firing(0.7), shakeAcross + shown * EngineAcross * Firing(2.3), shakeAlong + shown * EngineAlong * Firing(5.1));
        }
        var g = (double)gain;
        Eye = (g * (TorsoLength * Math.Sin(_sway) + shakeAcross), g * (_seat + shakeUp), g * (-TorsoLength * Math.Sin(_lean) + shakeAlong));

        // (The head takes out a share of the cab's rocking, not of the roll it's settled at: through a canted curve the cab leans and stays
        // leaned, its floor square to what the engineer's pressed into it, and nothing holds the head upright against that; the view leans
        // with it, its horizon tipped. Taking out a share of all of it, the horizon stayed level through a cant as no one's would. And
        // a share of its own sway.)
        if (!_cabRollSet)
            (_cabRoll, _cabRollSet) = (bodyRoll, true);
        _cabRoll += (bodyRoll - _cabRoll) * MathF.Min(1f, (float)dt / CabRollSettle);
        var keep = 1f - Math.Clamp(steady, 0f, 1f);
        var rocking = bodyRoll - _cabRoll;
        Roll = bodyRoll - MathF.Min(gain, 1f) * (1f - keep) * rocking - gain * keep * (float)_sway * 0.4f;
        Pitch = -gain * (1f - keep) * (float)(body?.Pitch ?? 0.0) + gain * keep * (float)_lean * 0.3f;
    }

    /// How hard its engine shakes the floor (m/s² up) and how fast (hertz), as it runs: cranking, its compressions' slow uneven shudder;
    /// running, lumpy at idle and smoothing out as it revs (rougher still just after it's caught); running down, dying away with its speed.
    private (double Hard, double Hz) EngineShake(CabEngine e, double t)
    {
        var idle = Math.Max(e.Idle, 1.0);
        var share = Math.Clamp((e.Rpm - idle) / Math.Max(e.Full - idle, 1.0), 0.0, 1.0);
        // (Its firing's unevenness: a slow coming and going, its own, made of two beats that never line up.)
        var lumps = 1.0 + Math.Sin(t * Math.Tau * 0.9) * Math.Sin(t * Math.Tau * 1.7 + 0.6);
        return e.State switch
        {
            EngineState.Cranking => (EngineCrank * (0.6 + 0.4 * lumps * Math.Abs(Math.Sin(t * Math.Tau * 1.3))), 2.5),
            EngineState.Running => ((EngineIdle + (EngineFull - EngineIdle) * share) * (1.0 + EngineLumpy * (1.0 - share) * (lumps - 1.0))
                * (1.0 + EngineCatch * Math.Exp(-_sinceCatch / CatchSettle)), 5.0 + 6.0 * share),
            EngineState.Stopping => (EngineIdle * Math.Clamp(e.Rpm / idle, 0.0, 1.0) * lumps, Math.Max(5.0 * e.Rpm / idle, 2.0)),
            _ => (0.0, 1.0),
        };
    }
}

/// The engine of the cab ridden in, as its shake's worked out from it (CabRide): what it's doing, its speed (rpm), and its idle's and
/// notch 8's.
public readonly record struct CabEngine(EngineState State, double Rpm, double Idle, double Full);
