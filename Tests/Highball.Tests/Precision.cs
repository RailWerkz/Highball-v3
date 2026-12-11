using Highball.Sim;
using Highball.World;

namespace Highball.Tests;

/// Where the shaders put things near the camera, worked out in single precision as they do, every few kilometres from California to
/// Plymouth and either side of every wrap: how far from where it truly is a plant stands, whether it shakes as the camera moves by it,
/// how far off a place on the ground's read, and whether the ground's tiles are the right ones. And the Extra Board's file. The game
/// isn't started.
public static class Precision
{
    public const string Name = "precision";

    private const float Period = (float)Camera.WrapPeriod;

    public static int Check()
    {
        var run = new Run(Name);
        var random = new Random(1);
        var (stands, shakes, ground, old) = (0.0, 0.0, 0.0, 0.0);
        var (tiles, plants) = (0, 0);
        // (The way there and back, so a wrap's crossed both ways; the origin's California's: Plymouth's 2,970 km east, 710 km north.)
        var legs = Enumerable.Range(0, 3200).Select(k => k / 3199.0);
        var camera = new Camera { Y = 250.0 };
        foreach (var t in legs.Concat(legs.Reverse()))
        {
            var (x, z) = (2_970_000.0 * t + random.NextDouble() * 900.0, -710_000.0 * t - random.NextDouble() * 900.0);
            for (var n = 0; n < 8; n++)
            {
                var (px, pz) = (x + (random.NextDouble() - 0.5) * 2000.0, z + (random.NextDouble() - 0.5) * 2000.0);
                if (n == 7)
                    (px, pz) = (x + (random.NextDouble() - 0.5) * 80000.0, z + (random.NextDouble() - 0.5) * 80000.0);
                var (kx, kz) = ((float)Camera.Wrap(px), (float)Camera.Wrap(pz));
                double? first = null;
                // (The camera going by it, a few millimetres a frame: where it's seen, less how the camera's moved, stays still.)
                for (var step = 0; step < 12; step++)
                {
                    (camera.X, camera.Z) = (x + step * 0.0037, z - step * 0.0029);
                    var (wx, wz) = camera.Wrapped;
                    var off = Seen(kx, wx) - (px - camera.X);
                    var offZ = Seen(kz, wz) - (pz - camera.Z);
                    if (n < 7)
                    {
                        stands = Math.Max(stands, Math.Max(Math.Abs(off), Math.Abs(offZ)));
                        first ??= off;
                        shakes = Math.Max(shakes, Math.Abs(off - first.Value));
                    }
                    else if (Math.Max(Math.Abs(off), Math.Abs(offZ)) > 0.1)
                        plants++;
                    ground = Math.Max(ground, Math.Abs((double)((float)wx + (float)(px - camera.X)) - (wx + px - camera.X)) * (n < 7 ? 1 : 0));
                    old = Math.Max(old, Math.Abs((double)((float)camera.X + (float)(px - camera.X)) - px) * (n < 7 ? 1 : 0));

                    // (The tile a place on the ground's in, as cover.glsl finds it.)
                    var (tx, tz) = ((int)MathF.Floor(((float)wx + (float)(px - camera.X)) / 2048f), (int)MathF.Floor(((float)wz + (float)(pz - camera.Z)) / 2048f));
                    var (ix, iz) = (px - Math.Floor(px / 2048.0) * 2048.0, pz - Math.Floor(pz / 2048.0) * 2048.0);
                    if (ix is > 1 and < 2047 && iz is > 1 and < 2047 && new Tile(tx + camera.WrapTiles.I, -tz - 1 + camera.WrapTiles.J) != Tiles.Under(px, pz))
                        tiles++;
                }
            }
        }

        run.Note($"a plant off by up to {stands * 1000:0.00} mm, moving by up to {shakes * 1000:0.000} mm as the camera goes by; the ground's read up to {ground * 1000:0.00} mm off (it was {old * 1000:0} mm)");
        run.Check(stands < 0.01, "plants stand within a centimetre");
        run.Check(shakes < 0.0005, "plants hold still within half a millimetre");
        run.Check(ground < 0.015, "the ground's read within a centimetre and a half");
        run.Check(tiles == 0, $"the ground's tiles are the right ones ({tiles} wrong)");
        run.Check(plants == 0, $"far plants stand in the right period ({plants} wrong)");

        var camera2 = new Camera();
        (camera2.X, _) = (70_000.0, camera2.Wrapped);
        _ = camera2.Wrapped;
        camera2.X = 66_000.0;
        var held = camera2.WrapTiles;
        camera2.X = 65_000.0;
        run.Check(held == camera2.WrapTiles, "to and fro over the middle between two periods keeps the one it's in");

        Board(run);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    /// plant_place.glsl and standingAt, along one way.
    private static double Seen(float place, double wrapped)
    {
        var high = (float)wrapped;
        var low = (float)(wrapped - high);
        var shifted = place - Period * MathF.Floor((place - high) / Period + 0.5f);
        var near = shifted - high;
        return near - low;
    }

    private static void Board(Run run)
    {
        var route = $"test-{Guid.NewGuid():N}";
        var file = Path.Combine(RailWerkz.Core.IO.ContentPath.UserData, "ExtraBoard", route + ".xml");
        try
        {
            var board = new ExtraBoard(route);
            run.Check(board is { Last: null, Places.Count: 0 }, "Extra Board: none yet");
            board.Add(new ExtraBoardPlace("Plymouth <MI> & \"yard\"", 1088123.4567, 250.125, 442000.5, 91.25f, -12.5f));
            board.Add(new ExtraBoardPlace("Cajon", -1934567.25, 1100, -275000, 10f, 0f));
            board.Last = new ExtraBoardPlace("", 1, 2, 3, 4f, 5f);
            run.Check(board.Save() is null, "Extra Board: saved");
            var read = new ExtraBoard(route);
            run.Check(read.Places.Select(p => p.Name).SequenceEqual(["Cajon", "Plymouth <MI> & \"yard\""]) && read.Last == board.Last, "Extra Board: read back");
            run.Check(read.Find("plymouth <mi> & \"yard\"") is { } p && Math.Abs(p.East - 1088123.457) < 1e-6 && p.Yaw == 91.25f, "Extra Board: a place where it was");
            read.Rename(read.Find("Cajon")!, "Summit");
            read.Remove(read.Find("Plymouth <MI> & \"yard\"")!);
            run.Check(new ExtraBoard(route).Places.Select(x => x.Name).SequenceEqual(["Summit"]), "Extra Board: renamed and deleted");
            File.WriteAllText(file, "<ExtraBoard><Place");
            var broken = new ExtraBoard(route);
            run.Check(broken.Add(new ExtraBoardPlace("a", 0, 0, 0, 0f, 0f)) is not null && File.ReadAllText(file) == "<ExtraBoard><Place", "Extra Board: one that can't be read isn't written over");
        }
        finally
        {
            File.Delete(file);
        }
    }
}
