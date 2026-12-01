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
/// The spans of wire between poles (RouteObject.Wires), hanging from insulator to insulator (WirePoints), a tile's at a time (cable.vert).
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

    /// A light model's kind of lamp (its colour, intensity, reach and beam): the settings' (Settings.LampLights, by its name), or a cobra
    /// head's for one they haven't.
    private static LampSetting SpecOf(string model)
    {
        var lamps = RailWerkz.Core.Settings.Settings.Current.LampLights;
        return lamps.TryGetValue(model, out var spec) ? spec
            : lamps.TryGetValue("light_cobra", out var cobra) ? cobra
            : new LampSetting { Kelvin = 2900f, Power = 220f, Range = 32f, Inner = 35f, Outer = 58f };
    }

    /// A model: its mesh, its lamps (where each lens is, the way it faces, in the model's own axes: x across, y up, z along, and
    /// whether it's a globe, shining every way), and where its wires are tied on (a pole's: WirePoints).
    private sealed record Model(Mesh Mesh, List<(float3 Place, float3 Facing, bool Round)> Lamps, List<float3> Wires);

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

    /// Whether a light model's part is a lens (painted White).
    private static bool IsLens(string part)
    {
        var words = part.Split('_');
        return words.Length > 1 && words[1].Equals("White", StringComparison.OrdinalIgnoreCase);
    }

    /// A model's copies in a tile, and the objects they were placed from, as they were (to tell when they've changed).
    private sealed record Placed(BufferEx Buffer, List<RouteObject> Objects);

    private readonly Dictionary<string, Model?> _models = new(StringComparer.OrdinalIgnoreCase);

    /// Each model's copies, by tile.
    private readonly Dictionary<string, Dictionary<Tile, Placed>> _placed = new(StringComparer.OrdinalIgnoreCase);

    /// The lights and poles, by tile.
    private readonly Dictionary<Tile, List<RouteObject>> _objectsIn = [];

    /// Each tile's wires (the spans its poles keep): their mesh (none if nothing to draw), and the poles they were hung from, as they
    /// were (to tell when they've changed).
    private readonly Dictionary<Tile, (Mesh? Mesh, List<(RouteObject From, RouteObject To)> Spans)> _wires = [];

    /// The model of a name: read the first time it's wanted (none if there's no such file, or it won't read).
    private Model? ModelOf(string name)
    {
        if (_models.TryGetValue(name, out var known))
            return known;
        Model? model = null;
        var light = name.StartsWith("light_", StringComparison.OrdinalIgnoreCase);
        var pole = name.StartsWith("pole_", StringComparison.OrdinalIgnoreCase);
        var path = ContentPath.Get($"Meshes/{(light ? "Lights" : "Utility")}/{name}.glb");
        try
        {
            if (File.Exists(path))
                model = Read(ModelFile.ReadParts(path), light, pole);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            Log.Warn($"Objects: {name}: {e.Message}");
        }

        _models[name] = model;
        return model;
    }

    /// What a part named for a paint is textured as instead (track.frag's Utility or UtilityMetal, and which of their textures):
    /// wood, concrete, galvanized steel, black metal (and a telegraph pole's glass insulators), stainless steel. The rest (porcelain
    /// insulators, lenses, a guy's guard) painted; but a light's Yellow painted over a texture: its pieces on the ground (a yard mast's
    /// bollards) concrete, the rest (its plate) metal (YellowOn).
    private static readonly Dictionary<string, (float Category, string Texture)> Textured = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Wood"] = (11f, "Wood035"),
        ["Concrete"] = (11f, "Concrete012"),
        ["Galv"] = (12f, "Metal038"),
        ["Black"] = (12f, "Metal027"),
        ["Green"] = (12f, "Metal027"),
        ["Grey"] = (12f, "Metal009"),
        ["Iron"] = (12f, "Metal009"),
        ["Steel"] = (12f, "Metal009"),
        ["Stainless"] = (12f, "Metal009"),
    };

    /// A light's yellow paint over concrete (a piece standing on the ground) or metal: its texture, its number past 2 (track.frag's
    /// yellow).
    private static float2 YellowOn(bool grounded) => grounded
        ? new float2(11f, TrackTextures.SeedOf("Utility", "Concrete012") + 2f)
        : new float2(12f, TrackTextures.SeedOf("UtilityMetal", "Metal038") + 2f);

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
                ? new float2(textured.Category, TrackTextures.SeedOf(textured.Category == 11f ? "Utility" : "UtilityMetal", textured.Texture))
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

        return new Model(Mesh.Create<TrackVertex>([.. vertices], TrackVertex.Layout, [.. indices], later: true), lamps, wires);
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

    /// The route's lights and poles to draw in the tiles given (only), and the spans of wire their poles keep, in place of those there
    /// before (those with no model of their own aren't). A model's copies in a tile are placed again only where its objects there have
    /// changed; a tile's wires hung again only where its spans or the poles at either end of them have.
    public void Set(IEnumerable<RouteObject> objects, IEnumerable<(RouteObject From, RouteObject To)> spans, IReadOnlySet<Tile> only)
    {
        SetWires(spans, only);
        var given = objects.Where(o => o.Kind is ObjectKind.Light or ObjectKind.Pole && only.Contains(o.Tile)).ToList();
        foreach (var tile in only)
            _objectsIn.Remove(tile);
        foreach (var inTile in given.GroupBy(o => o.Tile))
            _objectsIn[inTile.Key] = [.. inTile];
        var wanted = given.Where(o => ModelOf(o.Model) is not null).GroupBy(o => o.Model, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(m => m.Key, m => m.GroupBy(o => o.Tile).ToDictionary(t => t.Key, t => t.OrderBy(o => o.Id).ToList()),
                StringComparer.OrdinalIgnoreCase);
        foreach (var (model, tiles) in _placed)
            foreach (var tile in tiles.Keys.Where(t => only.Contains(t) && !(wanted.TryGetValue(model, out var now) && now.ContainsKey(t))).ToList())
            {
                Free(tiles[tile]);
                tiles.Remove(tile);
            }

        foreach (var model in _placed.Keys.Where(m => _placed[m].Count == 0).ToList())
            _placed.Remove(model);

        foreach (var (model, tiles) in wanted)
        {
            if (!_placed.TryGetValue(model, out var placed))
                _placed[model] = placed = [];
            foreach (var (tile, here) in tiles)
            {
                if (placed.TryGetValue(tile, out var was) && was.Objects.SequenceEqual(here))
                    continue;
                if (was is not null)
                    Free(was);
                var (x0, z0) = (tile.I * Tiles.Size, -tile.J * Tiles.Size);
                var copies = here.Select(o => TieInstance.At(new float3((float)(o.X - x0), (float)o.Y, (float)(o.Z - z0)), TrackNetwork.WayOf(o.Heading))).ToArray();
                placed[tile] = new Placed(Buffers.UploadLater(MemoryMarshal.AsBytes(copies.AsSpan()), VkBufferUsageFlags.VertexBufferBit, "objects." + model), here);
            }
        }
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
            if (ModelOf(name) is not { } model)
                continue;
            foreach (var (tile, placed) in tiles)
            {
                var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
                var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
                var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
                if (far > DrawReach || !view.Sees(centre, (float)Tiles.Size * 0.75f + 30f))
                    continue;
                push(offset);
                model.Mesh.DrawInstances(cmd, placed.Buffer, 0, placed.Objects.Count);
            }
        }
    }

    private void SetWires(IEnumerable<(RouteObject From, RouteObject To)> spans, IReadOnlySet<Tile> only)
    {
        var byTile = spans.Where(s => s.From.Kind == ObjectKind.Pole && s.To.Kind == ObjectKind.Pole && only.Contains(s.From.Tile)).GroupBy(s => s.From.Tile)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.From.Id).ThenBy(s => s.To.Id).ToList());
        foreach (var tile in _wires.Keys.Where(t => only.Contains(t) && !byTile.ContainsKey(t)).ToList())
        {
            _wires[tile].Mesh?.Dispose();
            _wires.Remove(tile);
        }

        foreach (var (tile, list) in byTile)
        {
            if (_wires.TryGetValue(tile, out var was) && was.Spans.Count == list.Count
                && was.Spans.Zip(list).All(p => ReferenceEquals(p.First.From, p.Second.From) && ReferenceEquals(p.First.To, p.Second.To)))
                continue;
            was.Mesh?.Dispose();
            _wires[tile] = (HangWires(tile, list), list);
        }
    }

    /// A tile's spans' wires as one mesh (metres from the tile's south-west corner): the insulators on one pole to those on the other
    /// (Paired: row by row down the poles, and across each row as the span sees it, so a pole turned the other way round still wires
    /// straight across; poles of different kinds as far as the one with fewer goes), hanging in a curve. Each wire a ribbon along it, its middle and the way it runs at each point
    /// (cable.vert turns it to the eye and keeps it at least a pixel wide), in track.frag's black insulated Cable.
    private Mesh? HangWires(Tile tile, List<(RouteObject From, RouteObject To)> spans)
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
            var side = (X: -dz / flat, Z: dx / flat);
            foreach (var (from, end) in Paired(TiedOn(start, a, side, x0, z0), TiedOn(to, b, side, x0, z0)))
                Hang(from, end, vertices, indices);
        }

        return vertices.Count == 0 ? null : Mesh.Create<TrackVertex>([.. vertices], TrackVertex.Layout, [.. indices], later: true);
    }

    /// Which of two poles' insulators (TiedOn's: row by row from the top, each across) are wired to which: each row to the other's row
    /// as far down (the rows past the shorter's left unwired); in a row with fewer, each wired to one of the other's spread evenly across
    /// it (two to four: its outer two), the rest left unwired, so no wire's doubled up on one insulator.
    private static IEnumerable<(float3 From, float3 To)> Paired(List<List<float3>> from, List<List<float3>> to)
    {
        for (var row = 0; row < Math.Min(from.Count, to.Count); row++)
        {
            var (a, b) = (from[row], to[row]);
            var (fewer, more) = a.Count <= b.Count ? (a, b) : (b, a);
            for (var k = 0; k < fewer.Count; k++)
            {
                var other = more[fewer.Count == 1 ? more.Count / 2 : (int)Math.Round(k * (more.Count - 1) / (double)(fewer.Count - 1))];
                yield return ReferenceEquals(fewer, a) ? (fewer[k], other) : (other, fewer[k]);
            }
        }
    }

    /// Where a pole's wires are tied on (metres from a tile's corner): its rows from the top, each across from one side of the span to
    /// the other.
    private static List<List<float3>> TiedOn(RouteObject pole, Model model, (double X, double Z) side, double x0, double z0)
    {
        var way = TrackNetwork.WayOf(pole.Heading);
        var along = new float3((float)way.X, 0f, (float)way.Z);
        var across = new float3((float)way.Z, 0f, (float)-way.X);
        return [.. model.Wires.Select(w => across * w.X + new float3(0f, w.Y, 0f) + along * w.Z)
            .GroupBy(p => MathF.Round(p.Y * 5f)).OrderByDescending(r => r.Key)
            .Select(r => r.OrderBy(p => p.X * side.X + p.Z * side.Z)
                .Select(p => new float3((float)(pole.X - x0) + p.X, (float)pole.Y + p.Y, (float)(pole.Z - z0) + p.Z)).ToList())];
    }

    /// One wire from one point to another, sagging at its middle (a parabola, near enough to the catenary at such a sag), as a ribbon of
    /// a point every few metres: each with how far along it it is (metres) and which edge, its material the Cable and its radius.
    private static void Hang(float3 start, float3 end, List<TrackVertex> vertices, List<uint> indices)
    {
        var material = new float2(Cable, WireRadius);
        var run = end - start;
        var length = MathF.Sqrt(run.X * run.X + run.Y * run.Y + run.Z * run.Z);
        var sag = Sag * length;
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
        foreach (var (tile, (mesh, _)) in _wires)
        {
            if (mesh is null)
                continue;
            var offset = new float3((float)((tile.I - origin.I) * Tiles.Size - cx), (float)-cy, (float)(-(tile.J - origin.J) * Tiles.Size - cz));
            var centre = offset + new float3((float)Tiles.Size * 0.5f, 0f, (float)-Tiles.Size * 0.5f);
            var far = MathF.Sqrt(centre.X * centre.X + centre.Z * centre.Z) - (float)Tiles.Size * 0.75f;
            if (far > WireReach || !view.Sees(centre, (float)Tiles.Size * 0.75f + 300f))
                continue;
            push(offset);
            mesh.Draw(cmd);
        }
    }

    /// Every light's lamps where they are in the world (its metres, from the terrain's origin tile, as the camera's), each flat lens
    /// tipped up out away from its pole as its kind of lamp's set (LampSetting.Aim).
    public IEnumerable<Lamp> Lamps(Tile origin)
    {
        var (ox, oz) = (origin.I * Tiles.Size, -origin.J * Tiles.Size);
        foreach (var o in _objectsIn.Values.SelectMany(l => l))
        {
            if (o.Kind != ObjectKind.Light || ModelOf(o.Model) is not { Lamps.Count: > 0 } model)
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
                yield return new Lamp(o.X - ox + at.X, o.Y + at.Y, o.Z - oz + at.Z, aim, spec.Range, light, inner, street, pole, back);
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
        foreach (var model in _models.Values)
            model?.Mesh.Dispose();
        foreach (var (mesh, _) in _wires.Values)
            mesh?.Dispose();
        _wires.Clear();
        _placed.Clear();
        _models.Clear();
    }
}
