using Brutal.ImGuiApi;
using Highball.Input;
using Highball.World;

namespace Highball.App;

/// Flying a camera round the world, the editor's and the game's alike: the right button held (started over the view) looks round, the
/// view easing after the mouse; W, A, S and D move, Q and E sink and climb, Shift goes four times as fast, the camera gathering speed
/// and gliding to a stop; the wheel (over the view) sets the speed, and with Alt held zooms the lens, 1 to MaxLensZoom times, easing
/// after it. It's kept a foot above the ground (KeepAboveGround).
public sealed class FlyCamera(Camera camera)
{
    public Camera Camera { get; } = camera;

    /// Whether the right button's held to look round (it started over the view).
    public bool Looking { get; private set; }

    /// How fast it flies (metres a second).
    public float Speed { get; private set; } = 60f;

    /// Whether it's kept above the ground as it flies.
    public bool KeepAboveGround = true;

    /// Where looking's headed (the mouse moves these; the view eases after them), and how far the lens is zoomed in, where Alt and the
    /// wheel have sent it (the lens eases after it, in steps that feel the same at any zoom).
    public float YawTarget { get; private set; }
    public float PitchTarget { get; private set; } = camera.Pitch;
    public float ZoomTarget { get; private set; } = 1f;

    /// How fast it's moving (it eases towards what the keys ask, so it gathers speed and glides to a stop).
    private double3 _velocity;

    public const float MaxLensZoom = 10f, MinSpeed = 2f, MaxSpeed = 2000f;
    private const float ZoomSharpness = 14f, WheelStep = 1.25f;

    /// How quickly the view catches up with looking, and the camera's speed with the keys, per second (exponential, frame-rate
    /// independent: the share of the gap left after dt is exp(-sharpness * dt)). Looking at 30 closes 63% of the gap in 33 ms;
    /// moving at 8 takes about a third of a second to get going; with the keys let go, 25 stops it in about a tenth.
    private const float LookSharpness = 30f, MoveSharpness = 8f, StopSharpness = 25f;

    /// How far above the ground it's kept (a foot).
    public const double GroundClearance = RailWerkz.Core.Settings.Units.MetresPerFoot;

    /// Looking a way at once (yaw and pitch in radians), the lens zoomed so far and flying so fast, as kept from before.
    public void Look(float yaw, float pitch, float zoom, float speed)
    {
        (Camera.Yaw, Camera.Pitch) = (YawTarget, PitchTarget) = (yaw, Math.Clamp(pitch, -1.55f, 1.55f));
        Camera.Zoom = ZoomTarget = Math.Clamp(zoom, 1f, MaxLensZoom);
        Speed = Math.Clamp(speed, MinSpeed, MaxSpeed);
        Stop();
    }

    /// Flying so fast from now on (the editor's Fly speed).
    public void SetSpeed(float speed) => Speed = Math.Clamp(speed, MinSpeed, MaxSpeed);

    /// Stopped where it is.
    public void Stop() => _velocity = default;

    /// Looking round let go of (the view changed under it).
    public void LetGo() => Looking = false;

    /// Once a frame: flown as the mouse and keys have it (over: the pointer's over the view, and not over the interface).
    public void Update(bool over, TerrainSource source)
    {
        var io = ImGui.GetIO();
        var dt = io.DeltaTime;
        Looking = ImGui.IsMouseDown(ImGuiMouseButton.Right) && (Looking || (over && ImGui.IsMouseClicked(ImGuiMouseButton.Right)));
        if (Looking)
        {
            var delta = MouseInput.Delta;
            // (Slower zoomed in, so things move across the screen at the same rate.)
            var sensitivity = 0.0025f / ZoomTarget;
            YawTarget += delta.X * sensitivity;
            PitchTarget = Math.Clamp(PitchTarget - delta.Y * sensitivity, -1.55f, 1.55f);
        }

        var lookLeft = MathF.Exp(-LookSharpness * dt);
        Camera.Yaw = Settle(YawTarget + (Camera.Yaw - YawTarget) * lookLeft, YawTarget, 1e-5f);
        Camera.Pitch = Settle(PitchTarget + (Camera.Pitch - PitchTarget) * lookLeft, PitchTarget, 1e-5f);

        if (over && io.MouseWheel != 0f)
        {
            if (ImGui.IsKeyDown(ImGuiKey.LeftAlt) || ImGui.IsKeyDown(ImGuiKey.RightAlt))
                ZoomTarget = Math.Clamp(ZoomTarget * MathF.Pow(WheelStep, io.MouseWheel), 1f, MaxLensZoom);
            else
                Speed = Math.Clamp(Speed * MathF.Pow(WheelStep, io.MouseWheel), MinSpeed, MaxSpeed);
        }

        Camera.Zoom = Settle(ZoomTarget * MathF.Pow(Camera.Zoom / ZoomTarget, MathF.Exp(-ZoomSharpness * dt)), ZoomTarget, 1e-4f);

        // What the keys ask for: a direction at the speed, or (none held) standing still.
        var wanted = default(double3);
        if (!RailWerkz.UI.Keyboard.KeysBlocked)
        {
            var (forward, right) = (Camera.Forward, Camera.Right);
            var move = default(float3);
            if (Bindings.Down("Camera.Forward")) move += forward;
            if (Bindings.Down("Camera.Back")) move -= forward;
            if (Bindings.Down("Camera.Right")) move += right;
            if (Bindings.Down("Camera.Left")) move -= right;
            if (Bindings.Down("Camera.Up")) move.Y += 1f;
            if (Bindings.Down("Camera.Down")) move.Y -= 1f;
            var length = MathF.Sqrt(move.X * move.X + move.Y * move.Y + move.Z * move.Z);
            if (length > 0f)
            {
                var speed = Speed * (Bindings.Down("Camera.Faster") ? 4.0 : 1.0) / length;
                wanted = new double3(move.X * speed, move.Y * speed, move.Z * speed);
            }
        }

        var moveLeft = Math.Exp(-(wanted == default ? StopSharpness : MoveSharpness) * dt);
        _velocity = wanted + (_velocity - wanted) * moveLeft;
        if (wanted == default && _velocity.X * _velocity.X + _velocity.Y * _velocity.Y + _velocity.Z * _velocity.Z < 1e-4)
            _velocity = default;
        Camera.X += _velocity.X * dt;
        Camera.Y += _velocity.Y * dt;
        Camera.Z += _velocity.Z * dt;

        // (Inside a tunnel, kept over its floor and under its roof rather than over the ground over it.)
        if (KeepAboveGround && source.InTunnel(Camera.X, Camera.Y, Camera.Z, out var level, out var clear))
            Camera.Y = Math.Clamp(Camera.Y, level + GroundClearance, level + Math.Max(clear - GroundClearance, GroundClearance));
        else if (KeepAboveGround && source.TryHeightAt(Camera.X, Camera.Z, out var under))
            Camera.Y = Math.Max(Camera.Y, under + GroundClearance);
    }

    private static float Settle(float value, float target, float epsilon) => MathF.Abs(value - target) < epsilon ? target : value;
}
