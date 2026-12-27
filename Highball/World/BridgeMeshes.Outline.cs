namespace Highball.World;

/// A bridge laid by its outline (OutlineDeck): a slab in just that shape, a parapet along each of its sides, its corners mitred; steel
/// girders evenly across it from end to end; and its piers, each a cap across them all on round columns. (Its ends rest on retaining
/// walls, its own or those laid there: WallMeshes. Its top's the ground's own surface: DeckTops; what's here is just under that.) Set to be
/// a through plate girder or a truss: a steel deck in that shape, with the plate girders or trusses along its two sides, floor beams from
/// one to the other, their own piers, and a seat before each end's wall (BridgeMeshes.PlateGirder, Truss, laid out by its DeckFrame).
public sealed partial class BridgeMeshes
{
    /// How far under the deck's surface its slab's own top is, and how far apart its parts' rows are (metres).
    private const double TopUnder = 0.04, OutlineStep = 2.0;

    /// How far in from an outline's sides the middle of a plate girder or a truss's side is, and from its ends' walls the steelwork's ends are
    /// (metres: clear of half the wall, and the seat before it).
    public const double PlateSideIn = PlateFlangeHalf, TrussSideIn = Member * 0.5 + Gusset + RivetHigh, PlateEndIn = 0.45, TrussEndIn = 0.4 + PierThick * 0.5;

    /// A seat across under the bearings at an end (way: -1 its one end, 1 its other): so far on from them, and back into the wall behind, one
    /// with it; its top so high.
    private static void Seat(MeshBuilder b, DeckFrame frame, double s, double way, double past, double before, double behind, double top, Func<double, double, double> groundAt, float2 material)
    {
        var (a, c) = (frame.At(s, -frame.Half - past, 0.0), frame.At(s, frame.Half + past, 0.0));
        var wide = Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Z - a.Z) * (c.Z - a.Z));
        var ground = Math.Min(groundAt(a.X, a.Z), groundAt(c.X, c.Z));
        if (ground < top)
        {
            var across = (X: (c.X - a.X) / wide, Z: (c.Z - a.Z) / wide);
            var (back, along) = (JunctionGeometry.LeftOf(across), frame.Way(s, 0.0));
            var middle = (behind - before) * 0.5 * (Math.Sign(back.X * along.X + back.Z * along.Z) * way);
            b.Box(((a.X + c.X) * 0.5 + back.X * middle, (a.Z + c.Z) * 0.5 + back.Z * middle), across, wide * 0.5, (before + behind) * 0.5, ground - Footing, top, material);
        }
    }

    /// A floor beam from one side to the other; on a deck laid by outline, in lengths, to lie under it all the way across.
    private static void FloorAcross(MeshBuilder b, DeckFrame? frame, Func<double, double, double, double3> at, double s, double right, double left, double y, double halfWidth, double halfDepth, float2 steel)
    {
        var lengths = frame is null ? 1 : Math.Max(1, (int)Math.Ceiling((left - right) / 2.5));
        for (var k = 0; k < lengths; k++)
            b.Beam(at(s, right + (left - right) * k / lengths, y), at(s, right + (left - right) * (k + 1) / lengths, y), MeshBuilder.Up, halfWidth, halfDepth, steel);
    }

    public static void OutlineBridge(MeshBuilder b, OutlineDeck deck, Func<(double X, double Z), double> groundAt)
    {
        static float2 Of(string? set, string use) => new(MaterialLibrary.Code(8, MaterialLibrary.LookOf(set, use)), 0.5f);
        var (concrete, pier, steel) = (Of(deck.Look.DeckMaterial, "Bridge.Deck"), Of(deck.Look.PierMaterial, "Bridge.Piers"), Of(deck.Look.SteelMaterial, "Bridge.Steel"));
        double3 P((double X, double Z) p, double over) => new(p.X, deck.Height(p.X, p.Z) + over, p.Z);
        var down = new double3(0.0, -1.0, 0.0);
        var ring = deck.Floor;
        var n = ring.Length;

        // The slab's top and underside.
        var (slab, slabUnder) = deck.Steel is null ? (concrete, -DeckDepth) : (steel, deck.Type == BridgeType.ThroughTruss ? -DeckPlate : -TopUnder - PlateDeck);
        var corner = ring[0];
        float2 Flat((double X, double Z) p) => new((float)(p.X - corner.X), (float)(p.Z - corner.Z));
        foreach (var piece in deck.Pieces(ring, OutlineStep))
            for (var k = 1; k + 1 < piece.Length; k++)
                foreach (var (over, hint) in (ReadOnlySpan<(double, double3)>)[(-TopUnder, MeshBuilder.Up), (slabUnder, down)])
                    b.Triangle(P(piece[0], over), P(piece[k], over), P(piece[k + 1], over), hint, Flat(piece[0]), Flat(piece[k]), Flat(piece[k + 1]), slab);

        // A strip up from one line to another beside it, in rows along them.
        void Strip((double X, double Z) a0, (double X, double Z) a1, double y0, (double X, double Z) b0, (double X, double Z) b1, double y1, double3 hint, float2 material, double from = 0.0)
        {
            static (double X, double Z) Mix((double X, double Z) p, (double X, double Z) q, double t) => (p.X + (q.X - p.X) * t, p.Z + (q.Z - p.Z) * t);
            var length = Math.Sqrt((a1.X - a0.X) * (a1.X - a0.X) + (a1.Z - a0.Z) * (a1.Z - a0.Z));
            var across = Math.Sqrt((b0.X - a0.X) * (b0.X - a0.X) + (b0.Z - a0.Z) * (b0.Z - a0.Z));
            var (v0, v1) = across > Math.Abs(y1 - y0) ? (0f, (float)across) : ((float)y0, (float)y1);
            var rows = Math.Max(1, (int)Math.Ceiling(length / OutlineStep));
            for (var r = 0; r < rows; r++)
            {
                var (t0, t1) = ((double)r / rows, (r + 1.0) / rows);
                var (s0, s1) = ((float)(from + length * t0), (float)(from + length * t1));
                b.Quad(P(Mix(a0, a1, t0), y0), P(Mix(a0, a1, t1), y0), P(Mix(b0, b1, t1), y1), P(Mix(b0, b1, t0), y1), hint,
                    new float2(s0, v0), new float2(s1, v0), new float2(s1, v1), new float2(s0, v1), material);
            }
        }

        if (deck.Steel is var (frame, bridge))
        {
            for (var k = 0; k < n; k++)
                Strip(ring[k], ring[(k + 1) % n], slabUnder, ring[k], ring[(k + 1) % n], -TopUnder, deck.Out(k) is var o ? new double3(o.X, 0.0, o.Z) : default, steel);
            // (Laid out by its frame, on no track: the network isn't looked at.)
            double Ground(double x, double z) => groundAt((x, z));
            if (deck.Type == BridgeType.ThroughTruss)
                Truss(b, bridge, null!, Ground, concrete, pier, steel, frame);
            else
                PlateGirder(b, bridge, null!, Ground, concrete, pier, steel, frame);
            return;
        }

        // Its edges: an end's just the slab's own; a side's with a parapet on it, closed off where it meets an end.
        var inner = deck.Offset(ring, [.. Enumerable.Range(0, n).Select(k => deck.Look.Ends[k] ? 0.0 : -ParapetThick)]);
        for (var k = 0; k < n; k++)
        {
            var (a, z, ai, zi) = (ring[k], ring[(k + 1) % n], inner[k], inner[(k + 1) % n]);
            var o = deck.Out(k);
            var (outward, inward) = (new double3(o.X, 0.0, o.Z), new double3(-o.X, 0.0, -o.Z));
            if (deck.Look.Ends[k])
            {
                Strip(a, z, -DeckDepth, a, z, -TopUnder, outward, concrete);
                continue;
            }

            Strip(a, z, -DeckDepth, a, z, ParapetHigh, outward, concrete);
            Strip(ai, zi, -TopUnder, ai, zi, ParapetHigh, inward, concrete);
            Strip(a, z, ParapetHigh, ai, zi, ParapetHigh, MeshBuilder.Up, concrete);
            foreach (var (end, p, q) in (ReadOnlySpan<(int, (double X, double Z), (double X, double Z))>)[((k + n - 1) % n, a, ai), ((k + 1) % n, z, zi)])
                if (deck.Look.Ends[end])
                {
                    var e = deck.Out(end);
                    Strip(p, q, -TopUnder, p, q, ParapetHigh, new double3(e.X, 0.0, e.Z), concrete);
                }
        }

        // Its girders: each its web's faces, its bottom flange's sides, underside and top, where they're within it.
        var (girderTop, girderBottom) = (-DeckDepth, -DeckDepth - GirderDepth);
        foreach (var (a, z) in deck.Girders)
        {
            var length = Math.Sqrt((z.X - a.X) * (z.X - a.X) + (z.Z - a.Z) * (z.Z - a.Z));
            if (length < 0.5)
                continue;
            var way = (X: (z.X - a.X) / length, Z: (z.Z - a.Z) / length);
            var side = JunctionGeometry.LeftOf(way);
            var (gl, gr) = (new double3(side.X, 0.0, side.Z), new double3(-side.X, 0.0, -side.Z));
            var rows = Math.Max(1, (int)Math.Ceiling(length / OutlineStep));
            for (var r = 0; r < rows; r++)
            {
                (double X, double Z) At(int row) => (a.X + (z.X - a.X) * row / rows, a.Z + (z.Z - a.Z) * row / rows);
                var (p, q) = (At(r), At(r + 1));
                if (!Outline.Contains(deck.Ring, ((p.X + q.X) * 0.5, (p.Z + q.Z) * 0.5)))
                    continue;
                var (h0, h1, s0, s1) = (deck.Height(p.X, p.Z), deck.Height(q.X, q.Z), (float)(length * r / rows), (float)(length * (r + 1) / rows));
                double3 Off((double X, double Z) c, double h, double l, double y) => new(c.X + side.X * l, h + y, c.Z + side.Z * l);
                void Face(double l0, double y0, double l1, double y1, double3 hint)
                {
                    var (v0, v1) = Math.Abs(l1 - l0) > Math.Abs(y1 - y0) ? ((float)l0, (float)l1) : ((float)y0, (float)y1);
                    b.Quad(Off(p, h0, l0, y0), Off(q, h1, l0, y0), Off(q, h1, l1, y1), Off(p, h0, l1, y1), hint,
                        new float2(s0, v0), new float2(s1, v0), new float2(s1, v1), new float2(s0, v1), steel);
                }

                Face(WebHalf, girderTop, WebHalf, girderBottom + FlangeDepth, gl);
                Face(-WebHalf, girderTop, -WebHalf, girderBottom + FlangeDepth, gr);
                Face(FlangeHalf, girderBottom, FlangeHalf, girderBottom + FlangeDepth, gl);
                Face(-FlangeHalf, girderBottom, -FlangeHalf, girderBottom + FlangeDepth, gr);
                Face(-FlangeHalf, girderBottom, FlangeHalf, girderBottom, down);
                Face(-FlangeHalf, girderBottom + FlangeDepth, FlangeHalf, girderBottom + FlangeDepth, MeshBuilder.Up);
            }
        }

        // Its piers: a cap across every girder, bearings under them, columns as many as its width needs. (Its cap level, under the lowest.)
        foreach (var share in deck.Piers)
        {
            var under = deck.Girders.Select((_, i) => deck.Between((double)i / (deck.Girders.Length - 1), share)).Where(p => Outline.Contains(deck.Ring, p)).ToArray();
            if (under.Length < 2)
                continue;
            var (first, last) = (under[0], under[^1]);
            var wide = Math.Sqrt((last.X - first.X) * (last.X - first.X) + (last.Z - first.Z) * (last.Z - first.Z));
            var across = (X: (last.X - first.X) / wide, Z: (last.Z - first.Z) / wide);
            var middle = ((first.X + last.X) * 0.5, (first.Z + last.Z) * 0.5);
            var capTop = under.Min(p => deck.Height(p.X, p.Z)) + girderBottom - BearingHigh;
            if (groundAt(middle) > capTop)
                continue;
            b.Box(middle, across, wide * 0.5 + FlangeHalf, CapAlong, capTop - CapDepth, capTop, pier);
            foreach (var p in under)
                b.Box(p, across, 0.3, 0.3, capTop, deck.Height(p.X, p.Z) + girderBottom, steel);
            var columns = Math.Max(2, (int)Math.Ceiling(wide / ColumnsApart) + 1);
            for (var c = 0; c < columns; c++)
            {
                var t = Math.Min(ColumnRadius, wide * 0.25) + (wide - 2.0 * Math.Min(ColumnRadius, wide * 0.25)) * c / (columns - 1);
                var foot = (first.X + across.X * t, first.Z + across.Z * t);
                var ground = groundAt(foot);
                if (ground < capTop - CapDepth)
                    b.Column(foot, ColumnRadius, ground - Footing, capTop - CapDepth, pier);
            }
        }
    }
}
