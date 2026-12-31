using Brutal.StbApi;
using Brutal.VulkanApi;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;
using RailWerkz.Core.Time;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's grade crossings drawn (Crossings.Lay's layouts): a tile's at a time, built again only where one in it has changed.
///
///   Its road: asphalt (the Road textures) from end to end, level with the rails over the tracks, eased to the ground at its ends,
///   crowned once clear of the tracks, its edges sloping down to the ground; painted on it (the road's worn lines: RoadSection's), its
///   edge lines, its centre line each side of the tracks (the road's laid on from that end's, or its preset's), a four-lane road's lane
///   lines, and a stop line before the tracks each way in.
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
/// models (Draw), and they cast shadows (DrawCasters). What moves or lights as a crossing's warning has it (WarningOf: Sim's
/// CrossingCircuits) is kept apart for each crossing: its flashers' lenses, each lens its lamp's (the two of a set flash in turn,
/// model.frag), and its gates' arm assemblies, swung about their shaft (rebuilt every frame they swing, before anything's drawn, drawn
/// the frame after; into the shadows with what moves: DrawSwinging).
public sealed class CrossingMeshes : IDisposable
{
    /// How far from the camera they're drawn (metres).
    private const float DrawReach = 2500f;

    /// A stop line's width (metres); the rest of the paint's as RoadSection measures it.
    internal const double StopWidth = 0.6;

    /// Where a stop line stands before the nearest rail (15 ft, as the MUTCD has it).
    private const double StopBefore = 4.6;

    /// How far the road lies under the rails' top over the tracks, and the panels.
    private const double BelowRails = 0.012, PanelUnder = 0.004;

    /// A road's skirt: how far its edges slope down to the ground clear of the tracks, and near them (over the ballast's shoulders).
    internal const double Skirt = 0.35;
    private const double SkirtNearTracks = 0.9;

    /// A track's rails (the track's: TrackMesh's), the flangeway's gap inside each, a panel's depth and an 8 ft panel's length.
    private const double RailCentre = 0.7548, HeadHalf = 0.0373, Flangeway = 0.0635, PanelDepth = 0.25, PanelLength = 2.44;

    /// How wide a strip of timber along a rail is (Strips: a 12 in timber's).
    private const double StripWidth = 0.3;

    /// About how wide a timber panel's boards are (10 in timbers').
    private const double BoardWidth = 0.254;

    /// A model: its parts by node name (the cantilevers'), or its meshes by material, each with its look (the mast's).
    private sealed record Model(Dictionary<string, ModelFile.Shape> Parts, List<(ModelFile.Shape Shape, ModelFile.Look Look)> Looks);

    /// The mast's materials that are its gate's (its arm, its tape, its counterweight and its mechanism), its flashers' (their heads,
    /// lenses, backplate and bracket) and its control box's; the rest (its pole, its foundation, its crossbuck) shown with any masts.
    private static readonly HashSet<string> GateLooks = new(StringComparer.Ordinal) { "Material.001", "Material.005", "Material.006", "redwhite_tape" };

    /// The gate's arm assembly, which swings as one: its arm, its tape and the clamp that holds it (all of those materials), and the L
    /// shaped plates either side of the mechanism from the clamp down round the main shaft's hub (its mechanism's faces with every
    /// corner above AssemblyFrom; the rest, the housing, stays put: the back plate runs on down into it, fanned from a corner down there,
    /// so a face reaching below is the housing's). And the mast's lenses.
    private static readonly HashSet<string> ArmLooks = new(StringComparer.Ordinal) { "Material.005", "Material.006", "redwhite_tape" };
    private const string Mechanism = "Material.001", LensLook = "Material.031";

    /// Where the gate's main shaft is in the mast's frame (its hub, the bolt circle on the mechanism's side plates: x, y; the shaft runs
    /// along z), and how high a face of its mechanism has to lie wholly to swing with the arm (just under the hub's disc). The arm's
    /// modelled up, on the mast's -x; a turn about +z brings it down over the road.
    private static readonly float3 Shaft = new(0.1966f, 1.368f, 0f), ShaftAxis = new(0f, 0f, 1f);
    private const float AssemblyFrom = 1.206f;

    /// What of a cantilever's heads is a lamp's lens (its model's Point|a.redN, at the lens's middle): faces turned out the way its head
    /// faces (the share of their facing that way), at most so far in front of the lamp or behind it, and so far out from it across the
    /// way it faces (metres); and, as its rim's faces lie right by its edge, on the same patch of the texture as its middle's (LensSeed out:
    /// that patch's middle, and as far out on it as they reach, LensPatch times over). Its rims, its visor and the backs of the heads behind
    /// it aren't.
    private const float LensFacing = 0.9f, LensAhead = 0.03f, LensBehind = 0.05f, LensRadius = 0.2f, LensSeed = 0.15f, LensPatch = 1.25f;

    /// How often a crossing's flashers flash, each lamp (a minute: the standard's 45).
    private const double FlashesAMinute = 45.0;

    /// A crossing's warning: whether its flashers flash and how far down its gates are (0 up, 1 down); none, off with its gates up.
    public Func<int, (bool Lit, double Gates)>? WarningOf { get; set; }

    /// A crossing's parts that move or light as its warning has it: its lenses (each texture's), and its gates' arms.
    private sealed class Working(int crossing)
    {
        public int Crossing { get; } = crossing;
        public List<(KeptTexture Texture, Mesh Mesh)> Lenses { get; } = [];
        public List<Arm> Arms { get; } = [];

        /// Its flashers' lenses, for their lights from far off (Lamps): each one's middle (the route's metres), the way it faces, and which
        /// of its set's two lamps it is.
        public List<(double X, double Y, double Z, float3 Facing, int Lamp)> Lights { get; } = [];
    }

    /// A piece of a gate's arm assembly: its model's shape (the mast's own frame; it swings about the Shaft), where its mast stands and
    /// turns (in its tile: corner), and its mesh as built at an angle (and one built for a new angle, drawn next frame).
    private sealed class Arm(KeptTexture texture, ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis, (double X, double Z) corner)
    {
        public KeptTexture Texture { get; } = texture;
        public ModelFile.Shape Shape { get; } = shape;
        public float3 Foot { get; } = foot;
        public float3 XAxis { get; } = xAxis;
        public float3 ZAxis { get; } = zAxis;
        public (double X, double Z) Corner { get; } = corner;
        public double Angle = double.NaN, NextAngle;
        public Mesh? Mesh, Next;
    }

    /// A tile's: its ground (road, panels, paint), its masts and cantilevers by texture, the crossings they were built from, and their
    /// parts that move or light.
    private sealed record Built(Mesh? Ground, List<(KeptTexture Texture, Mesh Mesh)> Models, List<(CrossingLayout Layout, CentreLine FromEnd, CentreLine ToEnd)> Layouts,
        List<Working> Working);
    private static readonly HashSet<string> FlasherLooks = new(StringComparer.Ordinal)
        { "visor", "inner_visor", "crossing_lamp_housing", "lens", "backplate", "bolt", "Material.030", "Material.031", "bracket" };
    private static readonly HashSet<string> BoxLooks = new(StringComparer.Ordinal) { "Material", "Material.002", "Material.003" };

    /// The control box's (its look's, BoxLooks' first): its door's face (the mast's x: it faces +x), and how high its builder's plate is
    /// on it (over its handle).
    private const string BoxDoorLook = "Material";
    private const float BoxDoorX = 0.6853f, BoxPlateHeight = 1.55f;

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
    private readonly KeptTextures<string> _textures = new("Crossings textures", StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<Tile, Built> _tiles = [];

    /// Counts the times what's drawn changed (for the shadows' kept layers).
    public int Version { get; private set; }

    /// The tiles' edges of asphalt with no curb, by the cell of the ground they're in (RoadLips): another for a tile each time it's built.
    public Dictionary<Tile, Dictionary<(int I, int J), LipPiece[]>> Lips { get; } = [];

    /// The crossings laid out in the tiles built (each road's piece over the tracks, as drawn).
    public IEnumerable<CrossingLayout> Layouts => _tiles.Values.SelectMany(b => b.Layouts.Select(l => l.Layout));

    /// A model, read the first time it's wanted (none if there's no such file, or it won't read): its parts by node name, or (looks)
    /// its meshes by material.
    private Model? ModelOf(string file, bool looks = false)
    {
        if (_models.TryGetValue(file, out var known))
            return known;
        Model? model = null;
        // (A crossing's house is the signals': theirs.)
        var path = ContentPath.Get($"Meshes/Crossings/{file}.glb");
        if (!File.Exists(path) && File.Exists(ContentPath.Get($"Meshes/Signals/{file}.glb")))
            path = ContentPath.Get($"Meshes/Signals/{file}.glb");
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

    /// A texture by its file name (white where there's none, or it won't load), read in the background the first time it's wanted.
    private KeptTexture TextureOf(string name) => _textures.Of(name, () =>
    {
        var path = ContentPath.Get($"Meshes/Crossings/Textures/{name}");
        if (!File.Exists(path) && File.Exists(ContentPath.Get($"Meshes/Signals/Textures/{name}")))
            path = ContentPath.Get($"Meshes/Signals/Textures/{name}");
        return name.Length > 0 && File.Exists(path) ? ModelMaps.Painted(path) : ModelMaps.White;
    });

    /// A model's material's texture, by a name of its own: its image (sRGB), or (none) its colour; read in the background the first time
    /// it's wanted. An image painted again in Substance Painter (Textures/<its image's name>.png, with its _Normal and _AoRoughMetal
    /// maps) is drawn from there, with its maps.
    private KeptTexture LookOf(string key, ModelFile.Look look) => _textures.Of(key, () =>
        look.ImageName is { Length: > 0 } named && ContentPath.Get($"Meshes/Crossings/Textures/{named}.png") is var path && File.Exists(path)
            ? ModelMaps.Painted(path)
            : new ModelMaps.Maps(key, ModelTextures.Decode(look, "Crossings")));

    /// The crossings to draw in the tiles given (only), in place of those there before (each filed under its crossing's tile), each with
    /// the centre line painted from its road's From end to the tracks and from them to its To end (as the crossing's Way runs).
    public void Set(IEnumerable<(CrossingLayout Layout, CentreLine FromEnd, CentreLine ToEnd)> crossings, IReadOnlySet<Tile> only)
    {
        var byTile = crossings.GroupBy(c => c.Layout.Crossing.Tile).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Layout.Crossing.Id).ToList());
        foreach (var tile in _tiles.Keys.Where(t => only.Contains(t) && !byTile.ContainsKey(t)).ToList())
        {
            Free(_tiles[tile]);
            _tiles.Remove(tile);
            Lips.Remove(tile);
            Version++;
        }

        foreach (var (tile, here) in byTile)
        {
            if (_tiles.TryGetValue(tile, out var was) && was.Layouts.SequenceEqual(here))
                continue;
            if (was is not null)
                Free(was);
            _tiles[tile] = Build(tile, here);
            Version++;
        }
    }

    /// Once a frame: the textures read in the background taken in (what they're on drawn from then), and those no tile's used for a while
    /// let go.
    public void TakeIn() => _textures.TakeIn(() => _tiles.Values.SelectMany(b => b.Models.Select(m => m.Texture)
        .Concat(b.Working.SelectMany(w => w.Lenses.Select(l => l.Texture).Concat(w.Arms.Select(a => a.Texture))))));

    private static void Free(Built built)
    {
        built.Ground?.Dispose();
        foreach (var (_, mesh) in built.Models)
            mesh.Dispose();
        foreach (var working in built.Working)
        {
            foreach (var (_, mesh) in working.Lenses)
                mesh.Dispose();
            foreach (var arm in working.Arms)
            {
                arm.Mesh?.Dispose();
                arm.Next?.Dispose();
            }
        }
    }

    /// A tile's crossings built (metres from its south-west corner).
    private Built Build(Tile tile, List<(CrossingLayout Layout, CentreLine FromEnd, CentreLine ToEnd)> crossings)
    {
        var corner = (X: tile.I * Tiles.Size, Z: -tile.J * Tiles.Size);
        var ground = new MeshBuilder(corner);
        var models = new Dictionary<string, MeshBuilder>(StringComparer.OrdinalIgnoreCase);
        var working = new List<Working>();
        foreach (var (layout, fromEnd, toEnd) in crossings)
        {
            Road(layout, ground);
            // (An unpaved road's not painted.)
            if (!layout.Island && !Crossings.Unpaved(layout.Crossing.RoadSurface))
                Paint(layout, ground, fromEnd, toEnd);
            for (var k = 0; k < layout.Tracks.Length; k++)
                if (Crossings.PadOf(layout.Crossing, k) is var pad && pad != "Asphalt")
                    Panels(layout, layout.Tracks[k], pad, k, ground);
            var parts = new Working(layout.Crossing.Id);
            var lenses = new Dictionary<string, MeshBuilder>(StringComparer.OrdinalIgnoreCase);
            Warn(layout, models, lenses, parts, corner);
            parts.Lenses.AddRange(lenses.Where(m => m.Value.Count > 0).Select(m => (TextureOf(m.Key), m.Value.Build()!)));
            if (parts.Lenses.Count > 0 || parts.Arms.Count > 0)
                working.Add(parts);
        }

        Lips[tile] = LipPiece.Filed(ground.Lips);
        return new Built(ground.Build(), [.. models.Where(m => m.Value.Count > 0).Select(m => (TextureOf(m.Key), m.Value.Build()!))], crossings, working);
    }

    // --- The road. ---

    /// The road from end to end (RoadFrom to RoadTo), a row across it every metre (and where it leaves the tracks): its surface from
    /// edge to edge, and its skirts sloping down from its edges; an island's ends sloping down too.
    private static void Road(CrossingLayout layout, MeshBuilder b)
    {
        var material = new float2(Crossings.RoadCode(layout.Crossing.RoadSurface), Crossings.RoadSeed(layout.Crossing.Id)
            + (RoadSection.Of(layout.Crossing.Preset) is { Turn: 0.0 } section ? Crossings.Laid(layout.Crossing.RoadSurface, section.Lane, Crossings.WearOf(layout.Crossing))
                : Crossings.IsAsphalt(layout.Crossing.RoadSurface) ? Crossings.Laid(layout.Crossing.RoadSurface, 0.0, Crossings.WearOf(layout.Crossing)) : 0f));
        var half = layout.HalfWidth;
        // (A row every metre; over the tracks and a little either side, where a slanting track's panels cross the rows, every quarter
        // metre, so the road keeps under them between its rows.)
        var stations = new List<double>();
        var (fine0, fine1) = (layout.PlateauOuterFrom - 2.0, layout.PlateauOuterTo + 2.0);
        for (var s = layout.RoadFrom; s < layout.RoadTo; s += s >= fine0 && s < fine1 ? 0.25 : 1.0)
            stations.Add(s);
        stations.Add(layout.RoadTo);

        double SkirtAt(double s) => s > layout.PlateauOuterFrom - 4.0 && s < layout.PlateauOuterTo + 4.0 ? SkirtNearTracks : Skirt;
        var asphalt = Crossings.IsAsphalt(layout.Crossing.RoadSurface);
        double SkirtOut(double s) => asphalt && SkirtAt(s) == Skirt ? 0.12 : 1.5;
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
                    b.Quad(At(s, u0, d0), At(s, u1, d1), At(s + outward, l1, d), At(s + outward, l0, d), MeshBuilder.Up,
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
                b.Quad(At(s0, across[c]), At(s1, across[c]), At(s1, across[c + 1]), At(s0, across[c + 1]), MeshBuilder.Up,
                    new float2((float)s0, (float)across[c]), new float2((float)s1, (float)across[c]), new float2((float)s1, (float)across[c + 1]),
                    new float2((float)s0, (float)across[c + 1]), Crossings.ByEdge(material, half - Math.Abs(across[c])), Crossings.ByEdge(material, half - Math.Abs(across[c + 1])));

            // (Each edge's skirt, sloping out and down 1 in 1.5.)
            foreach (var side in (ReadOnlySpan<double>)[1.0, -1.0])
            {
                var (d0, d1) = (SkirtAt(s0), SkirtAt(s1));
                var edge = side * half;
                var (o0, o1) = (side * (half + d0 * SkirtOut(s0)), side * (half + d1 * SkirtOut(s1)));
                b.Quad(At(s0, edge), At(s1, edge), At(s1, o1, d1), At(s0, o0, d0), MeshBuilder.Up,
                    new float2((float)s0, (float)edge), new float2((float)s1, (float)edge), new float2((float)s1, (float)o1), new float2((float)s0, (float)o0),
                    Crossings.ByEdge(material, 0.0));
                // (Its broken lip, where the ground's up by it: RoadLips.)
                if (asphalt && !layout.Island)
                {
                    (double X, double Z) Off(double s) => (layout.Point(s, edge), layout.Point(s, edge + side)) is var (on, off) ? (off.X - on.X, off.Z - on.Z) : default;
                    var way = new float2(0f, (float)side);
                    b.Lips.Add(new LipPiece(At(s0, edge), At(s1, edge), Off(s0), Off(s1), new float2((float)s0, (float)edge), new float2((float)s1, (float)edge), way, way, material));
                }
            }
        }
    }

    // --- The paint. ---

    /// A stroke of paint on the road from one place on it to another (along, left of its middle), so wide: its texture along it in
    /// metres and across it from its left edge to its right, as a road's lines have it.
    private static void Stroke(CrossingLayout layout, MeshBuilder b, (double S, double L) p, (double S, double L) q, double width, float2 material)
    {
        var (ds, dl) = (q.S - p.S, q.L - p.L);
        var length = Math.Sqrt(ds * ds + dl * dl);
        if (length < 1e-6)
            return;
        var (ns, nl) = (-dl / length * width * 0.5, ds / length * width * 0.5);
        double3 At(double s, double l)
        {
            var (x, z) = layout.Point(s, l);
            return new double3(x, layout.SurfaceAt(s, Math.Clamp(l, -layout.HalfWidth, layout.HalfWidth)) + RoadSection.PaintLift, z);
        }

        // (Long strokes in pieces of a metre or so, so they follow the road's ease.)
        var pieces = Math.Max(1, (int)Math.Ceiling(length));
        for (var k = 0; k < pieces; k++)
        {
            var (u0, u1) = (k / (double)pieces, (k + 1) / (double)pieces);
            var (a, c) = ((S: p.S + ds * u0, L: p.L + dl * u0), (S: p.S + ds * u1, L: p.L + dl * u1));
            var (along0, along1) = ((float)(u0 * length), (float)(u1 * length));
            var (left, right) = (At(a.S + ns, a.L + nl), At(a.S - ns, a.L - nl));
            b.Quad(left, At(c.S + ns, c.L + nl), At(c.S - ns, c.L - nl), right, MeshBuilder.Up,
                new float2(along0, 0f), new float2(along1, 0f), new float2(along1, 1f), new float2(along0, 1f),
                width == RoadSection.LineWidth ? RoadSection.Across(material, left.X - right.X, left.Z - right.Z) : material);
        }
    }

    /// The road's paint: its edge lines, its centre line (fromEnd from its From end to the tracks, toEnd from them to its To end) and a
    /// four-lane road's dashed lane lines, from its ends to the stop lines, and the stop lines across the lanes coming in; its edge and
    /// lane lines as its preset paints them (RoadSection: where a road of it laid on from its end paints them).
    private static void Paint(CrossingLayout layout, MeshBuilder b, CentreLine fromEnd, CentreLine toEnd)
    {
        var section = RoadSection.Of(layout.Crossing.Preset);
        if (!section.EdgeLines && fromEnd == CentreLine.None && toEnd == CentreLine.None)
            return;
        // (Each line its own worn stripe of the paint's texture.)
        var (lines, wear) = (0, Crossings.WearOf(layout.Crossing));
        float2 White() => RoadSection.LineMaterial(false, layout.Crossing.Id * 7 + lines++, wear);
        float2 Yellow() => RoadSection.LineMaterial(true, layout.Crossing.Id * 7 + lines++, wear);
        var half = layout.HalfWidth;
        var edge = section.EdgeLine;
        var (first, last) = (layout.Tracks[0], layout.Tracks[^1]);
        // (Each so far before the nearest rail's middle at either edge, a slanting track's nearer at one.)
        var stopIn = Math.Min(layout.TrackAt(first, half), layout.TrackAt(first, -half)) - StopBefore / Crossings.Sine(layout.Way, first.Way);
        var stopOut = Math.Max(layout.TrackAt(last, half), layout.TrackAt(last, -half)) + StopBefore / Crossings.Sine(layout.Way, last.Way);

        // (Each way in from its road's very end, so a road laid on from it carries its lines straight on.)
        // (A dashed line's dashes from where it starts.)
        void Dashed(double from, double to, double left, float2 material)
        {
            for (var s = from; s < to; s += RoadSection.Dash + RoadSection.Gap)
                Stroke(layout, b, (s, left), (Math.Min(s + RoadSection.Dash, to), left), RoadSection.LineWidth, material);
        }

        foreach (var (from, to, centre) in (ReadOnlySpan<(double, double, CentreLine)>)[(layout.RoadFrom, stopIn, fromEnd), (stopOut, layout.RoadTo, toEnd)])
        {
            if (to - from < 1.0)
                continue;
            if (section.EdgeLines)
            {
                Stroke(layout, b, (from, edge), (to, edge), RoadSection.LineWidth, White());
                Stroke(layout, b, (from, -edge), (to, -edge), RoadSection.LineWidth, White());
            }

            foreach (var (left, dashed) in RoadSection.CentreLines(centre))
                if (dashed)
                    Dashed(from, to, left, Yellow());
                else
                    Stroke(layout, b, (from, left), (to, left), RoadSection.LineWidth, Yellow());

            for (var lane = 1; lane < section.LanesEach; lane++)
                foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                    Dashed(from, to, sign * (section.InnerShoulder + lane * section.Lane), White());

            // (A turning lane's down its middle: solid on the traffic's side, dashed on its own.)
            if (section.Turn > 0.0)
                foreach (var sign in (ReadOnlySpan<double>)[1.0, -1.0])
                {
                    var (solid, dashed) = (sign * (section.InnerShoulder + RoadSection.DoubleOffset), sign * (section.InnerShoulder - RoadSection.DoubleOffset));
                    Stroke(layout, b, (from, solid), (to, solid), RoadSection.LineWidth, Yellow());
                    Dashed(from, to, dashed, Yellow());
                }
        }

        // (Coming in from the road's start the traffic keeps to its right: the road's right, its negative side; from its end, its left.
        // A road with a centre line stopped at it, one without across its whole width.)
        var middle = section.InnerShoulder + RoadSection.DoubleOffset + RoadSection.LineWidth * 0.5;
        var turns = section.Turn > 0.0;
        if (stopIn - StopWidth > layout.RoadFrom)
            Stroke(layout, b, (stopIn - StopWidth * 0.5, -edge), (stopIn - StopWidth * 0.5, turns || fromEnd != CentreLine.None ? -middle : edge), StopWidth, White());
        if (stopOut + StopWidth < layout.RoadTo)
            Stroke(layout, b, (stopOut + StopWidth * 0.5, edge), (stopOut + StopWidth * 0.5, turns || toEnd != CentreLine.None ? middle : -edge), StopWidth, White());
    }

    // --- The panels. ---

    /// A track's panels where the road crosses it, at its rails' top: between the rails and outside each, as long along the track as
    /// the road's width needs at its angle (and a little), a flangeway's gap inside each rail; concrete in 8 ft panels, timber whole;
    /// strips, timber only StripWidth wide along each side of each rail (the road between them and past them). Which: pad (Crossings.PadOf),
    /// the track's number along the road index. Each panel's texture from its own first corner, with a number of its own (track.frag's
    /// crossingPanel): concrete's its length, timber's how wide its boards are, a whole number of them to a panel.
    private static void Panels(CrossingLayout layout, CrossingTrack track, string pad, int index, MeshBuilder b)
    {
        var inStrips = pad == "Strips";
        var timber = inStrips || pad == "Timber";
        var code = MaterialLibrary.Code(7, MaterialLibrary.Look(timber ? "Crossing.Timber" : "Crossing.Concrete"));
        var panel = 0;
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
                var (long_, wide) = ((float)(a1 - a0), (float)(c1 - c0));
                var laid = timber ? 1000f + MathF.Floor(wide / Math.Max(1, (int)Math.Round(wide / BoardWidth)) * 1000f + 0.5f) : MathF.Round(long_ * 100f);
                var material = new float2(code, laid + 0.02f + 0.96f * Crossings.RoadSeed((layout.Crossing.Id % 1000003) * 31 + index * 7 + panel++));
                b.Quad(At(a0, c0), At(a1, c0), At(a1, c1), At(a0, c1), MeshBuilder.Up,
                    new float2(0f, 0f), new float2(long_, 0f), new float2(long_, wide), new float2(0f, wide), material);
                const double d = PanelDepth;
                b.Quad(At(a0, c0), At(a1, c0), At(a1, c0, d), At(a0, c0, d), new double3(-side.X, 0.0, -side.Z),
                    new float2(0f, 0f), new float2(long_, 0f), new float2(long_, (float)d), new float2(0f, (float)d), material);
                b.Quad(At(a0, c1), At(a1, c1), At(a1, c1, d), At(a0, c1, d), new double3(side.X, 0.0, side.Z),
                    new float2(0f, 0f), new float2(long_, 0f), new float2(long_, (float)d), new float2(0f, (float)d), material);
                b.Quad(At(a0, c0), At(a0, c1), At(a0, c1, d), At(a0, c0, d), new double3(-along.X, 0.0, -along.Z),
                    new float2(0f, 0f), new float2(wide, 0f), new float2(wide, (float)d), new float2(0f, (float)d), material);
                b.Quad(At(a1, c0), At(a1, c1), At(a1, c1, d), At(a1, c0, d), new double3(along.X, 0.0, along.Z),
                    new float2(0f, 0f), new float2(wide, 0f), new float2(wide, (float)d), new float2(0f, (float)d), material);
            }
    }

    // --- What warns of it. ---

    /// Its masts or cantilevers, one each way in: on the right of the traffic coming (its left, swapped), off the road's edge, as far
    /// back from the nearest rail as a gate needs, facing the traffic.
    private void Warn(CrossingLayout layout, Dictionary<string, MeshBuilder> models, Dictionary<string, MeshBuilder> lenses, Working working, (double X, double Z) corner)
    {
        var crossing = layout.Crossing;
        MeshBuilder Into(Dictionary<string, MeshBuilder> builders, string key) => builders.TryGetValue(key, out var b) ? b : builders[key] = new MeshBuilder(corner);

        static bool Near(float3 off, float reach) => off.X * off.X + off.Y * off.Y + off.Z * off.Z < reach * reach;

        // (A lens's light from far off: its middle and the way it faces, in its model's axes.)
        void Light(float3 at, float3 facing, int lamp, float3 foot, float3 xAxis, float3 zAxis)
        {
            var (p, way) = (foot + xAxis * at.X + new float3(0f, at.Y, 0f) + zAxis * at.Z, xAxis * facing.X + zAxis * facing.Z);
            working.Lights.Add((corner.X + p.X, p.Y, corner.Z + p.Z, way, lamp));
        }

        // (A textured part (Body|<texture>) with the models, by its texture; its faces at a lamp (lamps: the model's) with the lenses,
        // each its lamp's.)
        void Textured(string name, ModelFile.Shape shape, float3 foot, float3 xAxis, float3 zAxis, List<(float3 At, int Lamp, float3 Facing)> lamps)
        {
            var words = name.Split('|');
            var texture = words.Length > 1 ? words[1] : "";
            if (lamps.Count == 0)
            {
                Into(models, texture).Place(shape, foot, xAxis, zAxis, default);
                return;
            }

            foreach (var (part, lamp) in ByLamp(shape, lamps))
            {
                Into(lamp == 0 ? models : lenses, texture).Place(part, foot, xAxis, zAxis, new float2(0f, lamp));
                // (Every head's lens of the lamp's in the one part: those of its lamps with faces there.)
                foreach (var its in lamps.Where(l => l.Lamp == lamp && part.Indices.Any(i => Near(part.Positions[i] - l.At, LensRadius * 1.5f)
                             && part.Normals[i].X * l.Facing.X + part.Normals[i].Z * l.Facing.Z > 0f)))
                    Light(its.At, its.Facing, lamp, foot, xAxis, zAxis);
            }
        }

        // (A builder's plate (SignalMeshes.Plate's, its models the signals'), its face at a place, facing the way given.)
        void Plate(int number, float3 face, float3 facing)
        {
            if (ModelOf("builder_plate") is not { } plate)
                return;
            var across = new float3(facing.Z, 0f, -facing.X);
            var origin = face - facing * (SignalMeshes.PlateThick - SignalMeshes.PlateProud);
            foreach (var (name, shape) in plate.Parts)
                Textured(name, shape, origin, across, facing, []);
            var k = 0;
            foreach (var digit in SignalMeshes.DigitsOf(number))
            {
                if (ModelOf($"builder_digit_{digit}") is { } cell)
                    foreach (var (name, shape) in cell.Parts)
                        Textured(name, shape, origin + across * ((k - SignalMeshes.PlateDigits / 2) * SignalMeshes.PlateDigit), across, facing, []);
                k++;
            }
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
                    var texture = LookOf(key, look);
                    if (ArmLooks.Contains(look.Name))
                    {
                        working.Arms.Add(new Arm(texture, shape, foot, xAxis, zAxis, corner));
                        continue;
                    }

                    // (The mechanism's L plates swing with the arm; its housing stays.)
                    var placed = shape;
                    if (look.Name == Mechanism)
                    {
                        var (swinging, still) = Split(shape, (a, b, c) => MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) > AssemblyFrom);
                        if (swinging.Indices.Length > 0)
                            working.Arms.Add(new Arm(texture, swinging, foot, xAxis, zAxis, corner));
                        placed = still;
                    }

                    // (Its lenses each their lamp's: the two either side of the pole, flashing in turn.)
                    var flasher = FlasherLooks.Contains(look.Name);
                    void Put(float3 x, float3 z)
                    {
                        if (look.Name != LensLook)
                            Into(models, key).Place(placed, foot, x, z, default);
                        else
                            foreach (var (part, lamp) in MastLenses(placed))
                            {
                                Into(lenses, key).Place(part, foot, x, z, new float2(0f, lamp));
                                Light(part.Indices.Aggregate(default(float3), (sum, i) => sum + part.Positions[i]) / part.Indices.Length, new float3(0f, 0f, 1f), lamp, foot, x, z);
                            }
                    }

                    if (!flasher || crossing.Flashers != "Away")
                        Put(xAxis, zAxis);
                    if (flasher && crossing.Flashers is "Away" or "Both")
                        Put(-xAxis, -zAxis);
                }

                // (Its builder's plate, numbered the crossing's id, on its control box's door (its +x face), where it has the box.)
                if (Shows(crossing, BoxDoorLook))
                    Plate(crossing.Id, foot + xAxis * BoxDoorX + new float3(0f, BoxPlateHeight, 0f), xAxis);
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
                        // (A crossarm and its hangers only with flashers on it.)
                        "PoleMounts" => crossing.PoleFlashers is "Facing" or "Both" or "Away",
                        "ArmMounts" => crossing.ArmFlashers is "Facing" or "Both" or "Away",
                        "PoleHeads-x" or "PoleHeads+x" => HeadsShown(crossing.PoleFlashers, kind.EndsWith("-x", StringComparison.Ordinal), minusXFacesTraffic),
                        "ArmHeads-x" or "ArmHeads+x" => HeadsShown(crossing.ArmFlashers, kind.EndsWith("-x", StringComparison.Ordinal), minusXFacesTraffic),
                        _ => false,
                    };
                    if (shown && shape.Positions.Length > 0)
                        Textured(name, shape, foot, xAxis, zAxis, name.EndsWith("safetranlight.png", StringComparison.Ordinal) ? LampsOf(crossing.Width > 9.0 ? "linc_3l" : "linc") : []);
                }
            }
        }

        // (Its house (Crossings.HouseDevice) on the ground there, its door (+z) towards the road.)
        if (crossing.House.Length > 0 && ModelOf(crossing.House) is { } house)
        {
            var (s, left, _, side) = layout.DeviceAt(Crossings.HouseDevice);
            var (x, z) = layout.Point(s, left);
            var foot = new float3((float)(x - corner.X), (float)layout.HouseGround, (float)(z - corner.Z));
            var zAxis = new float3((float)(layout.Left.X * -side), 0f, (float)(layout.Left.Z * -side));
            var xAxis = new float3(zAxis.Z, 0f, -zAxis.X);
            foreach (var (name, shape) in house.Parts)
                if (shape.Positions.Length > 0)
                    Textured(name, shape, foot, xAxis, zAxis, []);
        }
    }

    /// A model's faces split by the lamp each is a lens of (as LensFacing and the rest have it; 0 none).
    private static IEnumerable<(ModelFile.Shape Part, int Lamp)> ByLamp(ModelFile.Shape shape, List<(float3 At, int Lamp, float3 Facing)> lamps)
    {
        static float Dot(float3 u, float3 v) => u.X * v.X + u.Y * v.Y + u.Z * v.Z;
        var count = shape.Indices.Length / 3;
        var centres = new float3[count];
        var normals = new float3[count];
        var uvs = new float2[count];
        for (var f = 0; f < count; f++)
        {
            var (i, j, l) = (shape.Indices[f * 3], shape.Indices[f * 3 + 1], shape.Indices[f * 3 + 2]);
            centres[f] = (shape.Positions[i] + shape.Positions[j] + shape.Positions[l]) * (1f / 3f);
            var normal = shape.Normals[i] + shape.Normals[j] + shape.Normals[l];
            normals[f] = normal * (1f / MathF.Max(MathF.Sqrt(Dot(normal, normal)), 1e-6f));
            uvs[f] = (shape.Uvs[i] + shape.Uvs[j] + shape.Uvs[l]) * (1f / 3f);
        }

        // (Each lamp's faces near enough, and the patch of the texture its middle's faces are on.)
        var near = lamps.Select(lamp =>
        {
            var (at, _, facing) = lamp;
            var picked = new List<(int Face, float Out)>();
            for (var f = 0; f < count; f++)
            {
                var d = centres[f] - at;
                var ahead = Dot(d, facing);
                var out_ = MathF.Sqrt(MathF.Max(Dot(d, d) - ahead * ahead, 0f));
                if (Dot(normals[f], facing) >= LensFacing && ahead <= LensAhead && ahead >= -LensBehind && out_ <= LensRadius)
                    picked.Add((f, out_));
            }

            var seeds = picked.Where(p => p.Out <= LensSeed).Select(p => uvs[p.Face]).ToList();
            var middle = seeds.Count == 0 ? default : new float2(seeds.Average(u => u.X), seeds.Average(u => u.Y));
            var reach = seeds.Count == 0 ? 0f : seeds.Max(u => MathF.Sqrt((u.X - middle.X) * (u.X - middle.X) + (u.Y - middle.Y) * (u.Y - middle.Y))) * LensPatch;
            return picked.Where(p => MathF.Sqrt((uvs[p.Face].X - middle.X) * (uvs[p.Face].X - middle.X) + (uvs[p.Face].Y - middle.Y) * (uvs[p.Face].Y - middle.Y)) <= reach)
                .Select(p => p.Face).ToHashSet();
        }).ToList();

        var faces = new Dictionary<int, List<uint>>();
        for (var f = 0; f < count; f++)
        {
            var k = f * 3;
            var lamp = 0;
            for (var n = 0; n < lamps.Count; n++)
                if (near[n].Contains(f))
                    lamp = lamps[n].Lamp;

            if (!faces.TryGetValue(lamp, out var list))
                faces[lamp] = list = [];
            list.AddRange([shape.Indices[k], shape.Indices[k + 1], shape.Indices[k + 2]]);
        }

        return faces.Select(f => (shape with { Indices = [.. f.Value] }, f.Key));
    }

    /// The mast's lenses split into the two lamps, either side of the pole: along the way they're furthest apart, below their middle
    /// lamp 1, above it lamp 2.
    private static IEnumerable<(ModelFile.Shape Part, int Lamp)> MastLenses(ModelFile.Shape lens)
    {
        if (lens.Positions.Length == 0)
            return [];
        var (minX, maxX) = (lens.Positions.Min(p => p.X), lens.Positions.Max(p => p.X));
        var (minZ, maxZ) = (lens.Positions.Min(p => p.Z), lens.Positions.Max(p => p.Z));
        var acrossX = maxX - minX >= maxZ - minZ;
        var middle = acrossX ? (minX + maxX) * 0.5f : (minZ + maxZ) * 0.5f;
        var lamps = new List<(float3, int)>();
        // (A lamp at each half's middle, reaching all of it: the faces nearest each.)
        foreach (var side in (ReadOnlySpan<int>)[1, 2])
        {
            var half = lens.Positions.Where(p => (acrossX ? p.X : p.Z) < middle == (side == 1)).ToArray();
            if (half.Length > 0)
                lamps.Add((new float3(half.Average(p => p.X), half.Average(p => p.Y), half.Average(p => p.Z)), side));
        }

        var faces = new Dictionary<int, List<uint>>();
        for (var k = 0; k + 2 < lens.Indices.Length; k += 3)
        {
            var centre = (lens.Positions[lens.Indices[k]] + lens.Positions[lens.Indices[k + 1]] + lens.Positions[lens.Indices[k + 2]]) * (1f / 3f);
            var lamp = (acrossX ? centre.X : centre.Z) < middle ? 1 : 2;
            if (!faces.TryGetValue(lamp, out var list))
                faces[lamp] = list = [];
            list.AddRange([lens.Indices[k], lens.Indices[k + 1], lens.Indices[k + 2]]);
        }

        return faces.Select(f => (lens with { Indices = [.. f.Value] }, f.Key));
    }

    /// A cantilever model's lamps (its Point|a.redN nodes: each pair's first lamp 1, its second 2), and the way each faces (along its x:
    /// away from the middle of the lamps at its height, the heads there facing each way back to back), read the first time they're wanted.
    private List<(float3 At, int Lamp, float3 Facing)> LampsOf(string file)
    {
        if (_lamps.TryGetValue(file, out var known))
            return known;
        var lamps = new List<(float3, int, float3)>();
        try
        {
            var origins = new Dictionary<string, float3>();
            ModelFile.ReadNodes(ContentPath.Get($"Meshes/Crossings/{file}.glb"), n => n.StartsWith("Point|a.red", StringComparison.Ordinal), origins);
            foreach (var (name, at) in origins)
            {
                if (!int.TryParse(name["Point|a.red".Length..], out var n))
                    continue;
                var middle = origins.Values.Where(o => MathF.Abs(o.Y - at.Y) < 0.3f).Average(o => o.X);
                lamps.Add((at, n % 2 == 0 ? 1 : 2, new float3(at.X >= middle ? 1f : -1f, 0f, 0f)));
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Crossings: {file}: {e.Message}");
        }

        return _lamps[file] = lamps;
    }

    private readonly Dictionary<string, List<(float3 At, int Lamp, float3 Facing)>> _lamps = [];

    /// A shape's faces split by their corners: those test says, and the rest.
    private static (ModelFile.Shape Yes, ModelFile.Shape No) Split(ModelFile.Shape shape, Func<float3, float3, float3, bool> test)
    {
        var (yes, no) = (new List<uint>(), new List<uint>());
        for (var k = 0; k + 2 < shape.Indices.Length; k += 3)
        {
            var (a, b, c) = (shape.Indices[k], shape.Indices[k + 1], shape.Indices[k + 2]);
            (test(shape.Positions[a], shape.Positions[b], shape.Positions[c]) ? yes : no).AddRange([a, b, c]);
        }

        return (shape with { Indices = [.. yes] }, shape with { Indices = [.. no] });
    }

    /// Every arm near enough to draw swung to where its crossing's gates are (WarningOf), once a frame before anything's drawn (the
    /// shadows too): each one that's moved built again, drawn from next frame (its upload done then), the one built last frame drawn now.
    public void Update(Tile origin, double cx, double cz)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (built.Working.Count == 0 || Where(tile, origin, cx, 0.0, cz, (_, _) => true) is not { Drawn: true })
                continue;
            foreach (var working in built.Working)
            {
                var (_, gates) = WarningOf?.Invoke(working.Crossing) ?? default;
                foreach (var arm in working.Arms)
                    Swing(arm, gates);
            }
        }
    }

    /// An arm's mesh for its gates so far down (0 up, 1 down): the one built last frame put in, and one built again for where they are
    /// now if that's anywhere else.
    private static void Swing(Arm arm, double gates)
    {
        if (arm.Next is { } next)
        {
            arm.Mesh?.Dispose();
            (arm.Mesh, arm.Angle, arm.Next) = (next, arm.NextAngle, null);
        }

        // (Eased in and out, as a gate's motor brings it up to speed and its buffer slows it at each end.)
        var down = double.IsFinite(gates) ? 0.5 - 0.5 * Math.Cos(Math.Clamp(gates, 0.0, 1.0) * Math.PI) : 0.0;
        var angle = down * Math.PI * 0.5;
        if (angle == arm.Angle)
            return;

        // (Each corner turned up about the hub: Rodrigues's rotation about the arm's axis.)
        var (sin, cos) = ((float)Math.Sin(angle), (float)Math.Cos(angle));
        var a = ShaftAxis;
        float3 Turn(float3 v) => v * cos + new float3(a.Y * v.Z - a.Z * v.Y, a.Z * v.X - a.X * v.Z, a.X * v.Y - a.Y * v.X) * sin + a * ((a.X * v.X + a.Y * v.Y + a.Z * v.Z) * (1f - cos));
        var shape = arm.Shape;
        var turned = shape with
        {
            Positions = [.. shape.Positions.Select(p => Shaft + Turn(p - Shaft))],
            Normals = [.. shape.Normals.Select(Turn)],
        };
        var builder = new MeshBuilder(arm.Corner);
        builder.Place(turned, arm.Foot, arm.XAxis, arm.ZAxis, default);
        arm.Next = builder.Build();
        arm.NextAngle = angle;
        // (The first: nothing drawn till it's up, next frame.)
        if (double.IsNaN(arm.Angle))
            arm.Angle = angle;
    }

    /// Which of a set's lamps are lit now (a mask: 1 the first, 2 the second; none off), for a crossing's warning: the two in turn.
    private static float LampsLit(bool lit) => !lit ? 0f : (Time.Now * FlashesAMinute / 60.0 % 1.0) < 0.5 ? 1f : 2f;

    /// How far off a flasher's seen, day and night (metres), and how: they light nothing.
    private const float LightsReach = 4000f;
    private static readonly FarLight FlasherFar = new(LightsReach, 0.1f, 1f, 0.94f, 0.5f, Day: true);

    /// The flashers lit now (their places the world's metres, from the terrain's origin tile, as the camera's), for their lights from far
    /// off (FarLights): of the crossings warning, in the tiles near enough to the camera (cx, cz: the same metres).
    public IEnumerable<Lamp> Lamps(Tile origin, double cx, double cz)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        foreach (var (tile, built) in _tiles)
        {
            var (x, z) = ((tile.I - origin.I + 0.5) * Tiles.Size - cx, -(tile.J - origin.J + 0.5) * Tiles.Size - cz);
            if (built.Working.Count == 0 || Math.Sqrt(x * x + z * z) > LightsReach + Tiles.Size * 0.75)
                continue;
            foreach (var working in built.Working)
            {
                if (working.Lights.Count == 0 || WarningOf?.Invoke(working.Crossing) is not { Lit: true })
                    continue;
                var now = (int)LampsLit(true);
                foreach (var light in working.Lights)
                    if (light.Lamp == now)
                        yield return new Lamp(light.X - ox, light.Y, light.Z - oz, light.Facing, 0f, new float3(1f, 0.01f, 0f), -1f, -1f, -1f, default, Glares: false, Far: FlasherFar);
            }
        }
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
        foreach (var (tile, built) in _tiles)
        {
            if (built.Ground is not { } ground || Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            ground.Draw(cmd);
        }
    }

    /// Draws their masts and cantilevers in view within DrawReach, with the models' pipeline bound (its layout's set 0 each texture; push
    /// each tile's offset, and which of a set's lamps are lit: none, but for a crossing's lenses); each crossing's gates' arms swung as
    /// far down as its warning has them.
    public void Draw(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3, float> push)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (Where(tile, origin, cx, cy, cz, view.Sees) is not { Drawn: true } at)
                continue;
            push(at.Offset, 0f);
            foreach (var (texture, mesh) in built.Models)
            {
                if (texture.Bind(cmd, layout))
                    mesh.Draw(cmd);
            }

            foreach (var working in built.Working)
            {
                var (lit, _) = WarningOf?.Invoke(working.Crossing) ?? default;
                foreach (var arm in working.Arms)
                {
                    if (arm.Mesh is { } mesh && arm.Texture.Bind(cmd, layout))
                        mesh.Draw(cmd);
                }

                push(at.Offset, LampsLit(lit));
                foreach (var (texture, mesh) in working.Lenses)
                {
                    if (texture.Bind(cmd, layout))
                        mesh.Draw(cmd);
                }

                push(at.Offset, 0f);
            }
        }
    }

    /// Draws their masts and cantilevers into the sun's shadows, those that could shade the cascade (with its casters' pipeline bound;
    /// push each tile's offset): all but their gates' arms, which move (DrawSwinging).
    public void DrawCasters(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (Where(tile, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var (_, mesh) in built.Models)
                mesh.Draw(cmd);
            foreach (var working in built.Working)
                foreach (var (_, mesh) in working.Lenses)
                    mesh.Draw(cmd);
        }
    }

    /// Draws their gates' arms into the sun's shadows with what moves, every frame (SunShadows.MovingModels), those that could shade the
    /// cascade (with the models' casters' pipeline bound; push each tile's offset).
    public void DrawSwinging(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, Func<float3, float, bool> inCascade, Action<float3> push)
    {
        foreach (var (tile, built) in _tiles)
        {
            if (built.Working.Count == 0 || Where(tile, origin, cx, cy, cz, inCascade) is not { Drawn: true } at)
                continue;
            push(at.Offset);
            foreach (var working in built.Working)
                foreach (var arm in working.Arms)
                    arm.Mesh?.Draw(cmd);
        }
    }

    public void Dispose()
    {
        foreach (var built in _tiles.Values)
            Free(built);
        _tiles.Clear();
        _textures.Dispose();
    }
}
