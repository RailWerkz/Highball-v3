using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.Core.Utils;
using RailWerkz.UI;

namespace Highball.Editor;

/// The route editor's camera, in world metres (x east, y up, z south: north is -z), kept in doubles so nothing shakes
/// however far out the route runs; the world is drawn relative to it.
///   3D: hold the right button to look (eased, the cursor held); WASD moves, Q/E down and up, Shift four times as fast,
///       the wheel sets the speed, Alt+wheel zooms the lens.
///   2D: straight down, north up; drag with the right or middle button (the cursor held) or WASD to pan, the wheel zooms
///       about the pointer.
public sealed class EditorCamera
{
    public enum Mode { ThreeD, TwoD }

    public Mode View = Mode.ThreeD;
    public double X, Y = 150.0, Z;

    /// Radians: yaw 0 looks north, increasing clockwise seen from above; pitch up is positive.
    public float Yaw;
    public float Pitch = -0.35f;

    /// 3D: metres a second. 2D: how high above the ground the camera hangs (what the wheel zooms).
    public float Speed = 60f;
    public float Height2D = 1500f;

    public const float Near = 0.25f;

    /// How much the lens is zoomed in (Alt+wheel in 3D): 1 is the setting's field of view.
    public float Zoom = 1f;
    public const float MaxZoom = 10f;

    public float FieldOfView => 2f * MathF.Atan(MathF.Tan(Settings.Current.FieldOfView * MathF.PI / 360f) / Zoom);

    /// Looking round (3D) or dragging the map (2D): the window holds the cursor, so it has no edge to stop at.
    public bool Grabbing { get; private set; }

    /// How quickly the view catches up with the mouse while looking, per second: the mouse moves a target and the view
    /// eases toward it (frame-rate independent). How quickly the lens zoom catches up with the wheel, eased in log space
    /// so every notch feels the same.
    private const float LookSharpness = 30f;
    private const float ZoomSharpness = 14f;

    // Where looking and the lens are headed, and what was last put on the camera, so a jump from elsewhere (a place
    // picked, 2D and back) becomes the new target instead of being fought.
    private bool _haveAim;
    private float _yawTarget, _pitchTarget, _zoomTarget = 1f;
    private float _yawShown, _pitchShown, _zoomShown = 1f;

    public float3 Forward
    {
        get
        {
            if (View == Mode.TwoD)
                return new float3(0f, -1f, 0f);
            var (sy, cy) = MathF.SinCos(Yaw);
            var (sp, cp) = MathF.SinCos(Pitch);
            return new float3(sy * cp, sp, -cy * cp);
        }
    }

    public float3 Right
    {
        get
        {
            var (sy, cy) = MathF.SinCos(View == Mode.TwoD ? 0f : Yaw);
            return new float3(cy, 0f, sy);
        }
    }

    /// Screen up: in 2D, north.
    private float3 UpHint => View == Mode.TwoD ? new float3(0f, 0f, -1f) : new float3(0f, 1f, 0f);

    public float4x4 ViewProjection(float aspect) =>
        MathEx.LookTo(default, Forward, UpHint) * MathEx.Perspective(FieldOfView, aspect, Near);

    /// The direction through a point on the screen (pixels), from the camera.
    public float3 RayThrough(float2 pixel, float2 size)
    {
        var aspect = size.X / MathF.Max(size.Y, 1f);
        var t = MathF.Tan(FieldOfView * 0.5f);
        var nx = (pixel.X / size.X * 2f - 1f) * t * aspect;
        var ny = (1f - pixel.Y / size.Y * 2f) * t;
        var forward = Forward;
        var right = View == Mode.TwoD ? new float3(1f, 0f, 0f) : Right;
        var up = MathEx.Cross(right, forward);
        return MathEx.Normalize(forward + right * nx + up * ny);
    }

    /// Moves it by this frame's input. ground: the ground's height under a point (x, z), to keep it above. mouse: the pointer
    /// in viewport pixels. Starting a drag is up to where the pointer is (pointerFree); once started it's held until the button's
    /// let go, wherever the cursor would have gone.
    public void Update(float dt, float2 screen, bool pointerFree, bool keysFree, Func<double, double, float> ground, float2 mouse)
    {
        var io = ImGui.GetIO();
        var fast = keysFree && ImGui.IsKeyDown(ImGuiKey.LeftShift) ? 4f : 1f;
        // (Not with Ctrl down: Ctrl+S, Ctrl+Z and the like are commands, not moves.)
        float Axis(ImGuiKey plus, ImGuiKey minus) => !keysFree || ImGui.GetIO().KeyCtrl ? 0f : (ImGui.IsKeyDown(plus) ? 1f : 0f) - (ImGui.IsKeyDown(minus) ? 1f : 0f);
        var delta = Highball.App.MouseInput.Delta;

        if (View == Mode.ThreeD)
        {
            if (!_haveAim || Yaw != _yawShown || Pitch != _pitchShown || Zoom != _zoomShown)
                (_yawTarget, _pitchTarget, _zoomTarget, _haveAim) = (Yaw, Pitch, Zoom, true);

            var right = ImGui.IsMouseDown(ImGuiMouseButton.Right);
            Grabbing = right && (Grabbing || (pointerFree && ImGui.IsMouseClicked(ImGuiMouseButton.Right)));
            if (Grabbing)
            {
                // Slower zoomed in, so things cross the screen at the same rate.
                var look = 0.0025f * Settings.Current.Sensitivity / _zoomTarget;
                _yawTarget += delta.X * look;
                _pitchTarget = Math.Clamp(_pitchTarget - delta.Y * look * (Settings.Current.InvertY ? -1f : 1f), -1.55f, 1.55f);
            }

            if (pointerFree && io.MouseWheel != 0f)
            {
                if (io.KeyAlt)
                    _zoomTarget = Math.Clamp(_zoomTarget * MathF.Pow(1.25f, io.MouseWheel), 1f, MaxZoom);
                else
                    Speed = Math.Clamp(Speed * MathF.Pow(1.25f, io.MouseWheel), 2f, 4000f);
            }

            // The fraction of the gap left after dt is exp(-sharpness * dt).
            var left = MathF.Exp(-LookSharpness * dt);
            Yaw = Settle(_yawTarget + (Yaw - _yawTarget) * left, _yawTarget, 1e-5f);
            Pitch = Settle(_pitchTarget + (Pitch - _pitchTarget) * left, _pitchTarget, 1e-5f);
            Zoom = Settle(_zoomTarget * MathF.Pow(Zoom / _zoomTarget, MathF.Exp(-ZoomSharpness * dt)), _zoomTarget, 1e-4f);
            (_yawShown, _pitchShown, _zoomShown) = (Yaw, Pitch, Zoom);

            var move = Forward * Axis(ImGuiKey.W, ImGuiKey.S) + Right * Axis(ImGuiKey.D, ImGuiKey.A) + new float3(0f, Axis(ImGuiKey.E, ImGuiKey.Q), 0f);
            var length = MathF.Sqrt(move.X * move.X + move.Y * move.Y + move.Z * move.Z);
            if (length > 0f)
            {
                var step = Speed * fast * dt / length;
                X += move.X * step;
                Y += move.Y * step;
                Z += move.Z * step;
            }
        }
        else
        {
            Zoom = 1f;
            var metresPerPixel = 2f * Height2D * MathF.Tan(FieldOfView * 0.5f) / MathF.Max(screen.Y, 1f);
            var drag = ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle);
            Grabbing = drag && (Grabbing || (pointerFree && (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Middle))));
            if (Grabbing)
            {
                X -= delta.X * metresPerPixel;
                Z -= delta.Y * metresPerPixel;
            }

            var pan = Height2D * fast * dt;
            X += Axis(ImGuiKey.D, ImGuiKey.A) * pan;
            Z -= Axis(ImGuiKey.W, ImGuiKey.S) * pan;

            if (pointerFree && !Grabbing && io.MouseWheel != 0f)
            {
                // About the pointer: what's under it stays under it.
                Height2D = Math.Clamp(Height2D * MathF.Pow(0.8f, io.MouseWheel), 30f, 60000f);
                var shrink = metresPerPixel - 2f * Height2D * MathF.Tan(FieldOfView * 0.5f) / MathF.Max(screen.Y, 1f);
                X += (mouse.X - screen.X * 0.5f) * shrink;
                Z += (mouse.Y - screen.Y * 0.5f) * shrink;
            }

            Y = ground(X, Z) + Height2D;
        }

        // Never into the ground.
        var floor = ground(X, Z) + 2.0;
        if (Y < floor)
            Y = floor;
    }

    private static float Settle(float value, float target, float epsilon) => MathF.Abs(value - target) < epsilon ? target : value;

    /// Switches between 3D and 2D over the same place.
    public void Toggle(Func<double, double, float> ground)
    {
        if (View == Mode.ThreeD)
        {
            View = Mode.TwoD;
            Height2D = Math.Clamp((float)(Y - ground(X, Z)) * 2f, 100f, 20000f);
        }
        else
        {
            View = Mode.ThreeD;
            Y = ground(X, Z) + Math.Min(Height2D * 0.4f, 600f);
            Pitch = -0.6f;
        }
    }
}
