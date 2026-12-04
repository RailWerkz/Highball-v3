using System.Numerics;
using Brutal.ImGuiApi;
using Highball.World;

namespace Highball.App;

/// Riding in a locomotive's cab: the camera at its engineer's eye (body metres: X across it, Y up from the railhead, Z towards its
/// front), carried and turned with its body. The right button held, started over the view, looks round from there (turned and tilted
/// from straight ahead along it); the wheel, over the view, zooms. Both eased, as the other cameras are.
public sealed class CabCamera(Camera camera)
{
    /// Whether the right button's held to look round.
    public bool Looking { get; private set; }

    /// How far it's looking round from straight ahead (radians: + clockwise seen from above, + up), and its zoom: where the mouse has
    /// sent them, and where they've eased to.
    private float _turnTarget, _tiltTarget, _zoomTarget = 1f;
    private float _turn, _tilt;

    private const float MostZoom = 6f, WheelStep = 1.15f;

    /// How quickly the look and the zoom catch up (per second, exponential, as FlyCamera's).
    private const float LookSharpness = 14f, ZoomSharpness = 10f;

    /// The next Update looks straight ahead, unzoomed.
    public void Restart() => (_turn, _tilt, _turnTarget, _tiltTarget, _zoomTarget, camera.Zoom) = (0f, 0f, 0f, 0f, 1f, 1f);

    /// Once a frame: at a body's origin (world metres) turned as it is, from an eye on it (body metres), looking round as the mouse has it
    /// (over: the pointer's over the view, and not over the interface).
    public void Update(bool over, (double X, double Y, double Z) at, Quaternion turn, (double X, double Y, double Z) eye)
    {
        var io = ImGui.GetIO();
        Looking = ImGui.IsMouseDown(ImGuiMouseButton.Right) && (Looking || (over && ImGui.IsMouseClicked(ImGuiMouseButton.Right)));
        if (Looking)
        {
            var delta = MouseInput.Delta;
            _turnTarget += delta.X * 0.0025f / _zoomTarget;
            _tiltTarget = Math.Clamp(_tiltTarget - delta.Y * 0.0025f / _zoomTarget, -1.3f, 1.3f);
        }

        if (over && io.MouseWheel != 0f)
            _zoomTarget = Math.Clamp(_zoomTarget * MathF.Pow(WheelStep, io.MouseWheel), 1f, MostZoom);
        var look = 1f - MathF.Exp(-LookSharpness * io.DeltaTime);
        _turn += (_turnTarget - _turn) * look;
        _tilt += (_tiltTarget - _tilt) * look;
        camera.Zoom = _zoomTarget * MathF.Pow(camera.Zoom / _zoomTarget, MathF.Exp(-ZoomSharpness * io.DeltaTime));

        var r = Vector3.Transform(new Vector3((float)eye.X, (float)eye.Y, (float)eye.Z), turn);
        (camera.X, camera.Y, camera.Z) = (at.X + r.X, at.Y + r.Y, at.Z + r.Z);
        var front = Vector3.Transform(Vector3.UnitZ, turn);
        camera.Yaw = MathF.Atan2(front.X, -front.Z) + _turn;
        camera.Pitch = Math.Clamp(MathF.Asin(Math.Clamp(front.Y, -1f, 1f)) + _tilt, -1.5f, 1.5f);
    }
}
