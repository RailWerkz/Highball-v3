using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;

namespace Highball.Tests;

/// The plow's thrown snow over water: the deepest snow (1.5 m), a locomotive put in the middle of the longest stretch of track over water
/// (each track tile's Cover.bin, WorldCover's water class, sampled along every piece of track), driven off in notch 8, and the chase view
/// (2) watching it from behind, the side and in front as it goes.
public sealed class WaterSpray : ITest
{
    public string Name => "water-spray";
    public TimeSpan Longest => TimeSpan.FromMinutes(10);

    private const float DeepestSnow = 1.5f;

    /// The air for it (°C): just over freezing: the deepest snow can lie, and the water stays open (fixed weather ices it below 0).
    private const float Cold = 1f;
    private const byte WaterClass = 80;
    private const double Step_ = 4.0, Given = 240.0;

    public IEnumerable<Step> Run(Run run)
    {
        var scene = new LocoScene();
        foreach (var step in scene.Enter(run, () =>
                 {
                     (Settings.Current.SnowCover, Settings.Current.Temperature) = (DeepestSnow, Cold);
                     run.Note($"NOTE  Snow lying {DeepestSnow} m, {Settings.Current.Temperature} C, weather {Settings.Current.WeatherMode}, water quality {Settings.Current.WaterQuality}");
                 }, place: (railway, _) => OverWater(run, railway)))
            yield return step;
        if (!scene.Ready)
            yield break;
        var (screen, train) = (scene.Screen, scene.Train);

        var link = Peek.Field<GameLink>(screen, "_link");
        link.Send(new HandbrakesCommand(train.Id, HandbrakesCommand.AllCars, false));
        yield return Step.Until(() => train.Cars.All(c => !c.Handbrake), 10, "the handbrakes to release");
        var controls = Peek.Field<TrainControls>(screen, "_controls");
        (controls.Automatic, controls.Independent, controls.Reverser, controls.Notch) = (0.0, 0.0, 1, 8);
        yield return Step.For(1.0);

        Input.Press(ImGuiKey._2);
        yield return Step.For(1.0);
        var chase = Peek.Field<ChaseCamera>(screen, "_chase");
        var views = new (string Name, float Turn, float Tilt, float Distance)[]
        {
            ("behind", 0f, -0.25f, 30f), ("side", MathF.PI * 0.5f, -0.2f, 25f), ("front", MathF.PI, -0.18f, 30f), ("front-low", MathF.PI * 0.8f, -0.06f, 22f),
        };

        var started = DateTime.Now;
        var shot = 0;
        var next = 20.0;
        while ((DateTime.Now - started).TotalSeconds < Given && shot < views.Length * 2)
        {
            var since = (DateTime.Now - started).TotalSeconds;
            if (since >= next)
            {
                var v = views[shot % views.Length];
                Peek.Set(chase, "_turnTarget", v.Turn);
                Peek.Set(chase, "_tiltTarget", v.Tilt);
                Peek.Set(chase, "_distanceTarget", v.Distance);
                yield return Step.For(2.5);
                run.Note($"NOTE  {since:0} s: {Math.Abs(train.Speed) / 0.44704:0.0} mph, {(Water(scene, train) ? "over water" : "not over water")}, {Plowing(scene, train)}");
                run.Shot($"{shot + 4}-{v.Name}");
                shot++;
                next = (DateTime.Now - started).TotalSeconds + 8.0;
            }

            yield return Step.Next;
        }

        run.Pass($"{shot} pictures");
    }

    private static readonly Dictionary<Tile, byte[]?> Covers = [];

    /// Whether a place (route metres) is water in its tile's land cover.
    internal static bool IsWater(double x, double z)
    {
        var tile = Tiles.Under(x, z);
        if (!Covers.TryGetValue(tile, out var cover))
        {
            var path = Path.Combine(TileFiles.FolderOf(tile), "Cover.bin");
            cover = null;
            if (File.Exists(path))
            {
                using var r = Files.OpenDeflated(path, "HBC1"u8);
                var side = r.ReadInt32();
                cover = new byte[side * side];
                r.ReadExactly(cover);
            }

            Covers[tile] = cover;
        }

        if (cover is null)
            return false;
        var cells = TileFiles.CoverCells;
        var col = (int)Math.Floor((x - tile.I * Tiles.Size) / (Tiles.Size / cells));
        var southUp = (int)Math.Floor((-z - tile.J * Tiles.Size) / (Tiles.Size / cells));
        if (col < 0 || col >= cells || southUp < 0 || southUp >= cells)
            return false;
        return cover[southUp * cells + col] == WaterClass; // (stored rows south to north)
    }

    private static bool Water(LocoScene scene, Train train)
    {
        var (leg, along) = train.Path.At((double)typeof(Train).GetMethod("CentreAt", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(train, [0])!);
        var p = scene.Simulation.Railway.Place(leg, along).At;
        return IsWater(p.X, p.Z);
    }

    /// The middle of the longest run of track over water, from every piece of track in every tile with track.
    internal static (double X, double Y, double Z)? OverWater(Run run, Railway railway)
    {
        var files = Peek.Field<Dictionary<Tile, string>>(railway.Network, "_files");
        var seen = new HashSet<TrackSegment>();
        var best = (Length: 0.0, At: ((double X, double Y, double Z)?)null);
        foreach (var tile in files.Keys)
            foreach (var s in railway.Network.SegmentsNear(tile))
            {
                if (!seen.Add(s))
                    continue;
                var leg = new Leg(s, true);
                double runStart = -1;
                for (var d = 0.0; d <= s.Part.Length; d += Step_)
                {
                    var p = railway.Place(leg, d).At;
                    var wet = IsWater(p.X, p.Z);
                    if (wet && runStart < 0)
                        runStart = d;
                    if ((!wet || d + Step_ > s.Part.Length) && runStart >= 0)
                    {
                        var length = d - runStart;
                        if (length > best.Length)
                            best = (length, railway.Place(leg, (runStart + d) * 0.5).At);
                        runStart = -1;
                    }
                }
            }

        run.Note($"NOTE  {seen.Count} pieces of track; longest over water {best.Length:0} m{(best.At is { } a ? $" at route ({a.X:0}, {a.Z:0})" : "")}");
        return best.At;
    }

    private static string Plowing(LocoScene scene, Train train)
    {
        var ahead = train.Cars.Count > 0 ? train.Cars[0].SnowAhead : 0.0;
        if (scene.World.Renderer is not { } renderer)
            return $"snow ahead {ahead:0.00} m";
        var sprays = renderer.Vehicles.Sprays().ToList();
        var exhaust = Peek.Field<object>(renderer, "_exhaust");
        var puffs = Peek.Field<System.Collections.ICollection>(exhaust, "_puffs").Count;
        var chunks = Peek.Field<System.Collections.ICollection>(exhaust, "_chunks").Count;
        var spray = sprays.Count > 0 ? $"spray depth {sprays[0].Depth:0.00} m at {sprays[0].Speed:0.0} m/s" : "no spray";
        return $"snow ahead {ahead:0.00} m, {spray}, {puffs} puffs, {chunks} chunks";
    }
}
