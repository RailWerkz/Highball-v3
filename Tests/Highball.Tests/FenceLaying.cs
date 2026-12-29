using Highball.World;

namespace Highball.Tests;

/// Chain link fences' posts and files, with no game run: posts shared out evenly and close enough, thick at ends and corners, more where
/// the ground's uneven; a mile in pieces that share their posts; laid, changed, taken away, undone and read back from their files.
internal static class FenceLaying
{
    public const string Name = "fence-laying";

    public static int Check()
    {
        var run = new Run(Name);
        const double Foot = 0.3048;
        (double X, double Z) at = (1026000.0, -443000.0);
        var look = new FenceLook([at, (at.X + 100 * Foot, at.Z), (at.X + 100 * Foot, at.Z + 25 * Foot), (at.X + 104 * Foot, at.Z + 60 * Foot)]);
        var flat = FenceLine.Plan(look);
        run.Check(flat.Count == 1 && flat[0].Posts.Length == 10 + 3 + 4 + 1, $"{flat.Sum(p => p.Posts.Length)} posts on 100, 25 and 35 ft");
        run.Check(string.Join(",", flat[0].Posts.Select((p, k) => (p, k)).Where(p => p.p.Thick).Select(p => p.k)) == "0,10,17", "Thick at its ends and its square corner, not at a slight bend");
        run.Check(flat[0].Posts.Zip(flat[0].Posts.Skip(1)).All(p => Math.Sqrt(Math.Pow(p.Second.X - p.First.X, 2) + Math.Pow(p.Second.Z - p.First.Z, 2)) <= 10 * Foot + 1e-6), "No two over 10 ft apart");

        var mile = FenceLine.Plan(new FenceLook([at, (at.X, at.Z - 5280 * Foot)]));
        run.Check(mile.Sum(p => p.Posts.Count(q => !q.Shared)) == 529 && mile.All(p => p.Posts[^1].Along - p.Posts[0].Along <= 1000 * Foot + 1e-6), $"A mile: {mile.Count} pieces, {mile.Sum(p => p.Posts.Count(q => !q.Shared))} posts");
        run.Check(mile.Zip(mile.Skip(1)).All(p => p.First.Posts[^1].X == p.Second.Posts[0].X && p.First.Posts[^1].Z == p.Second.Posts[0].Z && p.Second.Posts[0].Shared), "Its pieces share the posts where they meet");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var built = mile.Select(p => FenceLine.Build(FenceLine.Stand(p, (_, _) => 200.0), at)).ToList();
        run.Note($"      the mile stood and built in {watch.Elapsed.TotalMilliseconds:0.0} ms, {built.Sum(b => (b.Round.Length + b.Thin.Length) * 40L + (b.RoundIndices.Length + b.ThinIndices.Length) * 4L) / 1024} KB");
        run.Check(built.All(b => b.Round.Concat(b.Thin).All(v => float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z + v.Normal.X + v.Normal.Y + v.Normal.Z))), "Every vertex a number");
        // (Each face of the round pipes wound the way its normals point.)
        run.Check(built.All(b => Enumerable.Range(0, b.RoundIndices.Length / 3).All(k =>
        {
            var (p, q, r) = (b.Round[b.RoundIndices[k * 3]], b.Round[b.RoundIndices[k * 3 + 1]], b.Round[b.RoundIndices[k * 3 + 2]]);
            var n = Brutal.Numerics.float3.Cross(q.Position - p.Position, r.Position - p.Position);
            return Brutal.Numerics.float3.Dot(n, p.Normal + q.Normal + r.Normal) >= 0f;
        })), "Its pipes face outwards");

        // (Fittings: a cap a post, a sleeve and its ties a line post, a bar where the mesh ends at a thick one, both sides of a corner.)
        var stood = FenceLine.Stand(flat[0], (_, _) => 200.0);
        var counts = FenceLine.Build(stood, at).Fittings.Counts;
        int Of(FenceFitting kind) => counts.Where(c => FenceFittings.KindOf(c.Kind) == kind).Sum(c => c.Count);
        run.Check(Of(FenceFitting.EndCap) == 3 && Of(FenceFitting.LineCap) == 15 && Of(FenceFitting.Sleeve) == 15, "Every post capped");
        run.Check(Of(FenceFitting.Bar) == 4 && Of(FenceFitting.EndCup) == 12 && Of(FenceFitting.PostTie) == 90, $"Braced and barred at its ends and both sides of its corner ({Of(FenceFitting.PostTie)} post ties, {Of(FenceFitting.RailTie)} rail ties)");
        run.Note($"      a mile's fittings: {built.Sum(b => b.Fittings.Copies.Length)} copies, {built.Sum(b => b.Fittings.Copies.Length) * 32 / 1024} KB");

        // (A bump a foot high in the middle of a 10 ft stretch.)
        var bump = FenceLine.Stand(FenceLine.Plan(new FenceLook([at, (at.X + 10 * Foot, at.Z)]))[0], (x, _) => 200.0 + Math.Max(0.0, Foot - Math.Abs(x - at.X - 5 * Foot) * 0.5)).Posts;
        run.Check(bump.Length >= 3 && Math.Abs(bump[bump.Length / 2].Y - 200.0 - Foot) < 0.15, $"A post on a bump between two ({bump.Length} posts)");
        run.Check(FenceLine.Stand(FenceLine.Plan(new FenceLook([at, (at.X + 10 * Foot, at.Z)]))[0], (x, _) => 200.0 + (x - at.X) * 0.3).Posts.Length == 2, "None on an even slope");

        // (Gates: the post each width of leaf needs; the way through as it was asked for; its own piece, with both its posts, once each.)
        foreach (var (leaf, post, feet) in new[] { (4.0, 2.375, 6), (6.0, 2.875, 6), (10.0, 2.875, 6), (12.0, 4.0, 6), (18.0, 4.0, 6),
            (4.0, 2.875, 8), (6.0, 2.875, 8), (10.0, 4.0, 8), (12.0, 4.0, 8), (18.0, 6.625, 8), (24.0, 8.625, 10) })
        {
            var apart = GateLine.Apart(leaf * 2 * Foot, 2, feet);
            var (radius, way) = GateLine.Sized(apart, 2, feet);
            run.Check(Math.Abs(radius * 2 / 0.0254 - post) < 1e-6 && Math.Abs(way - leaf * 2 * Foot) < 1e-6 && GateLine.Fits(apart, 2, feet), $"{feet} ft fence: two {leaf:0} ft leaves on {radius * 2 / 0.0254:0.000} in posts");
        }

        run.Check(!GateLine.Fits(GateLine.Apart(37 * Foot, 2, 6), 2, 6) && !GateLine.Fits(GateLine.Apart(49 * Foot, 2, 8), 2, 8), "None wider than 36 ft, or 48 over 6 ft high");
        var wide = GateLine.Apart(20 * Foot, 2, 6);
        var gated = new FenceLook([at, (at.X + 40 * Foot, at.Z), (at.X + 40 * Foot + wide, at.Z), (at.X + 100 * Foot, at.Z), (at.X + 100 * Foot, at.Z + 50 * Foot)]) { Gates = [new FenceGate(1, 1, GateKind.Track, true, false)] };
        var parts = FenceLine.Plan(gated);
        run.Check(parts.Count == 3 && parts[1].Gate is not null && parts[1].Posts.All(p => !p.Shared) && parts[0].Posts[^1].Shared && parts[2].Posts[0].Shared, "A gate's a piece of its own, and has its posts");
        var pair = FenceLine.Plan(gated with { Gates = [.. gated.Gates, new FenceGate(2, 0, GateKind.Road, true, false)] });
        run.Check(pair.SelectMany(p => p.Posts).Where(p => !p.Shared).GroupBy(p => (p.X, p.Z)).All(g => g.Count() == 1) && pair.SelectMany(p => p.Posts).GroupBy(p => (p.X, p.Z)).All(g => g.Any(p => !p.Shared)), "Two gates side by side: every post once");
        foreach (var kind in Enum.GetValues<GateKind>())
            foreach (var stands in new[] { (true, false), (true, true), (false, true) })
            {
                var width = GateLine.Apart(kind == GateKind.Walk ? 4 * Foot : 34 * Foot, kind == GateKind.Walk ? 1 : 2, 6);
                var gate = FenceLine.Stand(FenceLine.Plan(new FenceLook([at, (at.X + width, at.Z)]) { Gates = [new FenceGate(1, 0, kind, stands.Item1, stands.Item2)] })[0],
                    (_, _) => 200.0, (_, _) => [(width * 0.5, 200.7)]);
                var leaves = FenceLine.Build(gate, (at.X, at.Z));
                run.Check(Math.Abs(gate.Foot - 200.7 - 3 * 0.0254) < 1e-6 && gate.Sill > 200.4, "Its leaves 3 in over the rails");
                // (Its leaves turned where they hang, as fence.glsl does.)
                var swung = leaves.Round.Concat(leaves.Thin).Select(v => v.Position).ToList();
                foreach (var leaf in leaves.Leaves)
                {
                    var turn = GateLine.Turned(stands.Item2 ? GateStands.Open : GateStands.Shut, stands.Item1, leaf.Hand);
                    var (cos, sin) = ((float)Math.Cos(turn), (float)Math.Sin(turn));
                    swung.AddRange(leaf.Built.Round.Concat(leaf.Built.Thin).Select(v => new Brutal.Numerics.float3(v.Position.X * cos + v.Position.Z * sin + (float)(leaf.Pivot.X - at.X), v.Position.Y, v.Position.Z * cos - v.Position.X * sin + (float)(leaf.Pivot.Z - at.Z))));
                }

                var out_ = stands.Item2 ? width / (kind == GateKind.Walk ? 1 : 2) : 0.0;
                var (least, most) = (swung.Min(v => v.Z), swung.Max(v => v.Z));
                run.Check(swung.All(v => float.IsFinite(v.X + v.Y + v.Z)) && (stands.Item1 ? -least : most) is var far && (stands.Item2 ? far > out_ * 0.85 && far < out_ : far < 0.1) &&
                    (stands.Item1 ? most : -least) < 0.1, $"{kind} gate, {(stands.Item1 ? "left" : "right")}, {(stands.Item2 ? "open" : "shut")}: swung {least:0.00} to {most:0.00} m");
            }

        // (Each height: its posts and its mesh; barbed wire's arm on every post once, its strands meeting on them where two pieces join and round a corner.)
        foreach (var (feet, line, end) in new[] { (4, 1.9, 2.375), (6, 1.9, 2.375), (8, 2.375, 2.875), (10, 2.875, 3.5) })
        {
            var tall = FenceLine.Plan(look with { Height = feet })[0].Posts;
            run.Check(tall.All(p => Math.Abs(p.Radius * 2 / 0.0254 - (p.Thick ? end : line)) < 1e-6) && Math.Abs(new FenceSize(feet).MeshHeight - feet * Foot) < 0.02, $"{feet} ft: {line} in posts, {end} in at the ends");
        }

        foreach (var points in new[] { new FenceLook([at, (at.X, at.Z - 1990 * Foot)]).Points, [at, (at.X + 30, at.Z), (at.X + 30, at.Z + 30), (at.X, at.Z + 30), at] })
        {
            var strung = FenceLine.Plan(new FenceLook(points) { Barbed = true, Height = 8 });
            var made = strung.Select(p => FenceLine.Build(FenceLine.Stand(p, (_, _) => 200.0), at)).ToList();
            var arms = made.Sum(b => b.Fittings.Counts.Where(c => FenceFittings.KindOf(c.Kind) == FenceFitting.BarbArm).Sum(c => c.Count));
            // (Each strand's ends: two at every place but the two ends of the fence.)
            var ends = made.SelectMany(b => b.Thin.Where(v => v.Material.X > 3.5f && v.Uv.Y < 0f)).Select(v => (MathF.Round(v.Position.X, 2), MathF.Round(v.Position.Y, 2), MathF.Round(v.Position.Z, 2))).GroupBy(p => p).ToList();
            var posts = strung.SelectMany(p => p.Posts).Count(p => !p.Shared);
            var closed = points[0] == points[^1];
            run.Check(arms == posts && ends.Count == posts * 3 && ends.Count(e => e.Count() == 1) == (closed ? 0 : 6), $"Barbed wire {(closed ? "round four corners" : "over 1990 ft")}: {arms} arms on {posts} posts, its strands joined");
        }

        var flipped = gated.Flipped();
        run.Check(flipped.Points[flipped.Gates[0].Stretch] == gated.Points[2] && flipped.Points[flipped.Gates[0].Stretch + 1] == gated.Points[1] && !flipped.Gates[0].Left && flipped.Flipped().Points.SequenceEqual(gated.Points), "Flipped: its gate where it was, opening the same way");

        // (Points put in and taken out round it: the gate stays where it was, till one of its posts goes.)
        (double, double, double, double) Stands(FenceLook l) => l.GateOf(1) is { } g ? (l.Points[g.Stretch].X, l.Points[g.Stretch].Z, l.Points[g.Stretch + 1].X, l.Points[g.Stretch + 1].Z) : default;
        run.Check(Stands(gated.With(0, (at.X + 3, at.Z))) == Stands(gated) && Stands(gated.With(3, (at.X + 100 * Foot, at.Z + 5))) == Stands(gated), "Points put in before and after a gate");
        run.Check(Stands(gated.Without(0)) == Stands(gated) && Stands(gated.Without(4)) == Stands(gated) && gated.Without(1).Gates.Length == 0 && gated.Without(2).Gates.Length == 0, "Points taken away: a gate's post takes it too");
        var ring = gated with { Points = [.. gated.Points, at] };
        run.Check(Stands(ring.Without(0)) == Stands(ring) && ring.Without(0).Points[0] == ring.Without(0).Points[^1], "And on one that closes on itself");

        var folder = Path.Combine(run.Folder, "route");
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        // (The route's regions, which say whose folder a tile's files go in.)
        var real = TileFiles.RouteFolder;
        foreach (var file in Directory.GetFiles(real, "Region*.xml").Concat(Directory.GetDirectories(real).SelectMany(d => Directory.GetFiles(d, "Region.xml"))))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(real, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        FenceNetwork Open()
        {
            var opened = new FenceNetwork(folder, Regions.Load(folder));
            opened.Open();
            opened.EnsureLoaded(Tiles.Under(at));
            return opened;
        }

        // (Its files are written in the background: read till they're as they should be, or 5 s.)
        bool Saved(Func<FenceNetwork, bool> as_)
        {
            for (var k = 0; k < 50; k++, Thread.Sleep(100))
                if (as_(Open()))
                    return true;
            return false;
        }

        var fences = Open();
        fences.Begin();
        var fence = fences.Add(look);
        var laid = fences.End()!;
        run.Check(Saved(f => f.Items.Values.SingleOrDefault() is { } read && read.Id == fence.Id && read.Look.Points.SequenceEqual(fence.Look.Points)), "Laid, and read back from its file as it was");
        fences.Begin();
        fences.Set(fence, gated with { Height = 8, Barbed = true, Color = FenceColor.Green, Gates = [new FenceGate(3, 1, GateKind.Road, false, true), new FenceGate(1, 3, GateKind.Walk, true, false)] });
        var changed = fences.End()!;
        run.Check(Saved(f => f.Items.Values.SingleOrDefault() is { } read && read.Look.Gates.SequenceEqual(fence.Look.Gates) && read.Look is { Height: 8, Barbed: true, Color: FenceColor.Green }), "Its gates, height, barbed wire and color saved and read back");
        fences.Undo(changed);
        fences.Begin();
        fences.Remove(fence);
        var gone = fences.End()!;
        run.Check(fences.Items.Count == 0 && Saved(f => f.Items.Count == 0), "Taken away, in its file too");
        fences.Undo(gone);
        run.Check(fences.Items.Count == 1 && Saved(f => f.Items.Count == 1), "Undone: back");
        fences.Undo(laid);
        run.Check(fences.Items.Count == 0 && Saved(f => f.Items.Count == 0), "Undone again: never laid");
        fences.Redo(laid);
        run.Check(fences.Items.Count == 1 && Saved(f => f.Items.Count == 1), "Redone");
        run.Write();
        return run.Passed ? 0 : 1;
    }
}
