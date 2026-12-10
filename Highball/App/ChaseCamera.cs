using System.Numerics;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;

namespace Highball.App;

/// Following a train with a camera: it looks at a place on the train (its lead car, a little up) from so far off, at a turn round it
/// from behind and a tilt down, the train's heading carrying it round as the train turns. It's carried along as the place it follows
/// moves, frame by frame, so it doesn't fall behind a train going fast; and everything else eases: a sudden change in where that is
/// (another car followed: never jerked to the middle of the view), the heading it swings round with (slower, so a curve's taken gently), and the
/// turn, tilt and distance the mouse sets (the right button held, started over the view, turns and tilts it; the wheel, over the view,
/// brings it nearer or further). It's kept above the ground, still looking at the train.
public sealed class ChaseCamera(Camera camera)
{
    /// Whether the right button's held to turn it round the train.
    public bool Looking { get; private set; }

    private (double X, double Y, double Z) _focus, _was;
    private float _heading;
    private bool _placed;

    /// Its turn round the train from behind (radians, + clockwise seen from above), tilt (+ up), and distance (metres): where the mouse
    /// has sent them, and where they've eased to.
    private float _turnTarget, _tiltTarget = -0.28f, _distanceTarget = 45f;
    private float _turn, _tilt = -0.28f, _distance = 45f;

    /// How quickly it catches up (per second, exponential, frame-rate independent: the share of the gap left after dt is exp(-sharpness
    /// * dt)): the place it follows, the heading it swings round with, and the mouse's turn, tilt and distance.
    private const float FollowSharpness = 7f, HeadingSharpness = 2.5f, LookSharpness = 14f;

    private const float NearestDistance = 8f, FurthestDistance = 400f, WheelStep = 1.15f;

    /// Where the keys have moved the place it turns round from where it follows (metres, in the vehicle's frame), and where that's
    /// eased to; how fast the keys move it (metres a second), how far it can go, and how quickly it catches up.
    private Vector3 _offsetTarget, _offset;
    private const float OffsetSpeed = 8f, OffsetReach = 150f, OffsetSharpness = 8f;

    /// How far above the ground it's kept (metres).
    private const double Clearance = 1.5;

    /// The next Update starts at the train, not easing in from wherever it was.
    public void Restart() => (_placed, _offset, _offsetTarget) = (false, Vector3.Zero, Vector3.Zero);

    /// Once a frame: following a place on a train (world metres) heading a way (radians, as the camera's yaw), turned and tilted as the
    /// mouse has it (over: the pointer's over the view, and not over the interface).
    public void Update(bool over, (double X, double Y, double Z) focus, float heading, Quaternion turn, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var dt = io.DeltaTime;
        Looking = ImGui.IsMouseDown(ImGuiMouseButton.Right) && (Looking || (over && ImGui.IsMouseClicked(ImGuiMouseButton.Right)));
        if (Looking)
        {
            var delta = MouseInput.Delta;
            _turnTarget += delta.X * 0.005f;
            _tiltTarget = Math.Clamp(_tiltTarget - delta.Y * 0.005f, -1.4f, 0.6f);
        }

        if (over && io.MouseWheel != 0f)
            _distanceTarget = Math.Clamp(_distanceTarget * MathF.Pow(WheelStep, -io.MouseWheel), NearestDistance, FurthestDistance);

        // (The keys move the place it turns round, as the view has them: W and S ahead and back across the ground, A and D left and right,
        // E and Q up and down; Shift held, faster. Kept on the vehicle (in its own frame, so it stays at that spot on it as it goes round
        // curves), within OffsetReach of where it was, and eased.)
        if (!RailWerkz.UI.Keyboard.KeysBlocked)
        {
            static float Held(string plus, string minus) => (Bindings.Down(plus) ? 1f : 0f) - (Bindings.Down(minus) ? 1f : 0f);
            var (ahead, across, up) = (Held("Camera.Forward", "Camera.Back"), Held("Camera.Right", "Camera.Left"), Held("Camera.Up", "Camera.Down"));
            if (ahead != 0f || across != 0f || up != 0f)
            {
                var (sy, cy) = MathF.SinCos(camera.Yaw);
                var world = new Vector3(sy * ahead + cy * across, up, -cy * ahead + sy * across);
                var speed = OffsetSpeed * (Bindings.Down("Camera.Faster") ? 4f : 1f) * dt;
                _offsetTarget += Vector3.Transform(world, Quaternion.Conjugate(turn)) * speed;
                if (_offsetTarget.Length() > OffsetReach)
                    _offsetTarget = Vector3.Normalize(_offsetTarget) * OffsetReach;
            }
        }

        _offset += (_offsetTarget - _offset) * (1f - MathF.Exp(-OffsetSharpness * dt));
        var moved = Vector3.Transform(_offset, turn);
        focus = (focus.X + moved.X, focus.Y + moved.Y, focus.Z + moved.Z);

        if (!_placed)
        {
            (_focus, _was, _heading, _placed) = (focus, focus, heading, true);
            (_turn, _tilt, _distance) = (_turnTarget, _tiltTarget, _distanceTarget);
        }
        else
        {
            // (Carried by as far as the place it follows moved since the last frame, then what's left of the gap eased.)
            var follow = 1.0 - Math.Exp(-FollowSharpness * dt);
            var carried = (X: _focus.X + focus.X - _was.X, Y: _focus.Y + focus.Y - _was.Y, Z: _focus.Z + focus.Z - _was.Z);
            _focus = (carried.X + (focus.X - carried.X) * follow, carried.Y + (focus.Y - carried.Y) * follow, carried.Z + (focus.Z - carried.Z) * follow);
            _was = focus;
            // (The heading's eased the short way round.)
            var swing = MathF.IEEERemainder(heading - _heading, MathF.Tau);
            _heading += swing * (1f - MathF.Exp(-HeadingSharpness * dt));
            var look = 1f - MathF.Exp(-LookSharpness * dt);
            _turn += (_turnTarget - _turn) * look;
            _tilt += (_tiltTarget - _tilt) * look;
            _distance += (_distanceTarget - _distance) * look;
        }

        // (Behind the train, turned and tilted, looking at it; lifted clear of the ground, then turned down to it again.)
        camera.Yaw = _heading + _turn;
        camera.Pitch = _tilt;
        var forward = camera.Forward;
        var (x, y, z) = (_focus.X - forward.X * _distance, _focus.Y - forward.Y * _distance, _focus.Z - forward.Z * _distance);
        if (source.TryHeightAt(x, z, out var ground) && y < ground + Clearance)
        {
            y = ground + Clearance;
            var (dx, dy, dz) = (_focus.X - x, _focus.Y - y, _focus.Z - z);
            camera.Pitch = (float)Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz));
        }

        (camera.X, camera.Y, camera.Z) = (x, y, z);
    }
}
