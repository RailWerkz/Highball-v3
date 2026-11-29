using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's grade crossings drawn (Crossings.Lay's layouts): a tile's at a time, built again only where one in it has changed.
///
///   Its road: asphalt (the Road textures) from end to end, level with the rails over the tracks, eased to the ground at its ends,
///   crowned once clear of the tracks, its edges sloping down to the ground; painted on it, its edge lines, its middle's double yellow
///   (and a four-lane road's lane lines), a stop line before the tracks each way in and, where it runs on far enough, the RXR
///   marking ahead of it.
///   Each track's panels (the Crossing textures: concrete, in 8 ft panels, or timber; none for asphalt, the road laid on over it):
///   a field panel between the rails and one outside each, at the rails' top, a flangeway's gap left by each rail.
///   What warns of it, on the right of each way in (the left, swapped), facing the traffic coming: a mast with its flashers, its
///   crossbuck and its gate (crossing, as it comes: each material its own colour and texture; Safetran's crossbuck added by
///   Tools/Crossings/crossing_crossbuck.py), or the mast without its gate (Flashers); and with Cantilever, Safetran's (linc, or linc_3l over a
///   wide road) behind the mast, its arm over the road (its parts by texture, Content/Meshes/Crossings/Textures).
///
/// The road, panels and paint are drawn with the track (its pipeline and textures: DrawGround); the masts and cantilevers with the
/// models (Draw), and they cast shadows (DrawCasters).
public sealed class CrossingMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// The paint over the road (above its surface, metres), its lines' widths: edge and middle lines, a stop line, the RXR's strokes;
    /// a four-lane road's lane lines' dashes and gaps; how far in from the road's edge an edge line runs.
    private const double PaintLift = 0.006, LineWidth = 0.12, StopWidth = 0.6, RxrStroke = 0.4, LetterStroke = 0.22;
    private const double Dash = 3.0, Gap = 9.0, EdgeIn = 0.3;

    /// Where a stop line stands before the nearest rail (15 ft, as the MUTCD has it), and how far before that the RXR marking's
    /// middle is; how long its X is.
    private const double StopBefore = 4.6, RxrBefore = 12.0, RxrLength = 6.0;

    /// How far off the road's edge a mast stands, how far from the nearest rail's middle at least (12 ft), and how far behind it (from
    /// the tracks) a cantilever stands.
    private const double MastOff = 1.0, MastFromRail = 3.66, CantileverBehind = 2.5;

    /// How far the road lies under the rails' top over the tracks, and the panels.
    private const double BelowRails = 0.012, PanelUnder = 0.004;

    /// A road's skirt: how far its edges slope down to the ground clear of the tracks, and near them (over the ballast's shoulders).
    private const double Skirt = 0.35, SkirtNearTracks = 0.9;

    /// A track's rails (the track's: TrackMesh's), the flangeway's gap inside each, a panel's depth and an 8 ft panel's length.
    private const double RailCentre = 0.7548, HeadHalf = 0.0373, Flangeway = 0.0635, PanelDepth = 0.25, PanelLength = 2.44;

    /// A model: its parts by node name (the cantilevers'), or its meshes by material, each with its look (the mast's).
    private sealed record Model(Dictionary<string, ModelFile.Shape> Parts, List<(ModelFile.Shape Shape, ModelFile.Look Look)> Looks);

    /// The mast's materials that are its gate's (its arm, its tape, its counterweight and its mechanism), left off with Flashers.
    private static readonly HashSet<string> GateLooks = new(StringComparer.Ordinal) { "Material.001", "Material.005", "Material.006", "redwhite_tape" };

    private readonly Dictionary<string, Model?> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextureBinding> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Texture2D> _images = [];

    /// Each tile's: its ground (road, panels, paint), its masts and cantilevers by texture, and the layouts they were built from.
    private readonly Dictionary<Tile, (Mesh? Ground, List<(TextureBinding Texture, Mesh Mesh)> Models, List<CrossingLayout> Layouts)> _tiles = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// A model, read the first time it's wanted (none if there's no such file, or it won't read): its parts by node name, or (looks)
    /// its meshes by material.
    private Model? ModelOf(string file, bool looks = false)
    {
        if (_models.TryGetValue(file, out var known))
            return known;
        Model? model = null;
        var path = ContentPath.Get($"Meshes/Crossings/{file}.glb");
        try
        {
            if (File.Exists(path))
                model = looks ? new Model([], ModelFile.ReadLooks(path)) : new Model(ModelFile.ReadParts(path), []);
            else
                Log.Warn($"Crossings: no {file}.glb");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Crossings: {file}: {e.Message}");
        }

        return _models[file] = model;
    }

    /// A texture's binding (white where there's none, or it won't load), made the first time it's wanted.
    private TextureBinding TextureOf(string name)
    {
        if (_textures.TryGetValue(name, out var known))
            return known;
        Texture2D image;
        var path = ContentPath.Get($"Meshes/Crossings/Textures/{name}");
        try
        {
            image = name.Length > 0 && File.Exists(path) ? Texture2D.LoadFile(path, true, true, srgb: true) : Texture2D.Solid(new byte4(255, 255, 255, 255));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warn($"Crossings: {name}: {e.Message}");
            image = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        _images.Add(image);
        return _textures[name] = new TextureBinding(image);
    }

    /// A model's material's texture binding, by a name of its own: its image (sRGB), or (none) its colour; made the first time it's
    /// wanted.
    private TextureBinding LookOf(string key, ModelFile.Look look)
    {
        if (_textures.TryGetValue(key, out var known))
            return known;
        Texture2D image;
        try
        {
            if (look.Image is { } bytes)
            {
                using var decoded = Stb.LoadFromMemory(bytes, 4);
                image = Texture2D.FromPixels(decoded.Width, decoded.Height, decoded.AsSpan(), true, true, srgb: true, name: key);
            }
            else
            {
                static byte Of(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
                image = Texture2D.FromPixels(1, 1, [Of(look.Colour.X), Of(look.Colour.Y), Of(look.Colour.Z), 255], true, false, name: key);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        {
            Log.Warn($"Crossings: {key}: {e.Message}");
            image = Texture2D.Solid(new byte4(255, 255, 255, 255));
        }

        _images.Add(image);
        return _textures[key] = new TextureBinding(image);
    }

    /// The crossings to draw, in place of those before (each filed under its crossing's tile).
    public void Set(IEnumerable<CrossingLayout> layouts)
    {
        var byTile = layouts.GroupBy(l => l.Crossing.Tile).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Crossing.Id).ToList());
        foreach (var tile in _tiles.Keys.Where(t => !byTile.ContainsKey(t)).ToList())
        {
            Free(_tiles[tile]);
            _tiles.Remove(tile);
            Version++;
        }

        foreach (var (tile, here) in byTile)
        {
            if (_tiles.TryGetValue(tile, out var was) && was.Layouts.SequenceEqual(here))
                continue;
            if (was.Layouts is not null)
                Free(was);
            _tiles[tile] = Build(tile, here);
            Version++;
        }
    }

    private static void Free((Mesh? Ground, List<(TextureBinding Texture, Mesh Mesh)> Models, List<CrossingLayout> Layouts) built)
    {
        built.Ground?.Dispose();
        foreach (var (_, mesh) in built.Models)
            mesh.Dispose();
    }

    /// A tile's crossings built (metres from its south-west corner).
    private (Mesh?, List<(TextureBinding, Mesh)>, List<CrossingLayout>) Build(Tile tile, List<CrossingLayout> layouts)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var ground = new Builder(corner);
        var models = new Dictionary<string, Builder>(StringComparer.OrdinalIgnoreCase);
        foreach (var layout in layouts)
        {
            Road(layout, ground);
            Paint(layout, ground);
            if (layout.Crossing.Surface != "Asphalt")
                foreach (var track in layout.Tracks)
                    Panels(layout, track, ground);
            Warn(layout, models, corner);
        }

        return (ground.Build(), [.. models.Where(m => m.Value.Count > 0).Select(m => (TextureOf(m.Key), m.Value.Build()!))], layouts);
    }

    // --- The road. ---

    /// The road from end to end, a row across it every metre (and where it leaves the tracks): its surface from edge to edge, and its
    /// skirts sloping down from its edges.
    private static void Road(CrossingLayout layout, Builder b)
    {
        var material = new float2(6f, TrackTextures.SeedOf("Road", "Road012A"));
        var half = layout.HalfWidth;
        var stations = new List<double>();
        for (var s = layout.From; s < layout.To; s += 1.0)
            stations.Add(s);
        stations.Add(layout.To);
        stations.AddRange([layout.PlateauFrom, layout.PlateauTo]);
        stations.Sort();

        double SkirtAt(double s) => s > layout.PlateauFrom - 4.0 && s < layout.PlateauTo + 4.0 ? SkirtNearTracks : Skirt;
        // (Over the tracks it lies a little under the rails' top, so their heads and the panels show over it, eased back up over a
        // metre past them.)
        double Under(double s) => BelowRails * Math.Clamp(1.0 - Math.Max(layout.PlateauFrom - s, s - layout.PlateauTo), 0.0, 1.0);
        double3 At(double s, double left, double down = 0.0)
        {
            var (x, z) = layout.Point(s, left);
            return new double3(x, layout.SurfaceAt(s, Math.Clamp(left, -half, half)) - Under(s) - down, z);
        }

        double[] across = [half, half * 0.5, 0.0, -half * 0.5, -half];
        for (var k = 0; k + 1 < stations.Count; k++)
        {
            var (s0, s1) = (stations[k], stations[k + 1]);
            if (s1 - s0 < 1e-3)
                continue;
            for (var c = 0; c + 1 < across.Length; c++)
                b.Quad(At(s0, across[c]), At(s1, across[c]), At(s1, across[c + 1]), At(s0, across[c + 1]), Up,
                    new float2((float)s0, (float)across[c]), new float2((float)s1, (float)across[c]), new float2((float)s1, (float)across[c + 1]),
                    new float2((float)s0, (float)across[c + 1]), material);

            // (Each edge's skirt, sloping out and down 1 in 1.5.)
            foreach (var side in (ReadOnlySpan<double>)[1.0, -1.0])
            {
                var (d0, d1) = (SkirtAt(s0), SkirtAt(s1));
                var edge = side * half;
                var (o0, o1) = (side * (half + d0 * 1.5), side * (half + d1 * 1.5));
                b.Quad(At(s0, edge), At(s1, edge), At(s1, o1, d1), At(s0, o0, d0), Up,
                    new float2((float)s0, (float)edge), new float2((float)s1, (float)edge), new float2((float)s1, (float)o1), new float2((float)s0, (float)o0),
                    material);
            }
        }
    }

    // --- The paint. ---

    private static float2 PaintOf(string paint) => new(5f, TrackMesh.PaintNumber(Array.IndexOf(TrackMesh.Paints, paint)));

    /// A stroke of paint on the road from one place on it to another (along, left of its middle), so wide.
    private static void Stroke(CrossingLayout layout, Builder b, (double S, double L) p, (double S, double L) q, double width, float2 material)
    {
        var (ds, dl) = (q.S - p.S, q.L - p.L);
        var length = Math.Sqrt(ds * ds + dl * dl);
        if (length < 1e-6)
            return;
        var (ns, nl) = (-dl / length * width * 0.5, ds / length * width * 0.5);
        double3 At(double s, double l)
        {
            var (x, z) = layout.Point(s, l);
            return new double3(x, layout.SurfaceAt(s, Math.Clamp(l, -layout.HalfWidth, layout.HalfWidth)) + PaintLift, z);
        }

        // (Long strokes in pieces of a metre or so, so they follow the road's ease.)
        var pieces = Math.Max(1, (int)Math.Ceiling(length));
        for (var k = 0; k < pieces; k++)
        {
            var (u0, u1) = (k / (double)pieces, (k + 1) / (double)pieces);
            var (a, c) = ((S: p.S + ds * u0, L: p.L + dl * u0), (S: p.S + ds * u1, L: p.L + dl * u1));
            b.Quad(At(a.S + ns, a.L + nl), At(c.S + ns, c.L + nl), At(c.S - ns, c.L - nl), At(a.S - ns, a.L - nl), Up,
                default, default, default, default, material);
        }
    }

    /// The road's paint: its edge lines and its middle's double yellow (and a four-lane road's dashed lane lines) out to the stop lines,
    /// the stop lines across the lanes coming in, and the RXR marking ahead of each where the road runs on far enough for it.
    private static void Paint(CrossingLayout layout, Builder b)
    {
        var (white, yellow) = (PaintOf("White"), PaintOf("Yellow"));
        var half = layout.HalfWidth;
        var lanes = Crossings.LanesOf(layout.Crossing.Width);
        var twoWay = layout.Crossing.Width >= 6.0;
        var (first, last) = (layout.Tracks[0], layout.Tracks[^1]);
        var stopIn = first.S - StopBefore / Crossings.Sine(layout.Way, first.Way);
        var stopOut = last.S + StopBefore / Crossings.Sine(layout.Way, last.Way);

        foreach (var (from, to) in (ReadOnlySpan<(double, double)>)[(layout.From + 1.0, stopIn), (stopOut, layout.To - 1.0)])
        {
            if (to - from < 1.0)
                continue;
            Stroke(layout, b, (from, half - EdgeIn), (to, half - EdgeIn), LineWidth, white);
            Stroke(layout, b, (from, -half + EdgeIn), (to, -half + EdgeIn), LineWidth, white);
            if (twoWay)
            {
                Stroke(layout, b, (from, 0.1), (to, 0.1), LineWidth, yellow);
                Stroke(layout, b, (from, -0.1), (to, -0.1), LineWidth, yellow);
            }

            if (lanes == 4)
                foreach (var lane in (ReadOnlySpan<double>)[half * 0.5, -half * 0.5])
                    for (var s = from; s < to; s += Dash + Gap)
                        Stroke(layout, b, (s, lane), (Math.Min(s + Dash, to), lane), LineWidth, white);
        }

        // (Coming in from the road's start the traffic keeps to its right: the road's right, its negative side; from its end, its left.)
        var middle = twoWay ? 0.1 + LineWidth * 0.5 : -half + EdgeIn;
        Stroke(layout, b, (stopIn - StopWidth * 0.5, -half + EdgeIn), (stopIn - StopWidth * 0.5, twoWay ? -middle : half - EdgeIn), StopWidth, white);
        Stroke(layout, b, (stopOut + StopWidth * 0.5, half - EdgeIn), (stopOut + StopWidth * 0.5, twoWay ? middle : -half + EdgeIn), StopWidth, white);

        var laneWidth = twoWay ? half - EdgeIn - 0.2 : half * 2.0 - EdgeIn * 2.0;
        if (stopIn - RxrBefore - RxrLength * 0.5 > layout.From + 1.0)
            Rxr(layout, b, stopIn - RxrBefore, twoWay ? -(half + 0.1) * 0.5 : 0.0, laneWidth, 1.0, white);
        if (stopOut + RxrBefore + RxrLength * 0.5 < layout.To - 1.0)
            Rxr(layout, b, stopOut + RxrBefore, twoWay ? (half + 0.1) * 0.5 : 0.0, laneWidth, -1.0, white);
    }

    /// The RXR marking (MUTCD's), its middle so far along the road and left of its middle, as wide as a lane, read by traffic going
    /// the way given (+1, along the road): a long X across the lane, an R in each of its side openings.
    private static void Rxr(CrossingLayout layout, Builder b, double s, double left, double width, double going, float2 paint)
    {
        var (h, w) = (RxrLength * 0.5, width * 0.5 - RxrStroke * 0.5);
        // (In the marking's own frame: f ahead of its middle the way it's read, r to the reader's right.)
        (double S, double L) At(double f, double r) => (s + f * going, left - r * going);
        Stroke(layout, b, At(-h, -w), At(h, w), RxrStroke, paint);
        Stroke(layout, b, At(-h, w), At(h, -w), RxrStroke, paint);

        // (An R: its stem, its bowl, its leg, in a box a unit a side, y up the way it's read; 2 m tall, 0.6 of the lane's half wide.)
        (double X, double Y)[][] letter =
        [
            [(0.0, 0.0), (0.0, 1.0)],
            [(0.0, 1.0), (0.6, 1.0), (0.85, 0.92), (0.97, 0.76), (0.85, 0.58), (0.6, 0.5), (0.0, 0.5)],
            [(0.42, 0.5), (1.0, 0.0)],
        ];
        var (tall, wide) = (2.0, Math.Min(0.9, width * 0.3));
        foreach (var r0 in (ReadOnlySpan<double>)[-w + 0.15, w - 0.15 - wide])
            foreach (var stroke in letter)
                for (var k = 0; k + 1 < stroke.Length; k++)
                    Stroke(layout, b, At(-tall * 0.5 + stroke[k].Y * tall, r0 + stroke[k].X * wide),
                        At(-tall * 0.5 + stroke[k + 1].Y * tall, r0 + stroke[k + 1].X * wide), LetterStroke, paint);
    }

    // --- The panels. ---

    /// A track's panels where the road crosses it, at its rails' top: between the rails and outside each, as long along the track as
    /// the road's width needs at its angle (and a little), a flangeway's gap inside each rail; concrete in 8 ft panels, timber whole.
    private static void Panels(CrossingLayout layout, CrossingTrack track, Builder b)
    {
        var timber = layout.Crossing.Surface == "Timber";
        var material = new float2(7f, TrackTextures.SeedOf("Crossing", timber ? "Planks025B" : "Concrete030"));
        var centre = layout.Point(track.S, 0.0);
        var along = track.Way;
        var side = JunctionGeometry.LeftOf(along);
        var reach = (layout.HalfWidth + 0.6) / Crossings.Sine(layout.Way, along);
        var field = RailCentre - HeadHalf - Flangeway;
        var outer = RailCentre + HeadHalf + 0.01;
        (double From, double To)[] strips = [(-Crossings.PanelReach, -outer), (-field, field), (outer, Crossings.PanelReach)];

        var pieces = new List<(double From, double To)>();
        if (timber)
            pieces.Add((-reach, reach));
        else
        {
            var count = Math.Max(1, (int)Math.Round(reach * 2.0 / PanelLength));
            var each = reach * 2.0 / count;
            for (var k = 0; k < count; k++)
                pieces.Add((-reach + each * k + 0.015, -reach + each * (k + 1) - 0.015));
        }

        // (Each corner at the rails' top where it is along the track (its grade), a little under it; its sides down from there.)
        double3 At(double a, double c, double down = 0.0)
        {
            var p = (centre.X + along.X * a + side.X * c, centre.Z + along.Z * a + side.Z * c);
            return new double3(p.Item1, track.TopAt(p) - PanelUnder - down, p.Item2);
        }

        foreach (var (c0, c1) in strips)
            foreach (var (a0, a1) in pieces)
            {
                b.Quad(At(a0, c0), At(a1, c0), At(a1, c1), At(a0, c1), Up,
                    new float2((float)a0, (float)c0), new float2((float)a1, (float)c0), new float2((float)a1, (float)c1), new float2((float)a0, (float)c1), material);
                const double d = PanelDepth;
                b.Quad(At(a0, c0), At(a1, c0), At(a1, c0, d), At(a0, c0, d), new double3(-side.X, 0.0, -side.Z),
                    new float2((float)a0, 0f), new float2((float)a1, 0f), new float2((float)a1, (float)d), new float2((float)a0, (float)d), material);
                b.Quad(At(a0, c1), At(a1, c1), At(a1, c1, d), At(a0, c1, d), new double3(side.X, 0.0, side.Z),
                    new float2((float)a0, 0f), new float2((float)a1, 0f), new float2((float)a1, (float)d), new float2((float)a0, (float)d), material);
                b.Quad(At(a0, c0), At(a0, c1), At(a0, c1, d), At(a0, c0, d), new double3(-along.X, 0.0, -along.Z),
                    new float2((float)c0, 0f), new float2((float)c1, 0f), new float2((float)c1, (float)d), new float2((float)c0, (float)d), material);
                b.Quad(At(a1, c0), At(a1, c1), At(a1, c1, d), At(a1, c0, d), new double3(along.X, 0.0, along.Z),
                    new float2((float)c0, 0f), new float2((float)c1, 0f), new float2((float)c1, (float)d), new float2((float)c0, (float)d), material);
            }
    }

    // --- What warns of it. ---

    /// Its masts or cantilevers, one each way in: on the right of the traffic coming (its left, swapped), off the road's edge, as far
    /// back from the nearest rail as a gate needs, facing the traffic.
    private void Warn(CrossingLayout layout, Dictionary<string, Builder> models, (double X, double Z) corner)
    {
        var crossing = layout.Crossing;
        var cantilever = crossing.Warning == "Cantilever";

        // (A textured part (Body|<texture>) with the models, by its texture.)
        void Textured(string name, ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis)
        {
            var words = name.Split('|');
            var texture = words.Length > 1 ? words[1] : "";
            if (!models.TryGetValue(texture, out var builder))
                models[texture] = builder = new Builder(corner);
            builder.Place(shape, foot, xAxis, zAxis, default);
        }

        var mast = ModelOf("crossing", true);
        var arm = cantilever ? ModelOf(crossing.Width > 9.0 ? "linc_3l" : "linc") : null;
        var gates = crossing.Warning != "Flashers";
        var (first, last) = (layout.Tracks[0], layout.Tracks[^1]);
        foreach (var going in (ReadOnlySpan<double>)[1.0, -1.0])
        {
            var near = going > 0.0 ? first : last;
            var s = near.S - going * Math.Max(MastFromRail / Crossings.Sine(layout.Way, near.Way), layout.ReachOver(near) + 1.0);
            // (The traffic's right: the road's negative side going along it, its positive side coming back.)
            var right = -going * (crossing.Swap ? -1.0 : 1.0);
            var travel = new float3((float)(layout.Way.X * going), 0f, (float)(layout.Way.Z * going));
            // (Over the road from the traffic's right: towards its left. The road's left is +side.)
            var toRoad = new float3((float)(layout.Left.X * -right), 0f, (float)(layout.Left.Z * -right));

            // (Where one stands so far along the road: off its edge on the traffic's right, on the shoulder at the road's height there.)
            float3 FootAt(double along)
            {
                var off = right * (layout.HalfWidth + MastOff);
                var (x, z) = layout.Point(along, off);
                return new float3((float)(x - corner.X), (float)(layout.SurfaceAt(along, right * layout.HalfWidth) - Crossings.Pavement), (float)(z - corner.Z));
            }

            // (The mast faces +z with the road off its -x (its gate swings over it): +z towards the traffic coming. Each of its
            // materials with the models, by a key of its own (a material sharing an image with one before it, that one's: one texture,
            // one mesh), its binding made from the material; its gate's left off with Flashers.)
            if (mast is not null)
            {
                var zAxis = -travel;
                var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
                var foot = FootAt(s);
                for (var k = 0; k < mast.Looks.Count; k++)
                {
                    var (shape, look) = mast.Looks[k];
                    if (shape.Positions.Length == 0 || !gates && GateLooks.Contains(look.Name))
                        continue;
                    var sharing = look.Image is null ? k : mast.Looks.FindIndex(l => ReferenceEquals(l.Look.Image, look.Image));
                    var key = $"crossing#{sharing}";
                    LookOf(key, look);
                    if (!models.TryGetValue(key, out var builder))
                        models[key] = builder = new Builder(corner);
                    builder.Place(shape, foot, xAxis, zAxis, default);
                }
            }

            // (Safetran's cantilever, behind the mast (further from the tracks): its road along its x (lights both ways), its arm out
            // along its -z, over the road. A right-handed frame: x the way the traffic goes, or back, as -z must be towards the road.)
            if (arm is not null)
            {
                var zAxis = -toRoad;
                var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
                var foot = FootAt(s - going * CantileverBehind);
                foreach (var (name, shape) in arm.Parts)
                    if (name.StartsWith("Body|", StringComparison.Ordinal) && shape.Positions.Length > 0)
                        Textured(name, shape, foot, xAxis, zAxis);
            }
        }
    }

    private static readonly double3 Up = new(0.0, 1.0, 0.0);

    /// A mesh being put together, in a tile's metres (from its south-west corner): quads with their own flat normals, and models'
    /// parts placed.
    private sealed class Builder((double X, double Z) corner)
    {
        private readonly List<TrackVertex> _vertices = [];
        private readonly List<uint> _indices = [];

        public int Count => _indices.Count;

        /// A quad (route metres), its normal the way of hint (its corners' order turned so it faces that way), each corner's texture
        /// place, all of a material.
        public void Quad(double3 a, double3 b, double3 c, double3 d, double3 hint, float2 ua, float2 ub, float2 uc, float2 ud, float2 material)
        {
            var (u, v) = (b - a, d - a);
            var n = new double3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            var length = Math.Sqrt(n.X * n.X + n.Y * n.Y + n.Z * n.Z);
            if (length < 1e-12)
                return;
            n = new double3(n.X / length, n.Y / length, n.Z / length);
            var flip = n.X * hint.X + n.Y * hint.Y + n.Z * hint.Z < 0.0;
            if (flip)
                n = new double3(-n.X, -n.Y, -n.Z);
            var normal = new float3((float)n.X, (float)n.Y, (float)n.Z);
            var first = (uint)_vertices.Count;
            _vertices.Add(new TrackVertex(Local(a), normal, ua, material));
            _vertices.Add(new TrackVertex(Local(b), normal, ub, material));
            _vertices.Add(new TrackVertex(Local(c), normal, uc, material));
            _vertices.Add(new TrackVertex(Local(d), normal, ud, material));
            if (flip)
                _indices.AddRange([first, first + 2, first + 1, first, first + 3, first + 2]);
            else
                _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        /// A model's part placed (in the tile's metres): its origin at foot, its x along xAxis, y up, z along zAxis (a right-handed
        /// frame, so it keeps its own faces and normals); material its paint (nothing for a textured model's).
        public void Place(ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis, float2 material)
        {
            var first = (uint)_vertices.Count;
            for (var k = 0; k < shape.Positions.Length; k++)
            {
                var (p, n) = (shape.Positions[k], shape.Normals[k]);
                var at = foot + xAxis * p.X + new float3(0f, p.Y, 0f) + zAxis * p.Z;
                var normal = xAxis * n.X + new float3(0f, n.Y, 0f) + zAxis * n.Z;
                _vertices.Add(new TrackVertex(at, normal, shape.Uvs[k], material));
            }

            foreach (var index in shape.Indices)
                _indices.Add(first + index);
        }

        private float3 Local(double3 p) => new((float)(p.X - corner.X), (float)p.Y, (float)(p.Z - corner.Z));

        public Mesh? Build() => _indices.Count == 0 ? null : Mesh.Create<TrackVertex>([.. _vertices], TrackVertex.Layout, [.. _indices], later: true);
    }

    /// The offset of a tile's corner from the camera, and whether it's near enough (and, as sees says, where it's wanted) to draw (its
    /// crossings' roads may reach a little past its edge).
    private static (float3 Offset, bool Drawn) Where(Tile tile, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> sees)
    {
        var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
        var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
        var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
        return (offset, far <= DrawReach && sees(centre, (float)Tiles.Size * 0.75f + 120f));
    }

    /// Draws their roads, panels and paint in view within DrawReach, with the track's pipeline and textures bound (push each tile's
    /// offset).
    public void DrawGround(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (ground, _, _)) in _tiles)
        {
            if (ground is null || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            ground.Draw(cmd);
        }
    }

    /// Draws their masts and cantilevers in view within DrawReach, with the models' pipeline bound (its layout's set 0 each texture; push as the
    /// track's).
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, (_, models, _)) in _tiles)
        {
            if (models.Count == 0 || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (texture, mesh) in models)
            {
                texture.Bind(cmd, layout);
                mesh.Draw(cmd);
            }
        }
    }

    /// Draws their masts and cantilevers into the sun's shadows, those that could shade the cascade (with its casters' pipeline bound;
    /// push each tile's offset).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, (_, models, _)) in _tiles)
        {
            if (models.Count == 0 || Where(tile, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (_, mesh) in models)
                mesh.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var built in _tiles.Values)
            Free(built);
        _tiles.Clear();
        foreach (var binding in _textures.Values)
            binding.Dispose();
        foreach (var image in _images)
            image.Dispose();
        _textures.Clear();
        _images.Clear();
    }
}
