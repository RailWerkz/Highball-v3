using Highball.World;
using RailWerkz.Core.Audio;

namespace Highball.App;

/// Coming into the world once it's loaded: the camera starts high over where it's to be, looking straight down, and eases straight down
/// to a lower place, then to where it's to be; there it looks up (quicker: LookUp of the time), to look as it's to look. Each leg eased
/// in and out into the next. It takes Duration, the loading screen's
/// music let play on and faded out to end as it arrives. Kept clear of the ground on the way.
public sealed class ArrivalCamera(Camera camera)
{
    /// How long it takes (seconds).
    public const double Duration = 9.0;

    /// Each place on the way, from where it's to end: how far back from it along the way it'll look (metres), how far over it, how far
    /// it's turned from the way it'll look (radians), and how far it looks down (radians); after the last, it looks up as it's to end.
    private static readonly (double Back, double Up, float Turn, float Pitch)[] Stops =
        [(0.0, 1400.0, 0f, -1.5f), (0.0, 300.0, 0f, -1.5f), (0.0, 0.0, 0f, -1.5f)];

    /// The share of Duration the last leg (looking up) takes; the legs down share the rest.
    private const double LookUp = 0.15;

    private (double X, double Y, double Z, float Yaw, float Pitch) _end;
    private double _at = -1.0;
    private bool _musicStopped;

    /// Whether it's on its way.
    public bool Arriving => _at >= 0.0;

    /// Starts from high over where the camera is now (and looks), to end there.
    public void Start()
    {
        _end = (camera.X, camera.Y, camera.Z, camera.Yaw, camera.Pitch);
        (_at, _musicStopped) = (0.0, false);
    }

    /// Once a frame while it's arriving: the camera put where it's got to; true once it's there (the camera where it started from).
    public bool Update(double dt, TerrainSource source)
    {
        _at += dt;
        if (!_musicStopped && _at >= Duration - Music.For(MusicTrack.Loading).FadeOut)
        {
            AudioEngine.PlayMusic(MusicTrack.None);
            _musicStopped = true;
        }

        if (_at >= Duration)
        {
            (camera.X, camera.Y, camera.Z, camera.Yaw, camera.Pitch) = _end;
            _at = -1.0;
            if (!_musicStopped)
                AudioEngine.PlayMusic(MusicTrack.None);
            return true;
        }

        // (Which leg it's on, and how far along it, eased in and out.)
        var legs = Stops.Length;
        var down = Duration * (1.0 - LookUp);
        var along = _at < down ? _at / down * (legs - 1) : legs - 1 + (_at - down) / (Duration - down);
        var leg = Math.Min((int)along, legs - 1);
        var t = Math.Min(along - leg, 1.0);
        t = t * t * (3.0 - 2.0 * t);
        var (fx, fy, fz, fyaw, fpitch) = Place(leg);
        var (tx, ty, tz, tyaw, tpitch) = leg + 1 < legs ? Place(leg + 1) : _end;
        var (x, z) = (fx + (tx - fx) * t, fz + (tz - fz) * t);
        var y = fy + (ty - fy) * t;
        if (source.TryHeightAt(x, z, out var ground))
            y = Math.Max(y, ground + FlyCamera.GroundClearance);
        (camera.X, camera.Y, camera.Z) = (x, y, z);
        camera.Yaw = fyaw + MathF.IEEERemainder(tyaw - fyaw, MathF.Tau) * (float)t;
        camera.Pitch = fpitch + (tpitch - fpitch) * (float)t;
        return false;
    }

    /// A place on the way: back from where it ends along the way it'll look, turned, over it.
    private (double X, double Y, double Z, float Yaw, float Pitch) Place(int k)
    {
        var (back, up, turn, pitch) = Stops[k];
        var yaw = _end.Yaw + turn;
        var (sy, cy) = MathF.SinCos(yaw);
        // (Back from where it ends along the way it'll look from there: forward is (sin yaw, -cos yaw) across the ground.)
        return (_end.X - sy * back, _end.Y + up, _end.Z + cy * back, yaw, pitch);
    }
}
