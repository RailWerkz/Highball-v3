using Highball.Screens;
using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// What the PTC's map reads along the track, on track built in memory (the game not started): its grade crossings and station signs;
/// and the railroads' clocks.
public static class PtcMap
{
    public const string Name = "ptc-map";

    public static int Check()
    {
        var run = new Run(Name);
        var folder = Path.Combine(Path.GetTempPath(), "highball-ptc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { Play(run, folder); }
        catch (Exception e) { run.Fail($"Threw: {e}"); }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Play(Run run, string folder)
    {
        var track = new TrackNetwork(folder, Regions.Load(folder));
        track.Begin();
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 0.0), (6000.0, 0.0)), TrackPart.Straight((6000.0, 0.0), (16000.0, 0.0))], null, null, "Main");
        track.LayChain((_, _) => 100.0, [TrackPart.Straight((0.0, 6.0), (16000.0, 6.0))], null, null, "Siding");
        RouteObject Crossing(double x) => new()
            { Kind = ObjectKind.Crossing, Model = "crossing", X = x, Y = 100.0, Z = 0.0, Heading = 0.0, Approach = 10.0, Surface = "Concrete", Tile = Tiles.Under((x, 0.0)) };
        RouteObject Station(double x, string text) => new()
            { Kind = ObjectKind.Sign, Model = SignMeshes.StationSign, X = x, Y = 100.0, Z = -4.0, Offset = 4.0, Text = text, Tile = Tiles.Under((x, -4.0)) };
        foreach (var o in (RouteObject[])[Crossing(2000.0), Crossing(7000.0), Crossing(6000.0), Station(8000.0, "Baker"), Station(1500.0, "New\nBoston")])
            track.PlaceObject(o);
        track.End();
        RouteObject Mile(double x, string text) => new()
            { Kind = ObjectKind.Sign, Model = SignMeshes.Milepost, X = x, Y = 100.0, Z = -4.0, Offset = 4.0, Text = text, Tile = Tiles.Under((x, -4.0)) };
        // (Another line's from 6000 on.)
        foreach (var s in track.Segments.Values)
            s.Name = s.Part.At(0.5).X < 6000.0 ? "Saginaw" : "Plymouth";
        foreach (var o in (RouteObject[])[Mile(400.0, "CC\n84"), Mile(400.0 + 1609.344, "CC\n83"), Mile(400.0 + 2 * 1609.344, "CC\n82"),
                     Mile(6500.0, "CH\n26"), Mile(6500.0 + 1609.344, "CH\n27"), Mile(6500.0 + 2 * 1609.344, "CH\n28")])
        {
            track.Begin();
            track.PlaceObject(o);
            track.End();
        }

        var sim = new Simulation(track);
        var first = track.Segments.Values.First(s => s.TrackType == "Main" && s.Part.At(0.5).X < 6000.0);
        sim.Apply(new PlaceCommand([new CarSpec("es44ah", 0, false, 0.0, "", "")], first.Id, true, 3000.0), 0);
        for (var t = 0.0; t < 0.3; t += 0.05)
            sim.Advance(0.05);
        if (!run.Check(sim.Trains.Count == 1, "An engine placed"))
            return;
        var look = Ptc.Read(sim.Railway, sim.Trains[0], 0);
        string Is() => $"crossings {string.Join(" ", look.Crossings.Order().Select(c => $"{c:0}"))}; places {string.Join(", ", look.Places.OrderBy(p => p.Distance).Select(p => $"{p.Name} {p.Distance:0}"))}";
        run.Note("NOTE  " + Is());
        // (The cab's about 3000 along: its own place the same for all.)
        var cab = 2000.0 - look.Crossings.Min();
        run.Check(look.Crossings.Count == 3 && look.Crossings.Order().Zip([2000.0, 6000.0, 7000.0]).All(p => Math.Abs(p.First + cab - p.Second) < 3.0), "Each crossing once, at its place");
        var really = sim.Railway.Place(look.Ahead[0].Leg, look.Ahead[0].From).At.X;
        run.Check(Math.Abs(cab - really) < 3.0, $"The cab at {cab:0}, as it is ({really:0})");
        run.Check(look.Places.Count == 2 && look.Places.Any(p => p.Name == "BAKER" && Math.Abs(p.Distance + cab - 8000.0) < 3.0)
            && look.Places.Any(p => p.Name == "NEW BOSTON" && Math.Abs(p.Distance + cab - 1500.0) < 3.0), "The stations at their places");
        var miles = look.WholeMiles(-cab, 12000.0 - cab).OrderBy(m => m.Distance).Select(m => $"{m.Number}@{m.Distance + cab:0}").ToList();
        run.Note("NOTE  Miles: " + string.Join(" ", miles));
        run.Check(miles.Select(m => m.Split('@')[0]).SequenceEqual(["84", "83", "82", "81", "26", "27", "28", "29"]), $"{miles.Count} whole miles, each line's its own");
        run.Check(look.MilepostAt(look.Front) is > 82.9 and < 83.1, $"The train at {look.MilepostAt(look.Front):0.00}");
        run.Check(look.MilepostAt(6000.0 - cab - 10.0) is > 80.0 and < 82.0 && look.MilepostAt(6000.0 - cab + 10.0) is > 25.0 and < 26.0,
            $"Turned from one line's to the other's where they meet: {look.MilepostAt(6000.0 - cab - 10.0):0.0}, {look.MilepostAt(6000.0 - cab + 10.0):0.0}");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var k = 0; k < 100; k++)
            Ptc.Read(sim.Railway, sim.Trains[0], 0);
        run.Note($"NOTE  A read takes {watch.Elapsed.TotalMilliseconds / 100.0:0.000} ms");

        foreach (var (place, lat, lon, letter) in new[] { ("Detroit", 42.33, -83.05, 'E'), ("Chicago", 41.88, -87.63, 'C'), ("Atlanta", 33.75, -84.39, 'E'),
                     ("Nashville", 36.16, -86.78, 'C'), ("Louisville", 38.25, -85.76, 'E'), ("Indianapolis", 39.77, -86.16, 'E'), ("Denver", 39.74, -104.99, 'M'), ("Los Angeles", 34.05, -118.24, 'P') })
            run.Check(LocalTime.RailroadClock(lat, lon).Letter == letter, $"{place} on {letter}T");
        var eastern = LocalTime.RailroadClock(42.33, -83.05).Zone;
        var central = LocalTime.RailroadClock(41.88, -87.63).Zone;
        var noon = new SkyMoment(2026, 7, 1, 12.5f, eastern.Id);
        SkyClock.Take(noon);
        run.Check(LocalTime.At(noon, eastern).ToString("HH:mm:ss") == "12:30:00" && LocalTime.At(noon, central).ToString("HH:mm:ss") == "11:30:00", "12:30 Eastern is 11:30 Central");
        SkyClock.Release();
    }
}
