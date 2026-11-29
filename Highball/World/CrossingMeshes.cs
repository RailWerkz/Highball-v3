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
///   (and a four-lane road's lane lines), a stop line before the tracks each way in.
///   Each track's panels (the Crossing textures: concrete, in 8 ft panels, or timber; none for asphalt, the road laid on over it):
///   a field panel between the rails and one outside each, at the rails' top, a flangeway's gap left by each rail.
///   What warns of it, on the right of each way in (the left, swapped), facing the traffic coming: the crossing mast (crossing, each
///   material its own colour and texture; Safetran's crossbuck, lenses and foundation added by Tools/Crossings), its pole and the
///   parts the crossing gives it (Shows: its crossbuck, its gate, its flashers, a control box with either); and with a Cantilever,
///   Safetran's (linc, or linc_3l over a wide road) behind the mast, its arm over the road (its parts by texture,
///   Content/Meshes/Crossings/Textures), with its crossbuck if it says and the flasher heads it says on its pole and its arm
///   (Tools/Crossings/linc_heads.py: those facing either way).
///
/// The road, panels and paint are drawn with the track (its pipeline and textures: DrawGround); the masts and cantilevers with the
/// models (Draw), and they cast shadows (DrawCasters).
public sealed class CrossingMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// The paint over the road (above its surface, metres), its lines' widths: edge and middle lines, a stop line;
    /// a four-lane road's lane lines' dashes and gaps; how far in from the road's edge an edge line runs.
    private const double PaintLift = 0.006, LineWidth = 0.12, StopWidth = 0.6;
    private const double Dash = 3.0, Gap = 9.0, EdgeIn = 0.3;

    /// Where a stop line stands before the nearest rail (15 ft, as the MUTCD has it).
    private const double StopBefore = 4.6;

    /// How far the road lies under the rails' top over the tracks, and the panels.
    private const double BelowRails = 0.012, PanelUnder = 0.004;

    /// A road's skirt: how far its edges slope down to the ground clear of the tracks, and near them (over the ballast's shoulders).
    private const double Skirt = 0.35, SkirtNearTracks = 0.9;

    /// A track's rails (the track's: TrackMesh's), the flangeway's gap inside each, a panel's depth and an 8 ft panel's length.
    private const double RailCentre = 0.7548, HeadHalf = 0.0373, Flangeway = 0.0635, PanelDepth = 0.25, PanelLength = 2.44;

    /// How wide a strip of timber along a rail is (Strips: a 12 in timber's).
    private const double StripWidth = 0.3;

    /// A model: its parts by node name (the cantilevers'), or its meshes by material, each with its look (the mast's).
    private sealed record Model(Dictionary<string, ModelFile.Shape> Parts, List<(ModelFile.Shape Shape, ModelFile.Look Look)> Looks);

    /// The mast's materials that are its gate's (its arm, its tape, its counterweight and its mechanism), its flashers' (their heads,
    /// lenses, backplate and bracket) and its control box's; the rest (its pole, its foundation, its crossbuck) shown with any masts.
    private static readonly HashSet<string> GateLooks = new(StringComparer.Ordinal) { "Material.001", "Material.005", "Material.006", "redwhite_tape" };
    private static readonly HashSet<string> FlasherLooks = new(StringComparer.Ordinal)
        { "visor", "inner_visor", "crossing_lamp_housing", "lens", "backplate", "bolt", "Material.030", "Material.031", "bracket" };
    private static readonly HashSet<string> BoxLooks = new(StringComparer.Ordinal) { "Material", "Material.002", "Material.003" };

    /// Whether a crossing's masts show a material of the mast's: its crossbuck, gate and flashers as it says, its control box with
    /// either of those, its pole and foundation always.
    private static bool Shows(RouteObject crossing, string look)
    {
        var flashers = crossing.Flashers is "Facing" or "Both" or "Away";
        if (look == "crossbuck")
            return crossing.MastCrossbuck;
        if (GateLooks.Contains(look))
            return crossing.MastGate;
        if (FlasherLooks.Contains(look))
            return flashers;
        return !BoxLooks.Contains(look) || flashers || crossing.MastGate;
    }

    /// Whether a set of heads (on a cantilever's pole or arm), facing its own -x or +x, is shown for flashers facing as a crossing says
    /// (Crossings.FacingKinds), the heads facing its -x being those facing the traffic coming or not.
    private static bool HeadsShown(string facing, bool minusX, bool minusXFacesTraffic) => facing switch
    {
        "Facing" => minusX == minusXFacesTraffic,
        "Away" => minusX != minusXFacesTraffic,
        "Both" => true,
        _ => false,
    };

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
            // (A dirt road's not painted.)
            if (!layout.Island && layout.Crossing.RoadSurface != "Dirt")
                Paint(layout, ground);
            if (layout.Crossing.Surface != "Asphalt")
                foreach (var track in layout.Tracks)
                    Panels(layout, track, ground);
            Warn(layout, models, corner);
        }

        return (ground.Build(), [.. models.Where(m => m.Value.Count > 0).Select(m => (TextureOf(m.Key), m.Value.Build()!))], layouts);
    }

    // --- The road. ---

    /// The road from end to end (RoadFrom to RoadTo), a row across it every metre (and where it leaves the tracks): its surface from
    /// edge to edge, and its skirts sloping down from its edges; an island's ends sloping down too.
    private static void Road(CrossingLayout layout, Builder b)
    {
        var material = new float2(6f, TrackTextures.SeedOf("Road", Crossings.RoadVariant(layout.Crossing.RoadSurface)));
        var half = layout.HalfWidth;
        // (A row every metre; over the tracks and a little either side, where a slanting track's panels cross the rows, every quarter
        // metre, so the road keeps under them between its rows.)
        var stations = new List<double>();
        var (fine0, fine1) = (layout.PlateauOuterFrom - 2.0, layout.PlateauOuterTo + 2.0);
        for (var s = layout.RoadFrom; s < layout.RoadTo; s += s >= fine0 && s < fine1 ? 0.25 : 1.0)
            stations.Add(s);
        stations.Add(layout.RoadTo);

        double SkirtAt(double s) => s > layout.PlateauOuterFrom - 4.0 && s < layout.PlateauOuterTo + 4.0 ? SkirtNearTracks : Skirt;
        double3 At(double s, double left, double down = 0.0)
        {
            var (x, z) = layout.Point(s, left);
            var l = Math.Clamp(left, -half, half);
            return new double3(x, layout.SurfaceAt(s, l) - layout.UnderRails(s, l, BelowRails) - down, z);
        }

        // (Across it every eighth of its width, so its rows bend over the tracks as they do.)
        var across = new double[9];
        for (var c = 0; c < across.Length; c++)
            across[c] = half - half * 2.0 * c / (across.Length - 1);
        if (layout.Island)
        {
            // (Each end's skirt, sloping out and down 1 in 1.5 as its edges' near the tracks do, round its corners to theirs.)
            const double d = SkirtNearTracks, o = SkirtNearTracks * 1.5;
            foreach (var (s, outward) in (ReadOnlySpan<(double, double)>)[(layout.RoadFrom, -o), (layout.RoadTo, o)])
            {
                double[] edge = [half + o, .. across, -half - o];
                for (var c = 0; c + 1 < edge.Length; c++)
                {
                    var (l0, l1) = (edge[c], edge[c + 1]);
                    var (u0, u1) = (Math.Clamp(l0, -half, half), Math.Clamp(l1, -half, half));
                    var (d0, d1) = (Math.Abs(l0) > half ? d : 0.0, Math.Abs(l1) > half ? d : 0.0);
                    b.Quad(At(s, u0, d0), At(s, u1, d1), At(s + outward, l1, d), At(s + outward, l0, d), Up,
                        new float2((float)s, (float)l0), new float2((float)s, (float)l1), new float2((float)(s + outward), (float)l1),
                        new float2((float)(s + outward), (float)l0), material);
                }
            }
        }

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
    /// and the stop lines across the lanes coming in.
    private static void Paint(CrossingLayout layout, Builder b)
    {
        var (white, yellow) = (PaintOf("White"), PaintOf("Yellow"));
        var half = layout.HalfWidth;
        var lanes = Crossings.LanesOf(layout.Crossing.Width);
        var twoWay = layout.Crossing.Width >= 6.0;
        var (first, last) = (layout.Tracks[0], layout.Tracks[^1]);
        // (Each so far before the nearest rail's middle at either edge, a slanting track's nearer at one.)
        var stopIn = Math.Min(layout.TrackAt(first, half), layout.TrackAt(first, -half)) - StopBefore / Crossings.Sine(layout.Way, first.Way);
        var stopOut = Math.Max(layout.TrackAt(last, half), layout.TrackAt(last, -half)) + StopBefore / Crossings.Sine(layout.Way, last.Way);

        foreach (var (from, to) in (ReadOnlySpan<(double, double)>)[(layout.RoadFrom + 1.0, stopIn), (stopOut, layout.RoadTo - 1.0)])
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
        if (stopIn - StopWidth > layout.RoadFrom)
            Stroke(layout, b, (stopIn - StopWidth * 0.5, -half + EdgeIn), (stopIn - StopWidth * 0.5, twoWay ? -middle : half - EdgeIn), StopWidth, white);
        if (stopOut + StopWidth < layout.RoadTo)
            Stroke(layout, b, (stopOut + StopWidth * 0.5, half - EdgeIn), (stopOut + StopWidth * 0.5, twoWay ? middle : -half + EdgeIn), StopWidth, white);

    }

    // --- The panels. ---

    /// A track's panels where the road crosses it, at its rails' top: between the rails and outside each, as long along the track as
    /// the road's width needs at its angle (and a little), a flangeway's gap inside each rail; concrete in 8 ft panels, timber whole;
    /// strips, timber only StripWidth wide along each side of each rail (the road between them and past them).
    private static void Panels(CrossingLayout layout, CrossingTrack track, Builder b)
    {
        var inStrips = layout.Crossing.Surface == "Strips";
        var timber = inStrips || layout.Crossing.Surface == "Timber";
        var material = new float2(7f, TrackTextures.SeedOf("Crossing", timber ? "Planks025B" : "Concrete015"));
        var centre = layout.Point(track.S, 0.0);
        var along = track.Way;
        var side = JunctionGeometry.LeftOf(along);
        var reach = (layout.HalfWidth + 0.6) / Crossings.Sine(layout.Way, along);
        var field = RailCentre - HeadHalf - Flangeway;
        var outer = RailCentre + HeadHalf + 0.01;
        (double From, double To)[] strips = inStrips
            ? [(-outer - StripWidth, -outer), (-field, -field + StripWidth), (field - StripWidth, field), (outer, outer + StripWidth)]
            : [(-Crossings.PanelReach, -outer), (-field, field), (outer, Crossings.PanelReach)];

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

        // (A textured part (Body|<texture>) with the models, by its texture.)
        void Textured(string name, ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis)
        {
            var words = name.Split('|');
            var texture = words.Length > 1 ? words[1] : "";
            if (!models.TryGetValue(texture, out var builder))
                models[texture] = builder = new Builder(corner);
            builder.Place(shape, foot, xAxis, zAxis, default);
        }

        var mast = Crossings.HasMasts(crossing) ? ModelOf("crossing", true) : null;
        var arm = crossing.Cantilever ? ModelOf(crossing.Width > 9.0 ? "linc_3l" : "linc") : null;
        foreach (var comingBack in (ReadOnlySpan<bool>)[false, true])
        {
            // (Each where the layout stands it (CrossingLayout.DeviceAt: off the road's edge on the traffic's right, moved as the
            // crossing says), at the height there.)
            float3 FootOf(int device)
            {
                var (s, left, _, _) = layout.DeviceAt(device);
                var (x, z) = layout.Point(s, left);
                return new float3((float)(x - corner.X), (float)layout.FootAt(s, left), (float)(z - corner.Z));
            }

            var (_, _, going, right) = layout.DeviceAt(Crossings.DeviceOf(comingBack, false));
            var travel = new float3((float)(layout.Way.X * going), 0f, (float)(layout.Way.Z * going));
            // (Over the road from the traffic's right: towards its left. The road's left is +side.)
            var toRoad = new float3((float)(layout.Left.X * -right), 0f, (float)(layout.Left.Z * -right));

            // (The mast faces +z with the road off its -x (its gate swings over it): +z towards the traffic coming. Each of its
            // materials with the models, by a key of its own (a material sharing an image with one before it, that one's: one texture,
            // one mesh), its binding made from the material; as much of it as its kind shows. Its flashers as they come facing the
            // traffic, or turned half round about the pole (its foot's the model's origin) to face away, or both.)
            if (mast is not null)
            {
                var zAxis = -travel;
                var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
                var foot = FootOf(Crossings.DeviceOf(comingBack, false));
                for (var k = 0; k < mast.Looks.Count; k++)
                {
                    var (shape, look) = mast.Looks[k];
                    if (shape.Positions.Length == 0 || !Shows(crossing, look.Name))
                        continue;
                    var sharing = look.Image is null ? k : mast.Looks.FindIndex(l => ReferenceEquals(l.Look.Image, look.Image));
                    var key = $"crossing#{sharing}";
                    LookOf(key, look);
                    if (!models.TryGetValue(key, out var builder))
                        models[key] = builder = new Builder(corner);
                    var flasher = FlasherLooks.Contains(look.Name);
                    if (!flasher || crossing.Flashers != "Away")
                        builder.Place(shape, foot, xAxis, zAxis, default);
                    if (flasher && crossing.Flashers is "Away" or "Both")
                        builder.Place(shape, foot, -xAxis, -zAxis, default);
                }
            }

            // (Safetran's cantilever, behind the mast (further from the tracks): its road along its x (lights both ways), its arm out
            // along its -z, over the road. A right-handed frame: x the way the traffic goes, or back, as -z must be towards the road.
            // Its heads facing its -x face the traffic coming where its x is the way the traffic goes; its crossbuck if it says, and the
            // heads on its pole and its arm as it says.)
            if (arm is not null)
            {
                var zAxis = -toRoad;
                var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
                var foot = FootOf(Crossings.DeviceOf(comingBack, true));
                var minusXFacesTraffic = xAxis.X * travel.X + xAxis.Z * travel.Z > 0f;
                foreach (var (name, shape) in arm.Parts)
                {
                    var kind = name.Split('|')[0];
                    var shown = kind switch
                    {
                        "Body" => true,
                        "Crossbuck" => crossing.CantileverCrossbuck,
                        "PoleHeads-x" or "PoleHeads+x" => HeadsShown(crossing.PoleFlashers, kind.EndsWith("-x", StringComparison.Ordinal), minusXFacesTraffic),
                        "ArmHeads-x" or "ArmHeads+x" => HeadsShown(crossing.ArmFlashers, kind.EndsWith("-x", StringComparison.Ordinal), minusXFacesTraffic),
                        _ => false,
                    };
                    if (shown && shape.Positions.Length > 0)
                        Textured(name, shape, foot, xAxis, zAxis);
                }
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
