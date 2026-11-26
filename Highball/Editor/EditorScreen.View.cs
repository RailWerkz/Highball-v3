using System.Globalization;
using System.Xml.Linq;
using Brutal.ImGuiApi;

namespace Highball.Editor;

/// Where the editor was looking, kept for next time in %LocalAppData%/Highball/Editor.xml: 2D or 3D, the map's middle and zoom, and the
/// 3D camera (where it is in the route's metres, which way it looks, its lens zoom and the speed set to fly at). Written every few
/// seconds while it changes, on switching between 2D and 3D, and on leaving the editor; read on coming in, the camera put back once the
/// ground's open.
public sealed partial class EditorScreen
{
    private static string ViewFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "Editor.xml");

    /// The camera to put back when the ground opens (east, height, north; yaw and pitch in degrees; lens zoom; speed), and whether to
    /// go into 3D on the first frame.
    private (double East, double Height, double North, float Yaw, float Pitch, float Zoom, float Speed)? _restoreCamera;
    private bool _restore3D;

    /// The camera last known, in the route's metres (kept while the ground's closed), what was last written, and when.
    private (double East, double Height, double North)? _cameraAt;
    private string _viewWritten = "";
    private double _viewCheckedAt;

    private void LoadView()
    {
        try
        {
            if (!File.Exists(ViewFile))
                return;
            var root = XDocument.Load(ViewFile).Root!;
            if (root.Element("Map") is { } map)
            {
                (_x, _y) = (MapX((double)map.Attribute("Lon")!), MapY((double)map.Attribute("Lat")!));
                _zoom = Math.Clamp((double)map.Attribute("Zoom")!, MinZoom, MapTiles.MaxZoom);
                _fitted = true;
            }

            if (root.Element("Camera") is { } camera)
            {
                var p = ((string)camera.Attribute("Position")!).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                _restoreCamera = (p[0], p[1], p[2], (float)camera.Attribute("Yaw")!, (float)camera.Attribute("Pitch")!,
                    (float)camera.Attribute("Zoom")!, (float)camera.Attribute("Speed")!);
                _cameraAt = (p[0], p[1], p[2]);
            }

            // (Left in 2D, it's the map that's kept: going into 3D puts the camera over it, looking the way it was looking.)
            _restore3D = (string?)root.Attribute("View") == "3D";
            if (!_restore3D && _restoreCamera is { } look)
            {
                (_camera.Yaw, _camera.Pitch) = (_yawTarget, _pitchTarget) = (look.Yaw * MathF.PI / 180f, Math.Clamp(look.Pitch * MathF.PI / 180f, -1.55f, 1.55f));
                _camera.Zoom = _zoomTarget = Math.Clamp(look.Zoom, 1f, MaxLensZoom);
                _flySpeed = Math.Clamp(look.Speed, MinFlySpeed, MaxFlySpeed);
                _restoreCamera = null;
            }
            _viewWritten = File.ReadAllText(ViewFile);
        }
        catch (Exception)
        {
            _restoreCamera = null;
            _restore3D = false;
        }
    }

    /// The camera put back where it was, if it's to be (true), else left to be placed over the map.
    private bool RestoreCamera(World.TerrainSource source)
    {
        if (_restoreCamera is not { } r)
            return false;
        _restoreCamera = null;
        var (x, z) = FromRoute(source, (r.East, -r.North));
        (_camera.X, _camera.Z) = (x, z);
        // (Only above ground that's in: what's known of a tile still being read is just its middle height.)
        _camera.Y = source.TryHeightAt(x, z, out var ground) ? Math.Max(r.Height, ground + GroundClearance) : r.Height;
        (_camera.Yaw, _camera.Pitch) = (_yawTarget, _pitchTarget) = (r.Yaw * MathF.PI / 180f, Math.Clamp(r.Pitch * MathF.PI / 180f, -1.55f, 1.55f));
        _camera.Zoom = _zoomTarget = Math.Clamp(r.Zoom, 1f, MaxLensZoom);
        _flySpeed = Math.Clamp(r.Speed, MinFlySpeed, MaxFlySpeed);
        _velocity = default;
        return true;
    }

    /// Once a frame: into 3D on the first, if that's where it was left; and every few seconds, the view written if it's changed.
    private void KeepView()
    {
        if (_restore3D)
        {
            _restore3D = false;
            SetWorld3D(true);
        }

        var now = ImGui.GetTime();
        if (now - _viewCheckedAt < 3.0)
            return;
        _viewCheckedAt = now;
        SaveView();
    }

    /// The view written (in the background, unless it's to be waited for), if it's not what was written last.
    private void SaveView(bool wait = false)
    {
        if (_terrain is { } terrain && _restoreCamera is null)
        {
            var (east, south) = ToRoute(terrain.Source, _camera.X, _camera.Z);
            _cameraAt = (east, _camera.Y, -south);
        }

        // (In 3D the map's middle is where the camera is, as switching to 2D would make it.)
        var (lat, lon) = (Lat(_y), Lon(_x));
        if (_world3D && _terrain is { } t)
            (lat, lon) = ToLatLon(t.Source, _camera.X, _camera.Z);

        var c = CultureInfo.InvariantCulture;
        var root = new XElement("Editor", new XAttribute("View", _world3D || _restore3D ? "3D" : "2D"),
            new XElement("Map", new XAttribute("Lat", lat.ToString("0.0000000", c)), new XAttribute("Lon", lon.ToString("0.0000000", c)),
                new XAttribute("Zoom", _zoom.ToString("0.000", c))));
        if (_restoreCamera is { } r)
            root.Add(CameraElement(c, (r.East, r.Height, r.North), r.Yaw, r.Pitch, r.Zoom, r.Speed));
        else if (_cameraAt is { } at)
            root.Add(CameraElement(c, at, _yawTarget * 180f / MathF.PI, _pitchTarget * 180f / MathF.PI, _zoomTarget, _flySpeed));
        var text = new XDocument(new XDeclaration("1.0", "utf-8", null), root).Declaration + "\r\n" + root;
        if (text == _viewWritten)
            return;
        _viewWritten = text;
        var file = ViewFile;
        var writing = Task.Run(() =>
        {
            try
            {
                RailWerkz.Core.IO.Files.ReplaceText(file, text);
            }
            catch (IOException)
            {
            }
        });
        if (wait)
            writing.Wait();
    }

    private static XElement CameraElement(CultureInfo c, (double East, double Height, double North) at, float yaw, float pitch, float zoom, float speed) =>
        new("Camera", new XAttribute("Position", string.Create(c, $"{at.East:0.000} {at.Height:0.000} {at.North:0.000}")),
            new XAttribute("Yaw", yaw.ToString("0.000", c)), new XAttribute("Pitch", pitch.ToString("0.000", c)),
            new XAttribute("Zoom", zoom.ToString("0.000", c)), new XAttribute("Speed", speed.ToString("0.0", c)));
}
