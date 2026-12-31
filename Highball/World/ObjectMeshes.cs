using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using RailWerkz.Core.IO;
using RailWerkz.Core.Settings;
using RailWerkz.Core.Logging;
using RailWerkz.Vulkan;

namespace Highball.World;

/// The route's lights and poles (RouteObject), drawn (the buildings are BuildingMeshes'): each model (Content/Meshes: Lights' light_…,
/// Utility's pole_…) one mesh, its parts painted as they're named (Fixed_<Paint>: the track's painted material, track.frag), every one placed a copy of it
/// (tie.vert, as the ties are), a tile's copies at a time. A light's lamps found from its model: its White part's pieces, each a lens
/// (where it is, the way it faces), lit as its kind of lamp is (LampSpec) and aimed as the light's set to (its lamps' tilt and turn).
/// A model painted in Substance Painter (its nodes Body|<texture>, its glass Lamp|<texture>: textures in Lights' or Utility's Textures,
/// with their maps, ModelMaps) is drawn with the models' shader instead (model.frag, copies as tie.vert places them), its glass glowing
/// as the lamps come on; its lamps its glass's pieces, its wires tied on at its Wire part's markers (not drawn); and, a dense one, at a
/// coarser level of its detail the further off its tile is (MeshOptimize).
/// The spans of wire between poles (RouteObject.Wires), hanging from insulator to insulator (WirePoints), a tile's at a time (cable.vert).
/// The wires a building brings with it (BuildingWire: a mast's guys) are drawn with them.
/// A tile's copies and wires are worked out in the background (BackgroundBuilds: its models read there the first time, the tile drawn
/// as it was until it's done), and taken in on the main thread (TakeIn), where their buffers and meshes are made.
public sealed class ObjectMeshes : IDisposable
{
    /// How far from the camera placed objects are drawn, and their wires (metres).
    private const float DrawReach = 2500f;
    private const float WireReach = 800f;

    /// A wire's thickness (its radius, metres), and how far it sags at the middle of its span (a share of the span).
    private const float WireRadius = 0.01f;

    /// track.frag's Cable.
    private const float Cable = 10f;
    private const float Sag = 0.015f;

    /// The same of a building's own wires, pulled tight.
    private const float TightSag = 0.004f;

    /// The wires a building's model brings with it (WorldRenderer: BuildingMeshes.WiresOf); called in the background.
    public Func<string, IReadOnlyList<BuildingWire>> WiresOf { get; set; } = _ => [];

    /// A light model's kind of lamp (its colour, intensity, reach and beam): the settings' (Settings.LampLights, by its name), or a cobra
    /// head's for one they haven't.
    private static LampSetting SpecOf(string model)
    {
        var lamps = RailWerkz.Core.Settings.Settings.Current.LampLights;
        return lamps.TryGetValue(model, out var spec) ? spec
            : lamps.TryGetValue("light_cobra", out var cobra) ? cobra
            : new LampSetting { Kelvin = 2900f, Power = 220f, Range = 32f, Inner = 35f, Outer = 58f };
    }

    /// A model: its mesh's vertices and indices, its lamps (where each lens is, the way it faces, in the model's own axes: x across, y up,
    /// z along, and whether it's a globe, shining every way), and where its wires are tied on (a pole's: WirePoints).
    private sealed record Model(TrackVertex[] Vertices, uint[] Indices, List<(float3 Place, float3 Facing, bool Round)> Lamps, List<float3> Wires,
        List<PaintedPart> Painted);

    /// A painted model's part: its texture's file name, its vertices and indices (its levels of detail one after another) and its levels.
    private sealed record PaintedPart(string Texture, TrackVertex[] Vertices, uint[] Indices, Detail Detail);

    /// model.frag's lamp glass glowing the lamps' colour as they come on.
    private const float GlassMaterial = 4f;

    private static readonly Dictionary<string, bool> RoundModels = new(StringComparer.OrdinalIgnoreCase);

    /// Whether a light model's lamps are globes, shining every way (the beam opening past a right angle, no side of it shaded): read
    /// from its lenses the first time it's asked.
    public static bool AllRound(string model)
    {
        if (RoundModels.TryGetValue(model, out var round))
            return round;
        round = false;
        var path = ContentPath.Get($"Meshes/Lights/{model}.glb");
        try
        {
            if (File.Exists(path))
                round = ModelFile.ReadParts(path).Where(p => IsLens(p.Key)).SelectMany(p => Lenses(p.Value)).Any(l => l.Round);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Objects: {model}: {e.Message}");
        }

        RoundModels[model] = round;
        return round;
    }

    /// Whether a light model's part is a lens (painted White; a painted model's glass, Lamp|…).
    private static bool IsLens(string part)
    {
        if (part.StartsWith("Lamp|", StringComparison.OrdinalIgnoreCase))
            return true;
        var words = part.Split('_');
        return words.Length > 1 && words[1].Equals("White", StringComparison.OrdinalIgnoreCase);
    }

    /// A model's copies in a tile: their buffer, and how many.
    private sealed record Placed(BufferEx Buffer, int Count);

    /// Each model, by its name (read in the background too), and its mesh, made on the main thread once a tile's copies of it are taken
    /// in.
    private readonly ConcurrentDictionary<string, Lazy<Model?>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mesh> _meshes = new(StringComparer.OrdinalIgnoreCase);

    /// Each painted model's parts' meshes, with their textures and levels (made on the main thread as its old meshes are), and the
    /// textures by their file names.
    private readonly Dictionary<string, List<(KeptTexture Texture, Mesh Mesh, Detail Detail)>> _painted = new(StringComparer.OrdinalIgnoreCase);
    private readonly KeptTextures<string> _textures = new("Lights and poles textures", StringComparer.OrdinalIgnoreCase);

    /// When each model with a mesh was last seen to have a copy in some tile (Environment.TickCount64), and when that was last looked at.
    private readonly Dictionary<string, long> _used = new(StringComparer.OrdinalIgnoreCase);
    private long _looked;

    /// The angle a pixel takes up as the camera sees now (radians), set each frame (WorldRenderer.Render): a painted model's level of
    /// detail its coarsest whose error looks under one.
    public float PixelAngle { get; set; } = 0.001f;

    /// Each model's copies, by tile.
    private readonly Dictionary<string, Dictionary<Tile, Placed>> _placed = new(StringComparer.OrdinalIgnoreCase);

    /// The lights and poles, by tile.
    private readonly Dictionary<Tile, List<RouteObject>> _objectsIn = [];

    /// Each tile's wires' mesh (the spans its poles keep).
    private readonly Dictionary<Tile, Mesh> _wires = [];

    /// What's wanted in each tile: its lights and poles (by id), the spans its poles keep, and its buildings, for their own wires (to tell
    /// when they've changed; what its copies and wires are being built from, once they differ from what's drawn).
    private readonly Dictionary<Tile, (List<RouteObject> Objects, List<(RouteObject From, RouteObject To)> Spans, List<RouteObject> Buildings)> _wanted = [];

    /// A tile built in the background: from what (taken in only if it's still what's wanted there), each model's copies there, and its
    /// wires' vertices and indices (none, if it has none).
    private sealed record Built(Tile Tile, List<RouteObject> Objects, List<(RouteObject From, RouteObject To)> Spans, List<(string Model, TieInstance[] Copies)> Copies,
        (TrackVertex[] Vertices, uint[] Indices)? Wires);

    private readonly BackgroundBuilds<Built> _builds = new("Lights and poles");

    /// The model of a name: read the first time it's wanted, once (none if there's no such file, or it won't read). On the main thread
    /// or in the background.
    private Model? ModelOf(string name) => _models.GetOrAdd(name, n => new Lazy<Model?>(() => ReadModel(n))).Value;

    private static Model? ReadModel(string name)
    {
        Model? model = null;
        var light = name.StartsWith("light_", StringComparison.OrdinalIgnoreCase);
        var pole = name.StartsWith("pole_", StringComparison.OrdinalIgnoreCase);
        var path = ContentPath.Get($"Meshes/{(light ? "Lights" : "Utility")}/{name}.glb");
        try
        {
            if (File.Exists(path))
            {
                var parts = ModelFile.ReadParts(path);
                model = parts.Keys.Any(k => k.Contains('|')) ? ReadPainted(path, parts, light) : Read(parts, light, pole);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Objects: {name}: {e.Message}");
        }

        return model;
    }

    /// What a part named for a paint is textured as instead (track.frag's Utility or UtilityMetal, and which of their textures):
    /// wood, concrete, galvanized steel, black metal (and a telegraph pole's glass insulators), stainless steel. The rest (porcelain
    /// insulators, lenses, a guy's guard) painted; but a light's Yellow painted over a texture: its pieces on the ground (a yard mast's
    /// bollards) concrete, the rest (its plate) metal (YellowOn).
    private static readonly Dictionary<string, (int Part, string Use)> Textured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Wood"] = (11, "Pole.Wood"),
        ["Concrete"] = (11, "Pole.Concrete"),
        ["Galv"] = (12, "Pole.Galvanized"),
        ["Black"] = (12, "Pole.Black"),
        ["Green"] = (12, "Pole.Black"),
        ["Grey"] = (12, "Pole.Steel"),
        ["Iron"] = (12, "Pole.Steel"),
        ["Steel"] = (12, "Pole.Steel"),
        ["Stainless"] = (12, "Pole.Steel"),
    };

    /// A light's yellow paint over concrete (a piece standing on the ground) or metal: its texture, its number past 2 (track.frag's
    /// yellow).
    private static float2 YellowOn(bool grounded) => grounded
        ? new float2(MaterialLibrary.Code(11, MaterialLibrary.Look("Pole.Concrete")), 2.5f)
        : new float2(MaterialLibrary.Code(12, MaterialLibrary.Look("Pole.Galvanized")), 2.5f);

    /// How near the foot a piece has to reach to stand on the ground (metres).
    private const float Grounded = 0.15f;

    /// A model from its parts: each textured or painted as it's named (Textured; a light's White its lenses, glowing as its lamps do);
    /// its lamps its lenses.
    private static Model Read(Dictionary<string, ModelFile.Shape> parts, bool light, bool pole)
    {
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        var lamps = new List<(float3, float3, bool)>();
        var wires = pole ? WirePoints(parts) : [];
        foreach (var (name, part) in parts)
        {
            var words = name.Split('_');
            var paintName = words.Length > 1 ? words[1] : "Grey";
            var lens = light && IsLens(name);
            var paint = Array.FindIndex(TrackMesh.Paints, p => p.Equals(lens ? "Lens" : paintName, StringComparison.OrdinalIgnoreCase));
            var yellow = light && paintName.Equals("Yellow", StringComparison.OrdinalIgnoreCase);
            var material = !lens && Textured.TryGetValue(paintName, out var textured)
                ? new float2(MaterialLibrary.Code(textured.Part, MaterialLibrary.Look(textured.Use)), 0.5f)
                : new float2(5f, TrackMesh.PaintNumber(Math.Max(paint, 0)));
            // (A light's yellow, piece by piece: concrete where it stands on the ground, metal where it doesn't.)
            var lowest = new Dictionary<int, float>();
            var roots = yellow ? PieceRoots(part) : [];
            if (yellow)
                for (var k = 0; k < part.Positions.Length; k++)
                    lowest[roots[k]] = lowest.TryGetValue(roots[k], out var low) ? MathF.Min(low, part.Positions[k].Y) : part.Positions[k].Y;
            // (Each triangle textured from the side its face looks to most (TrackMesh.BoxUv), its corners its own: a round part's
            // corners would each pick their own side by their normals, and a triangle between two sides smear the texture across it.)
            var (positions, normals, corners) = (part.Positions, part.Normals, part.Indices);
            for (var t = 0; t + 2 < corners.Length; t += 3)
            {
                var (a, b, c) = (positions[corners[t]], positions[corners[t + 1]], positions[corners[t + 2]]);
                var (u, v) = (b - a, c - a);
                var face = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
                var drawn = yellow ? YellowOn(lowest[roots[corners[t]]] < Grounded) : material;
                for (var k = 0; k < 3; k++)
                {
                    var corner = corners[t + k];
                    indices.Add((uint)vertices.Count);
                    vertices.Add(new TrackVertex(positions[corner], normals[corner], TrackMesh.BoxUv(positions[corner], face), drawn));
                }
            }
            if (lens)
                lamps.AddRange(Lenses(part));
        }

        return new Model([.. vertices], [.. indices], lamps, wires, []);
    }

    /// A painted model from its parts: each body and glass part its texture's, made cheaper to draw (its levels of detail: MeshOptimize,
    /// the glass whole); its lamps its glass's pieces; its wires tied on at the middles of its Wire part's markers.
    private static Model ReadPainted(string path, Dictionary<string, ModelFile.Shape> parts, bool light)
    {
        var drawn = parts.Where(p => p.Key.Contains('|')).Select(p => (Name: p.Key, Texture: p.Key[(p.Key.IndexOf('|') + 1)..], Glass: IsLens(p.Key), Shape: p.Value))
            .ToList();
        var optimized = MeshOptimize.Process(path, "objects", [.. drawn.Select(d => (d.Shape, !d.Glass))]);
        var painted = new List<PaintedPart>();
        for (var k = 0; k < drawn.Count; k++)
        {
            var (shape, detail) = optimized[k];
            var material = new float2(drawn[k].Glass ? GlassMaterial : 0f, 0f);
            var vertices = new TrackVertex[shape.Positions.Length];
            for (var i = 0; i < vertices.Length; i++)
                vertices[i] = new TrackVertex(shape.Positions[i], shape.Normals[i], shape.Uvs[i], material);
            painted.Add(new PaintedPart(drawn[k].Texture, vertices, shape.Indices, detail));
        }

        var lamps = light ? drawn.Where(d => d.Glass).SelectMany(d => Lenses(d.Shape)).ToList() : [];
        var wires = parts.TryGetValue("Wire", out var markers) ? [.. Pieces(markers).Select(b => (b.Low + b.High) * 0.5f)] : new List<float3>();
        return new Model([], [], lamps, wires, painted);
    }

    /// Where a pole's wires are tied on, in its own axes: the top of its insulators (its glass or porcelain parts', Green or White: their
    /// pieces the size of one, up the pole, along the line of the rest, not a transformer's bushings standing off it), only those at its
    /// head (not a rack of them lower down), and of crossarms full of them a few on each (TopInsulators); or, a pole
    /// with none, where its cables and strands run through (thin pieces lying along the line, up the pole).
    private static List<float3> WirePoints(Dictionary<string, ModelFile.Shape> parts)
    {
        static bool Painted(string name, string paint)
        {
            var words = name.Split('_');
            return words.Length > 1 && words[1].Equals(paint, StringComparison.OrdinalIgnoreCase);
        }

        var insulators = parts.Where(p => Painted(p.Key, "Green") || Painted(p.Key, "White")).SelectMany(p => Pieces(p.Value))
            .Where(b =>
            {
                var size = b.High - b.Low;
                return MathF.Min(size.X, MathF.Min(size.Y, size.Z)) >= 0.03f && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) <= 0.35f && b.Low.Y > 3f;
            }).ToList();
        if (insulators.Count > 0)
        {
            var line = insulators.Select(b => (b.Low.Z + b.High.Z) * 0.5f).Order().ElementAt(insulators.Count / 2);
            return TopInsulators([.. insulators.Where(b => MathF.Abs((b.Low.Z + b.High.Z) * 0.5f - line) <= 0.15f)
                .Select(b => new float3((b.Low.X + b.High.X) * 0.5f, b.High.Y - 0.03f, (b.Low.Z + b.High.Z) * 0.5f))]);
        }

        return [.. parts.Values.SelectMany(Pieces).Where(b =>
        {
            var size = b.High - b.Low;
            return size.Z >= 0.5f && size.X <= 0.03f && size.Y <= 0.03f && b.Low.Y > 3f;
        }).Select(b => (b.Low + b.High) * 0.5f)];
    }

    /// The insulators wired: those at the pole's head (down from the highest while each is within HeadGap of the one above); and if
    /// that's more than MostWires, a few on each of its top two crossarms, on each side counting from the end in: the top's 1st and
    /// 4th, the next's 2nd and 5th (staggered, so no wire hangs straight over another), and any on the middle.
    private static List<float3> TopInsulators(List<float3> insulators)
    {
        const float HeadGap = 1f, Row = 0.1f;
        const int MostWires = 6;
        int[][] picked = [[0, 3], [1, 4]];
        var head = new List<float3>();
        foreach (var p in insulators.OrderByDescending(p => p.Y))
        {
            if (head.Count > 0 && head[^1].Y - p.Y > HeadGap)
                break;
            head.Add(p);
        }

        if (head.Count <= MostWires)
            return head;
        var wired = new List<float3>();
        var rest = head;
        for (var row = 0; row < picked.Length && rest.Count > 0; row++)
        {
            var arm = rest.Where(p => rest[0].Y - p.Y <= Row).ToList();
            rest = [.. rest.Where(p => rest[0].Y - p.Y > Row)];
            IEnumerable<float3> Picked(IEnumerable<float3> side) => side.OrderByDescending(p => MathF.Abs(p.X)).Where((_, k) => picked[row].Contains(k));
            wired.AddRange([.. Picked(arm.Where(p => p.X < -0.05f)), .. arm.Where(p => MathF.Abs(p.X) <= 0.05f), .. Picked(arm.Where(p => p.X > 0.05f))]);
        }

        return wired;
    }

    /// A model part's separate pieces (corners at the same place joined, its faces each its own): each one's box.
    private static IEnumerable<(float3 Low, float3 High)> Pieces(ModelFile.Shape part)
    {
        var root = PieceRoots(part);
        var boxes = new Dictionary<int, (float3 Low, float3 High)>();
        for (var k = 0; k < part.Positions.Length; k++)
        {
            var p = part.Positions[k];
            var (low, high) = boxes.TryGetValue(root[k], out var was) ? was : (p, p);
            boxes[root[k]] = (new float3(MathF.Min(low.X, p.X), MathF.Min(low.Y, p.Y), MathF.Min(low.Z, p.Z)),
                new float3(MathF.Max(high.X, p.X), MathF.Max(high.Y, p.Y), MathF.Max(high.Z, p.Z)));
        }

        return boxes.Values;
    }

    /// Which piece each of a part's corners is in (its piece's number: one of its corners'), corners at the same place joined and each
    /// face's corners together.
    private static int[] PieceRoots(ModelFile.Shape part)
    {
        var n = part.Positions.Length;
        var root = Enumerable.Range(0, n).ToArray();
        int Root(int i) => root[i] == i ? i : root[i] = Root(root[i]);
        void Join(int a, int b) => root[Root(a)] = Root(b);
        var at = new Dictionary<(int, int, int), int>();
        for (var k = 0; k < n; k++)
        {
            var p = part.Positions[k];
            var key = ((int)MathF.Round(p.X * 1000f), (int)MathF.Round(p.Y * 1000f), (int)MathF.Round(p.Z * 1000f));
            if (at.TryGetValue(key, out var same))
                Join(k, same);
            else
                at[key] = k;
        }

        for (var t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            Join((int)part.Indices[t], (int)part.Indices[t + 1]);
            Join((int)part.Indices[t], (int)part.Indices[t + 2]);
        }

        for (var k = 0; k < n; k++)
            root[k] = Root(k);
        return root;
    }

    /// A model part's separate pieces (corners at the same place joined, its faces each its own), each a lens: its middle, the way it
    /// faces, and whether it's a globe. An open piece faces the way its faces do on the whole. A closed one faces the way most of its
    /// surface does, its broad side (the downward of its two): a flat lens; unless its surface faces every way about evenly, a globe.
    private static IEnumerable<(float3 Place, float3 Facing, bool Round)> Lenses(ModelFile.Shape part)
    {
        var root = PieceRoots(part);

        var pieces = new Dictionary<int, (float3 Low, float3 High, float3 Facing, float[] Spread)>();
        for (var t = 0; t + 2 < part.Indices.Length; t += 3)
        {
            var (a, b, c) = (part.Positions[part.Indices[t]], part.Positions[part.Indices[t + 1]], part.Positions[part.Indices[t + 2]]);
            var (u, v) = (b - a, c - a);
            var area = new float3(u.Y * v.Z - u.Z * v.Y, u.Z * v.X - u.X * v.Z, u.X * v.Y - u.Y * v.X);
            var key = root[part.Indices[t]];
            var (low, high, facing, spread) = pieces.TryGetValue(key, out var was) ? was : (new float3(float.MaxValue), new float3(float.MinValue), default, new float[9]);
            foreach (var p in (ReadOnlySpan<float3>)[a, b, c])
                (low, high) = (new float3(MathF.Min(low.X, p.X), MathF.Min(low.Y, p.Y), MathF.Min(low.Z, p.Z)), new float3(MathF.Max(high.X, p.X), MathF.Max(high.Y, p.Y), MathF.Max(high.Z, p.Z)));
            // (How its surface faces, each face's way by its area: n nᵀ |area|, from the area vector as |area|·n.)
            var size = MathF.Sqrt(area.X * area.X + area.Y * area.Y + area.Z * area.Z);
            if (size > 0f)
            {
                var unit = area * (1f / size);
                for (var i = 0; i < 3; i++)
                    for (var j = 0; j < 3; j++)
                        spread[i * 3 + j] += unit[i] * unit[j] * size;
            }

            pieces[key] = (low, high, facing + area, spread);
        }

        foreach (var (low, high, facing, spread) in pieces.Values)
        {
            var middle = (low + high) * 0.5f;
            var length = MathF.Sqrt(facing.X * facing.X + facing.Y * facing.Y + facing.Z * facing.Z);
            var whole = spread[0] + spread[4] + spread[8];
            // (Open: its faces' areas add up to a way of their own.)
            if (length > 0.25f * whole)
            {
                yield return (middle, facing * (1f / length), false);
                continue;
            }

            // (Closed: the way most of its surface faces, by repeatedly turning a way by how the surface faces, and how much of it does.)
            var way = new float3(0.05f, -1f, 0.05f);
            var most = 0f;
            for (var k = 0; k < 32; k++)
            {
                var next = new float3(spread[0] * way.X + spread[1] * way.Y + spread[2] * way.Z,
                    spread[3] * way.X + spread[4] * way.Y + spread[5] * way.Z,
                    spread[6] * way.X + spread[7] * way.Y + spread[8] * way.Z);
                most = MathF.Sqrt(next.X * next.X + next.Y * next.Y + next.Z * next.Z);
                if (most <= 0f)
                    break;
                way = next * (1f / most);
            }

            var round = most < 0.55f * whole;
            yield return (middle, round ? new float3(0f, -1f, 0f) : way.Y > 0f ? -way : way, round);
        }
    }

    /// How high up a pole's wires are tied on, on the whole (metres; nothing for a model with none).
    public float WireHeight(string model) => ModelOf(model) is { Wires.Count: > 0 } m ? m.Wires.Average(w => w.Y) : 0f;

    /// The route's lights and poles to draw in the tiles given (only), the spans of wire their poles keep and the wires their buildings
    /// bring, in place of those there before (those with no model of their own aren't). A tile's copies and wires are built again (in the background) only where its
    /// objects have changed, or its spans or the poles at either end of them have; one left with none let go now.
    public void Set(IEnumerable<RouteObject> objects, IEnumerable<(RouteObject From, RouteObject To)> spans, IReadOnlySet<Tile> only)
    {
        var all = objects.ToList();
        var given = all.Where(o => o.Kind is ObjectKind.Light or ObjectKind.Pole && only.Contains(o.Tile)).ToList();
        foreach (var tile in only)
            _objectsIn.Remove(tile);
        foreach (var inTile in given.GroupBy(o => o.Tile))
            _objectsIn[inTile.Key] = [.. inTile];
        var objectsBy = given.GroupBy(o => o.Tile).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToList());
        var spansBy = spans.Where(s => s.From.Kind == ObjectKind.Pole && s.To.Kind == ObjectKind.Pole && only.Contains(s.From.Tile)).GroupBy(s => s.From.Tile)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.From.Id).ThenBy(s => s.To.Id).ToList());

        var buildingsBy = all.Where(o => o.Kind == ObjectKind.Structure && only.Contains(o.Tile)).GroupBy(o => o.Tile).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToList());

        var due = new List<(Tile Tile, List<RouteObject> Objects, List<(RouteObject From, RouteObject To)> Spans, List<RouteObject> Buildings)>();
        foreach (var tile in only)
        {
            var here = objectsBy.TryGetValue(tile, out var o) ? o : [];
            var hung = spansBy.TryGetValue(tile, out var s) ? s : [];
            var buildings = buildingsBy.TryGetValue(tile, out var b) ? b : [];
            if (_wanted.TryGetValue(tile, out var was) && was.Objects.SequenceEqual(here) && was.Buildings.SequenceEqual(buildings) && was.Spans.Count == hung.Count
                && was.Spans.Zip(hung).All(p => ReferenceEquals(p.First.From, p.Second.From) && ReferenceEquals(p.First.To, p.Second.To)))
                continue;
            if (here.Count == 0 && hung.Count == 0 && buildings.Count == 0)
            {
                _wanted.Remove(tile);
                Drop(tile);
                continue;
            }

            _wanted[tile] = (here, hung, buildings);
            due.Add((tile, here, hung, buildings));
        }

        if (due.Count > 0)
            _builds.Start(() =>
            {
                var built = due.Select(d => Build(d.Tile, d.Objects, d.Spans, d.Buildings)).ToList();
                foreach (var texture in built.SelectMany(b => b.Copies).Select(c => c.Model).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(m => ModelOf(m)?.Painted ?? []).Select(p => p.Texture))
                    _textures.Read(texture, () => ReadTexture(texture));
                return built;
            });
    }

    /// A tile's copies of each model (its lights and poles each placed and turned as it stands, metres from its corner) and its wires
    /// (HangWires), its models read if they haven't been. In the background.
    private Built Build(Tile tile, List<RouteObject> objects, List<(RouteObject From, RouteObject To)> spans, List<RouteObject> buildings)
    {
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        var copies = objects.Where(o => ModelOf(o.Model) is not null).GroupBy(o => o.Model, StringComparer.OrdinalIgnoreCase)
            .Select(m => (m.Key, m.Select(o => TieInstance.At(new float3((float)(o.X - x0), (float)o.Y, (float)(o.Z - z0)), TrackNetwork.WayOf(o.Heading))).ToArray()))
            .ToList();
        return new Built(tile, objects, spans, copies, HangWires(tile, spans, buildings));
    }

    /// Once a frame: the tiles built in the background taken in, each in place of what was drawn there (if it's still what's wanted):
    /// its copies' buffers, its wires' mesh, and the mesh of each model with none; and the models and textures no tile's had for a while
    /// let go.
    public void TakeIn()
    {
        foreach (var (tile, objects, spans, copies, wires) in _builds.Finished())
        {
            if (!_wanted.TryGetValue(tile, out var now) || !ReferenceEquals(now.Objects, objects) || !ReferenceEquals(now.Spans, spans))
                continue;
            Drop(tile);
            foreach (var (model, here) in copies)
            {
                if (!_meshes.ContainsKey(model) && !_painted.ContainsKey(model) && ModelOf(model) is { } read)
                {
                    if (read.Painted.Count > 0)
                        _painted[model] = [.. read.Painted.Select(p => (_textures.Of(p.Texture, () => ReadTexture(p.Texture)), Mesh.Create<TrackVertex>(p.Vertices, TrackVertex.Layout, p.Indices, later: true, name: "models.mesh"), p.Detail))];
                    else
                        _meshes[model] = Mesh.Create<TrackVertex>(read.Vertices, TrackVertex.Layout, read.Indices, later: true, name: "models.mesh");
                }

                if (!_placed.TryGetValue(model, out var placed))
                    _placed[model] = placed = [];
                placed[tile] = new Placed(Buffers.UploadLater(MemoryMarshal.AsBytes(here.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "objects." + model), here.Length);
            }

            if (wires is ({ } vertices, { } indices))
                _wires[tile] = Mesh.Create<TrackVertex>(vertices, TrackVertex.Layout, indices, later: true, name: "models.wires");
        }

        LetGoModels();
        _textures.TakeIn(() => _painted.Values.SelectMany(parts => parts).Select(p => p.Texture));
    }

    /// Now and then: the meshes of the models no tile's had a copy of for as long as a texture's kept (KeptTextures.LetGoAfter) let go;
    /// their textures follow.
    private void LetGoModels()
    {
        var now = Environment.TickCount64;
        if (now - _looked < 1000)
            return;
        _looked = now;
        foreach (var model in _meshes.Keys.Concat(_painted.Keys).ToList())
        {
            if (_placed.TryGetValue(model, out var tiles) && tiles.Count > 0 || !_used.TryGetValue(model, out var used))
                _used[model] = now;
            else if (now - used > KeptTextures<string>.LetGoAfter)
            {
                if (_meshes.Remove(model, out var mesh))
                    mesh.Dispose();
                if (_painted.Remove(model, out var parts))
                    parts.ForEach(p => p.Mesh.Dispose());
                _used.Remove(model);
            }
        }
    }

    /// A painted model's texture read, by its file name (in Lights' Textures, else Utility's), with its maps (ModelMaps); white where
    /// there's no such file.
    private static ModelMaps.Maps ReadTexture(string name)
    {
        var path = new[] { "Lights", "Utility" }.Select(folder => ContentPath.Get($"Meshes/{folder}/Textures/{name}")).FirstOrDefault(File.Exists);
        if (path is not null)
            return ModelMaps.Painted(path);
        Log.Warn($"Objects: no texture {name}");
        return ModelMaps.White;
    }

    /// A tile's copies and wires let go.
    private void Drop(Tile tile)
    {
        foreach (var tiles in _placed.Values)
            if (tiles.Remove(tile, out var placed))
                Free(placed);
        if (_wires.Remove(tile, out var mesh))
            mesh.Dispose();
    }

    /// A tile's copies' buffer let go once the GPU's done with it.
    private static void Free(Placed placed)
    {
        var buffer = placed.Buffer;
        Gpu.Defer(buffer.Dispose);
    }

    /// Draws the objects in view within DrawReach, with the ties' pipeline bound (its layout's; push as the track's).
    public void Draw(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (name, tiles) in _placed)
        {
            if (!_meshes.TryGetValue(name, out var mesh))
                continue;
            foreach (var (tile, placed) in tiles)
            {
                var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
                var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
                var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
                if (far > DrawReach || !view.Sees(centre, (float)Tiles.Size * 0.75f + 30f))
                    continue;
                push(offset);
                mesh.DrawInstances(cmd, placed.Buffer, 0, placed.Count);
            }
        }
    }

    /// Draws the painted models' copies in view within DrawReach, with the painted objects' pipeline bound (the models' layout: set 0 each
    /// part's texture; push as the track's), each part at the coarsest level of its detail whose error looks under a pixel at its tile's
    /// nearest.
    public void DrawPainted(CommandBuffer cmd, VkPipelineLayout layout, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (name, parts) in _painted)
        {
            if (!_placed.TryGetValue(name, out var tiles))
                continue;
            foreach (var (texture, mesh, detail) in parts)
            {
                if (tiles.Count == 0 || !texture.Bind(cmd, layout))
                    continue;
                foreach (var (tile, placed) in tiles)
                {
                    var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
                    var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
                    var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
                    if (far > DrawReach || !view.Sees(centre, (float)Tiles.Size * 0.75f + 30f))
                        continue;
                    var level = detail.Levels.Length - 1;
                    var near = MathF.Max(far, NearestDetail);
                    while (level > 0 && detail.Errors[level] > PixelAngle * near)
                        level--;
                    push(offset);
                    mesh.DrawInstancesRange(cmd, placed.Buffer, 0, placed.Count, detail.Levels[level].First, detail.Levels[level].Count);
                }
            }
        }
    }

    /// The nearest a tile's copies are taken to be for their level of detail (metres).
    private const float NearestDetail = 0.5f;

    /// A tile's spans' wires as one mesh's vertices and indices (metres from the tile's south-west corner; none, if there's nothing to
    /// draw): the insulators on one pole to those on the other
    /// (Paired: row by row down the poles, and across each row as the span sees it, so a pole turned the other way round still wires
    /// straight across; poles of different kinds as far as the one with fewer goes), hanging in a curve. Each wire a ribbon along it, its middle and the way it runs at each point
    /// (cable.vert turns it to the eye and keeps it at least a pixel wide), in track.frag's black insulated Cable. And its buildings' own
    /// wires with them, each from its one end to its other.
    private (TrackVertex[] Vertices, uint[] Indices)? HangWires(Tile tile, List<(RouteObject From, RouteObject To)> spans, List<RouteObject> buildings)
    {
        var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
        var vertices = new List<TrackVertex>();
        var indices = new List<uint>();
        foreach (var (start, to) in spans)
        {
            if (ModelOf(start.Model) is not { Wires.Count: > 0 } a || ModelOf(to.Model) is not { Wires.Count: > 0 } b)
                continue;
            var (dx, dz) = (to.X - start.X, to.Z - start.Z);
            var flat = Math.Sqrt(dx * dx + dz * dz);
            if (flat < 0.5)
                continue;
            foreach (var (from, end) in SpanWires(start, a.Wires, to, b.Wires, x0, z0))
                Hang(from, end, WireRadius, Sag, vertices, indices);
        }

        foreach (var building in buildings)
            foreach (var wire in WiresOf(building.Whole))
                Hang(On(building, wire.From, x0, z0), On(building, wire.To, x0, z0), wire.Thick * 0.5f, TightSag, vertices, indices);

        return vertices.Count == 0 ? null : ([.. vertices], [.. indices]);
    }

    /// How far off a pole's own line a span goes before only the insulators on its side of the pole are wired (the cosine of 50 degrees: a
    /// pole turned halfway round a square corner still carries both its sides).
    private const double BothSides = 0.643;

    /// The least a row's wires are apart, seen along the span, metres.
    private const double WiresApart = 0.1;

    /// A span's wires, each from where it's tied on one pole to where on the other (metres from (x0, z0)). A pole the span leaves across
    /// its line, rather than along it, is wired on the side toward the other only, so no wire crosses over the pole.
    public static IEnumerable<(float3 From, float3 To)> SpanWires(RouteObject start, IReadOnlyList<float3> startTies, RouteObject to, IReadOnlyList<float3> toTies, double x0, double z0)
    {
        var (dx, dz) = (to.X - start.X, to.Z - start.Z);
        var flat = Math.Sqrt(dx * dx + dz * dz);
        var way = (X: dx / flat, Z: dz / flat);
        return Paired(TiedOn(start, startTies, way, 1.0, x0, z0), TiedOn(to, toTies, way, -1.0, x0, z0), (-way.Z, way.X));
    }

    /// Which of two poles' insulators (TiedOn's: row by row from the top, each across) are wired to which: each row to the other's row
    /// as far down (the rows past the shorter's left unwired); one on its own to the other's nearest across the span (of two as near, always
    /// the same side's, so a tower's rows all take the one side); in a row with fewer, each wired to one of the other's spread evenly across
    /// it (two to four: its outer two), the rest left unwired, so no wire's doubled up on one insulator.
    private static IEnumerable<(float3 From, float3 To)> Paired(List<List<float3>> from, List<List<float3>> to, (double X, double Z) side)
    {
        const double Tie = 0.01;
        double Across(float3 p) => p.X * side.X + p.Z * side.Z;
        for (var row = 0; row < Math.Min(from.Count, to.Count); row++)
        {
            var (a, b) = (from[row], to[row]);
            var (fewer, more) = a.Count <= b.Count ? (a, b) : (b, a);
            for (var k = 0; k < fewer.Count; k++)
            {
                var other = fewer.Count == 1
                    ? more.MinBy(p => Math.Abs(Across(p) - Across(fewer[k]) - Tie))
                    : more[(int)Math.Round(k * (more.Count - 1) / (double)(fewer.Count - 1))];
                yield return ReferenceEquals(fewer, a) ? (fewer[k], other) : (other, fewer[k]);
            }
        }
    }

    /// Where a pole's wires are tied on (metres from a tile's corner): its rows from the top, each across from one side of the span to
    /// the other. The span goes a way (unit), out from this pole (outward 1) or in to it (-1); where that's across the pole's line, only
    /// the ties on that side of it (and over its middle), and of those behind one another only the outermost.
    private static List<List<float3>> TiedOn(RouteObject pole, IReadOnlyList<float3> ties, (double X, double Z) span, double outward, double x0, double z0)
    {
        const float Middle = 0.05f;
        var side = (X: -span.Z, Z: span.X);
        var way = TrackNetwork.WayOf(pole.Heading);
        var along = new float3((float)way.X, 0f, (float)way.Z);
        var across = new float3((float)way.Z, 0f, (float)-way.X);
        var square = Math.Abs(way.X * span.X + way.Z * span.Z);
        if (square < BothSides)
        {
            var toward = (across.X * span.X + across.Z * span.Z) * outward < 0.0 ? -1f : 1f;
            var near = new List<float3>();
            foreach (var tie in ties.Where(w => w.X * toward > -Middle).OrderByDescending(w => MathF.Abs(w.X)))
                if (!near.Any(n => MathF.Round(n.Y * 5f) == MathF.Round(tie.Y * 5f) && Math.Abs(n.X - tie.X) * square < WiresApart))
                    near.Add(tie);
            // (A pole with all its ties on the far side, but for any on its middle: they're all there is.)
            if (near.Any(w => MathF.Abs(w.X) > Middle))
                ties = near;
        }

        return [.. ties.Select(w => across * w.X + new float3(0f, w.Y, 0f) + along * w.Z)
            .GroupBy(p => MathF.Round(p.Y * 5f)).OrderByDescending(r => r.Key)
            .Select(r => r.OrderBy(p => p.X * side.X + p.Z * side.Z)
                .Select(p => new float3((float)(pole.X - x0) + p.X, (float)pole.Y + p.Y, (float)(pole.Z - z0) + p.Z)).ToList())];
    }

    /// Where a point in a building's own axes (x across, z its front's way) is, metres from (x0, z0).
    public static float3 On(RouteObject building, float3 p, double x0, double z0)
    {
        var along = TrackNetwork.WayOf(building.Heading);
        return new float3((float)(building.X - x0 + along.Z * p.X + along.X * p.Z), (float)building.Y + p.Y, (float)(building.Z - z0 - along.X * p.X + along.Z * p.Z));
    }

    /// One wire from one point to another, sagging at its middle (a parabola, near enough to the catenary at such a sag), as a ribbon of
    /// a point every few metres: each with how far along it it is (metres) and which edge, its material the Cable and its radius.
    public static void Hang(float3 start, float3 end, float radius, float share, List<TrackVertex> vertices, List<uint> indices)
    {
        var material = new float2(Cable, radius);
        var run = end - start;
        var length = MathF.Sqrt(run.X * run.X + run.Y * run.Y + run.Z * run.Z);
        var sag = share * length;
        var steps = Math.Clamp((int)MathF.Ceiling(length / 4f), 4, 24);
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var at = start + run * t - new float3(0f, 4f * sag * t * (1f - t), 0f);
            var tangent = run - new float3(0f, 4f * sag * (1f - 2f * t), 0f);
            tangent *= 1f / MathF.Max(MathF.Sqrt(tangent.X * tangent.X + tangent.Y * tangent.Y + tangent.Z * tangent.Z), 1e-6f);
            var first = (uint)vertices.Count;
            vertices.Add(new TrackVertex(at, tangent, new float2(length * t, -1f), material));
            vertices.Add(new TrackVertex(at, tangent, new float2(length * t, 1f), material));
            if (i > 0)
                indices.AddRange([first - 2, first - 1, first, first - 1, first + 1, first]);
        }
    }

    /// Draws the wires in view within WireReach, with the cables' pipeline bound (the track's layout; push as the track's).
    public void DrawWires(CommandBuffer cmd, Tile origin, double cx, double cy, double cz, ViewCone view, Action<float3> push)
    {
        foreach (var (tile, mesh) in _wires)
        {
            var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
            var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
            var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
            if (far > WireReach || !view.Sees(centre, (float)Tiles.Size * 0.75f + 300f))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    /// How a light's lamps are seen from far off.
    private static readonly FarLight Far = new(4000f, 0.2f, 0.45f);

    /// Every light's lamps where they are in the world (its metres, from the terrain's origin tile, as the camera's), each flat lens
    /// tipped up out away from its pole as its kind of lamp's set (LampSetting.Aim).
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        foreach (var o in _objectsIn.Values.SelectMany(l => l))
        {
            // (Only models read already: a light's lamps lit once its tile's built, not read here, every frame.)
            if (o.Kind != ObjectKind.Light || !_models.TryGetValue(o.Model, out var read) || !read.IsValueCreated || read.Value is not { Lamps.Count: > 0 } model)
                continue;
            var way = TrackNetwork.WayOf(o.Heading);
            var along = new float3((float)way.X, 0f, (float)way.Z);
            var across = new float3((float)way.Z, 0f, (float)-way.X);
            var spec = SpecOf(o.Model);
            var light = LocalLights.ColourOf(spec.Kelvin) * spec.Power;
            // (No light behind a flat lens: every angle within a right angle of the way it points. A globe's opens all the way round
            // but for its cap, alike on every side.)
            static float Cosine(float degrees, float most) => MathF.Cos(Math.Clamp(degrees, 0f, most) * MathF.PI / 180f);
            foreach (var (place, facing, round) in model.Lamps)
            {
                var most = round ? 180f : 90f;
                var (inner, street) = (Cosine(spec.Inner, most), Cosine(spec.Outer, most));
                var pole = round ? street : Cosine(spec.PoleSide, most);
                var at = across * place.X + new float3(0f, place.Y, 0f) + along * place.Z;
                var aim = across * facing.X + new float3(0f, facing.Y, 0f) + along * facing.Z;
                var outward = MathF.Sqrt(at.X * at.X + at.Z * at.Z);
                if (!round && outward > 0.05f)
                {
                    // (Straight down tipped up out away from its pole, about the level way across its head.)
                    var axis = new float3(-at.Z / outward, 0f, at.X / outward);
                    aim = Turned(new float3(0f, -1f, 0f), axis, Math.Clamp(spec.Aim, 0f, 90f));
                }
                // (Its pole's side: level, from the lamp back toward the foot it stands on; none for a lamp right over it.)
                var back = new float2(-at.X, -at.Z);
                var length = MathF.Sqrt(back.X * back.X + back.Y * back.Y);
                back = length > 0.05f && !round ? back / length : default;
                yield return new Lamp(o.X - ox + at.X, o.Y + at.Y, o.Z - oz + at.Z, aim, spec.Range, light, inner, street, pole, back, Far: Far);
            }
        }
    }

    /// A way turned about an axis (unit) by degrees.
    private static float3 Turned(float3 v, float3 axis, float degrees)
    {
        if (degrees == 0f)
            return v;
        var (s, c) = MathF.SinCos(degrees * MathF.PI / 180f);
        var cross = new float3(axis.Y * v.Z - axis.Z * v.Y, axis.Z * v.X - axis.X * v.Z, axis.X * v.Y - axis.Y * v.X);
        var dot = axis.X * v.X + axis.Y * v.Y + axis.Z * v.Z;
        return v * c + cross * s + axis * (dot * (1f - c));
    }

    public void Dispose()
    {
        foreach (var placed in _placed.Values.SelectMany(t => t.Values))
            Free(placed);
        foreach (var mesh in _meshes.Values)
            mesh.Dispose();
        foreach (var (_, mesh, _) in _painted.Values.SelectMany(p => p))
            mesh.Dispose();
        _painted.Clear();
        _textures.Dispose();
        foreach (var mesh in _wires.Values)
            mesh.Dispose();
        _wires.Clear();
        _placed.Clear();
        _meshes.Clear();
        _wanted.Clear();
    }
}
