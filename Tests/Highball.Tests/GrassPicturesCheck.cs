using System.Diagnostics;
using Highball.World;

namespace Highball.Tests;

/// The pictures of far grass (GrassPictures), with no window: how long they take, that each averages what it should, isn't clipped and
/// repeats without a seam; written out (Tests/Results/grass-pictures/{k}.bin, RGBA8) to be looked at by a script.
public static class GrassPicturesCheck
{
    public const string Name = "grass-pictures";

    public static int Check()
    {
        var run = new Run(Name);
        GrassPictures.Bake();
        var clock = Stopwatch.StartNew();
        var (data, _) = GrassPictures.Bake();
        run.Note($"      {data.Length / 1024} KB in {clock.Elapsed.TotalMilliseconds:0} ms");
        const int size = GrassPictures.Size;
        for (var k = 0; k < GrassPictures.Count; k++)
        {
            var p = GrassPictures.Draw(k);
            File.WriteAllBytes(Path.Combine(run.Folder, $"{k}.bin"), p);
            for (var c = 0; c < 3; c++)
            {
                double sum = 0, seam = 0, inside = 0;
                var clipped = 0;
                for (var j = 0; j < size; j++)
                    for (var i = 0; i < size; i++)
                    {
                        var v = p[(j * size + i) * 4 + c];
                        sum += v;
                        clipped += v == 255 ? 1 : 0;
                        double step = Math.Abs(v - p[((j + 1) % size * size + i) * 4 + c]) + Math.Abs(v - p[(j * size + (i + 1) % size) * 4 + c]);
                        if (i == size - 1 || j == size - 1)
                            seam += step / (2 * size - 1);
                        else
                            inside += step / ((size - 1) * (size - 1));
                    }

                var mean = sum / size / size / 255.0;
                run.Check(Math.Abs(mean / GrassPictures.Average - 1.0) < 0.02 && clipped < size * size / 100 && seam < inside * 1.3,
                    $"picture {k} channel {c}: average {mean:0.000}, {clipped} clipped, steps {inside:0.0} inside and {seam:0.0} at the seam");
            }
        }

        run.Write();
        return run.Passed ? 0 : 1;
    }
}
