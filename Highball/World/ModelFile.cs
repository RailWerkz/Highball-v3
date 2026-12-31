using System.Numerics;
using System.Text.Json;

namespace Highball.World;

/// A model's shape from a binary glTF (.glb): every mesh its nodes place, its triangles' corners (where, which way they face, where on
/// their texture), the nodes' own moves, turns and sizes applied (their parents' too). Its materials are read only by ReadLooks: else
/// what draws a model brings its own.
public static class ModelFile
{
    /// Open: how much of the sky's light reaches each corner past what's round it (1 all), where the file has it (_OPEN: a cab's, worked
    /// out when it's built).
    public sealed record Shape(float3[] Positions, float3[] Normals, float2[] Uvs, uint[] Indices, float[]? Open = null, float2[]? Worn = null);

    /// What a material's name starts with where it weathers (its Shapes' Worn: how much, 0 to 1, and PlacedModels.Weathered's code for its
    /// kind and which way's down).
    public const string WornName = "Worn|";

    /// A material that's the track's own (its ties' wood, its plates' and rails' steel), drawn as the track is (track.frag): its Shapes'
    /// texture places are in metres, their Worn each corner's TrackVertex.Material.
    public const string TrackName = "Track";

    /// Whether a material's shapes bring what their Worn holds (TEXCOORD_1); in a kit of parts, only the track's.
    private static bool BringsWorn(JsonElement root, int material, bool kit = false) =>
        (root.GetProperty("materials")[material].GetProperty("name").GetString() ?? "") is var name && (name == TrackName || !kit && name.StartsWith(WornName, StringComparison.Ordinal));

    /// A material as the file has it: its name, its colour (linear; its texture's multiplied by it), its colour texture's image (the
    /// file's bytes, PNG or JPEG) and that image's name if it has one, how rough and how metallic it is (glTF's own, 1 and 1, where it
    /// doesn't say), and whether it's seen through (its alpha blended: glass).
    public sealed record Look(string Name, float4 Colour, byte[]? Image, string? ImageName = null, float Roughness = 1f, float Metallic = 1f,
        bool Blend = false)
    {
        public static readonly Look Plain = new("", new float4(1f, 1f, 1f, 1f), null);
    }

    /// A material of a file (its JSON, its bytes, where its binary chunk starts), by its number: Plain where there's none. The images its
    /// materials share read once (images: by their number).
    private static Look LookOf(JsonElement root, byte[] bytes, int binStart, int index, Dictionary<int, byte[]> images)
    {
        if (index < 0 || !root.TryGetProperty("materials", out var materials))
            return Look.Plain;
        var material = materials[index];
        var name = material.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var (colour, roughness, metallic) = (new float4(1f, 1f, 1f, 1f), 1f, 1f);
        (byte[]? Bytes, string? Name) image = (null, null);
        if (material.TryGetProperty("pbrMetallicRoughness", out var pbr))
        {
            if (pbr.TryGetProperty("baseColorFactor", out var f))
                colour = new float4(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
            if (pbr.TryGetProperty("roughnessFactor", out var r))
                roughness = r.GetSingle();
            if (pbr.TryGetProperty("metallicFactor", out var m))
                metallic = m.GetSingle();
            if (pbr.TryGetProperty("baseColorTexture", out var t)
                && root.GetProperty("textures")[t.GetProperty("index").GetInt32()].TryGetProperty("source", out var source)
                && root.GetProperty("images")[source.GetInt32()] is var img && img.TryGetProperty("bufferView", out var viewIndex))
            {
                if (!images.TryGetValue(source.GetInt32(), out var data))
                {
                    var view = root.GetProperty("bufferViews")[viewIndex.GetInt32()];
                    var start = binStart + (view.TryGetProperty("byteOffset", out var o) ? o.GetInt32() : 0);
                    images[source.GetInt32()] = data = bytes.AsSpan(start, view.GetProperty("byteLength").GetInt32()).ToArray();
                }

                image = (data, img.TryGetProperty("name", out var named) ? named.GetString() : null);
            }
        }

        var blend = material.TryGetProperty("alphaMode", out var mode) && mode.GetString() == "BLEND";
        return new Look(name, colour, image.Bytes, image.Name, roughness, metallic, blend);
    }

    /// Every mesh in the file, as one shape.
    public static Shape Read(string path) => Load(path, null)[""];

    /// Each top-level node's meshes (its children's with them) as a shape of its own, by the node's name: a kit of parts.
    public static Dictionary<string, Shape> ReadParts(string path) => Load(path, []);

    /// The file's meshes as a shape for each material, with the material: a model drawn as it comes.
    /// (leave: top nodes left out, by their names: parts drawn on their own.)
    public static List<(Shape Shape, Look Look)> ReadLooks(string path, Func<string, bool>? leave = null)
    {
        var shapes = Load(path, null, true, leave);
        var bytes = File.ReadAllBytes(path);
        var jsonLength = BitConverter.ToInt32(bytes, 12);
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
        var root = document.RootElement;
        var binStart = 20 + jsonLength + 8;
        // (An image the file's materials share: read once, the same bytes for each.)
        var images = new Dictionary<int, byte[]>();
        return [.. shapes.Select(s => (s.Value, LookOf(root, bytes, binStart, int.Parse(s.Key, System.Globalization.CultureInfo.InvariantCulture), images)))];
    }

    /// The file's groups (each node, at any depth, whose name ends with suffix and is plain ASCII), by name (the suffix taken off): each
    /// its meshes (its children's with them) as a shape for each material, with the material, placed as the group's node has them, so its
    /// node's place is the group's origin (a sign pack's signs, each at the foot of its post), turned and sized as everything above it
    /// has it (a file made z-up, stood y-up). And, given faces, where each group's face is on it (its children named as the group is, or
    /// starting so: a sign's plates), as the least and most of its front's (what faces +z) places across (x) and up (y).
    public static Dictionary<string, List<(Shape Shape, Look Look)>> ReadGroups(string path, string suffix,
        Dictionary<string, (float2 Min, float2 Max)>? faces = null) =>
        Groups(path, name => name.EndsWith(suffix, StringComparison.Ordinal) && name.All(c => c < 128) ? name[..^suffix.Length] : null, faces, null);

    /// The file's nodes of the names given (at any depth), as ReadGroups has its groups (each its meshes about its node's place, turned
    /// as everything above it has it), and where each node's place is in the whole model: a kit of parts that move (a vehicle's body,
    /// its trucks, their axles). A wanted node under another that apart says is a part of its own (a loco's wheelset under its truck:
    /// left out of the truck's meshes, a group of its own); any other under one (a lamp's, a stack's) only its place, drawn with it.
    public static Dictionary<string, List<(Shape Shape, Look Look)>> ReadNodes(string path, Func<string, bool> wanted, Dictionary<string, float3> origins,
        Func<string, bool>? apart = null) =>
        Groups(path, name => wanted(name) ? name : null, null, origins, apart);

    private static Dictionary<string, List<(Shape Shape, Look Look)>> Groups(string path, Func<string, string?> groupOf,
        Dictionary<string, (float2 Min, float2 Max)>? faces, Dictionary<string, float3>? origins, Func<string, bool>? apart = null)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67)
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a .glb");
        var jsonLength = BitConverter.ToInt32(bytes, 12);
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
        var root = document.RootElement;
        var binStart = 20 + jsonLength + 8;
        var nodes = root.GetProperty("nodes");
        var images = new Dictionary<int, byte[]>();

        static Matrix4x4 LocalOf(JsonElement node)
        {
            if (node.TryGetProperty("matrix", out var m))
            {
                var v = m.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                return new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
            }

            var s = node.TryGetProperty("scale", out var sc) ? Vector3Of(sc) : Vector3.One;
            var r = node.TryGetProperty("rotation", out var ro) ? new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle()) : Quaternion.Identity;
            var t = node.TryGetProperty("translation", out var tr) ? Vector3Of(tr) : Vector3.Zero;
            return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
        }

        var groups = new Dictionary<string, List<(Shape, Look)>>(StringComparer.OrdinalIgnoreCase);
        // (What's open to the sky, beside the positions it's for, for what has any: what hasn't, all of it.)
        var opens = new Dictionary<List<float3>, List<float>>(ReferenceEqualityComparer.Instance);
        float[]? OpenOf(List<float3> positions) =>
            opens.TryGetValue(positions, out var open) ? [.. open, .. Enumerable.Repeat(1f, positions.Count - open.Count)] : null;
        // (How weathered it is, and which way's down on its texture, for what's painted to weather: Worn.)
        var wears = new Dictionary<List<float3>, List<float2>>(ReferenceEqualityComparer.Instance);
        float2[]? WornOf(List<float3> positions) =>
            wears.TryGetValue(positions, out var worn) ? [.. worn, .. Enumerable.Repeat(default(float2), positions.Count - worn.Count)] : null;
        string NameOf(int index) => nodes[index].TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        bool Apart(int index) => apart is not null && NameOf(index) is var name && groupOf(name) is not null && apart(name);

        // (A group's meshes gathered, each where it is under the group's node: those parts apart left out.)
        void Gather(int index, Matrix4x4 transform, Dictionary<int, (List<float3>, List<float3>, List<float2>, List<uint>)> byMaterial, List<float2>? face)
        {
            if (Apart(index))
                return;
            var node = nodes[index];
            var world = LocalOf(node) * transform;
            Meshes(node, world, byMaterial, face);
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    Gather(child.GetInt32(), world, byMaterial, face);
        }

        // (A node's own mesh, where it's put.)
        void Meshes(JsonElement node, Matrix4x4 world, Dictionary<int, (List<float3>, List<float3>, List<float2>, List<uint>)> byMaterial, List<float2>? face)
        {
            if (node.TryGetProperty("mesh", out var meshIndex))
                foreach (var primitive in root.GetProperty("meshes")[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
                {
                    var material = primitive.TryGetProperty("material", out var mi) ? mi.GetInt32() : -1;
                    if (!byMaterial.TryGetValue(material, out var lists))
                        byMaterial[material] = lists = ([], [], [], []);
                    var (positions, normals, uvs, indices) = lists;
                    var attributes = primitive.GetProperty("attributes");
                    var first = (uint)positions.Count;
                    var p = Floats(root, bytes, binStart, attributes.GetProperty("POSITION").GetInt32(), 3);
                    var n = attributes.TryGetProperty("NORMAL", out var na) ? Floats(root, bytes, binStart, na.GetInt32(), 3) : null;
                    var uv = attributes.TryGetProperty("TEXCOORD_0", out var ta) ? Floats(root, bytes, binStart, ta.GetInt32(), 2) : null;
                    var count = p.Length / 3;
                    if (attributes.TryGetProperty("_OPEN", out var oa))
                    {
                        if (!opens.TryGetValue(positions, out var open))
                            opens[positions] = open = [];
                        open.AddRange(Enumerable.Repeat(1f, positions.Count - open.Count));
                        open.AddRange(Floats(root, bytes, binStart, oa.GetInt32(), 1));
                    }

                    if (material >= 0 && attributes.TryGetProperty("TEXCOORD_1", out var wa) && BringsWorn(root, material))
                    {
                        if (!wears.TryGetValue(positions, out var worn))
                            wears[positions] = worn = [];
                        worn.AddRange(Enumerable.Repeat(default(float2), positions.Count - worn.Count));
                        var w = Floats(root, bytes, binStart, wa.GetInt32(), 2);
                        for (var k = 0; k < count; k++)
                            worn.Add(new float2(w[k * 2], w[k * 2 + 1]));
                    }

                    Matrix4x4.Invert(world, out var inverse);
                    var normalMatrix = Matrix4x4.Transpose(inverse);
                    for (var k = 0; k < count; k++)
                    {
                        var at = Vector3.Transform(new Vector3(p[k * 3], p[k * 3 + 1], p[k * 3 + 2]), world);
                        positions.Add(new float3(at.X, at.Y, at.Z));
                        var facing = n is null ? Vector3.UnitY : Vector3.Normalize(Vector3.TransformNormal(new Vector3(n[k * 3], n[k * 3 + 1], n[k * 3 + 2]), normalMatrix));
                        normals.Add(new float3(facing.X, facing.Y, facing.Z));
                        uvs.Add(uv is null ? default : new float2(uv[k * 2], uv[k * 2 + 1]));
                        // (A face's front only: what faces +z.)
                        if (facing.Z > 0.5f)
                            face?.Add(new float2(at.X, at.Y));
                    }

                    if (primitive.TryGetProperty("indices", out var ia))
                        indices.AddRange(Indices(root, bytes, binStart, ia.GetInt32()).Select(i => first + i));
                    else
                        for (var k = 0u; k < count; k++)
                            indices.Add(first + k);
                }
        }

        // (Down from a group's node, where each node under it that's wanted is (a lamp's, a stack's: their places alone, as what's
        // under a group is drawn with it).)
        void Places(int index, Matrix4x4 above)
        {
            if (Apart(index))
            {
                Find(index, above);
                return;
            }

            var node = nodes[index];
            var name = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var world = LocalOf(node) * above;
            if (groupOf(name) is { } wanted)
                origins![wanted] = new float3(world.Translation.X, world.Translation.Y, world.Translation.Z);
            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    Places(child.GetInt32(), world);
        }

        // (Down from the scene's nodes to each group's node, turned and sized as all above it are: there its place is left out, so it's
        // the origin.)
        void Find(int index, Matrix4x4 above)
        {
            var node = nodes[index];
            var name = node.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var world = LocalOf(node) * above;
            if (groupOf(name) is { } group)
            {
                if (origins is not null)
                {
                    origins[group] = new float3(world.Translation.X, world.Translation.Y, world.Translation.Z);
                    if (node.TryGetProperty("children", out var under))
                        foreach (var child in under.EnumerateArray())
                            Places(child.GetInt32(), world);
                }
                var basis = world;
                basis.Translation = Vector3.Zero;
                var byMaterial = new Dictionary<int, (List<float3>, List<float3>, List<float2>, List<uint>)>();
                var face = new List<float2>();
                Meshes(node, basis, byMaterial, null);
                if (node.TryGetProperty("children", out var parts))
                    foreach (var child in parts.EnumerateArray())
                    {
                        var childName = nodes[child.GetInt32()].TryGetProperty("name", out var cn) ? cn.GetString() ?? "" : "";
                        Gather(child.GetInt32(), basis, byMaterial, childName.StartsWith(group, StringComparison.Ordinal) ? face : null);
                    }

                groups[group] = [.. byMaterial.Select(m => (new Shape([.. m.Value.Item1], [.. m.Value.Item2], [.. m.Value.Item3], [.. m.Value.Item4], OpenOf(m.Value.Item1), WornOf(m.Value.Item1)), LookOf(root, bytes, binStart, m.Key, images)))];
                if (faces is not null && face.Count > 0)
                    faces[group] = (new float2(face.Min(f => f.X), face.Min(f => f.Y)), new float2(face.Max(f => f.X), face.Max(f => f.Y)));
                return;
            }

            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    Find(child.GetInt32(), world);
        }

        var scene = root.TryGetProperty("scene", out var sceneIndex) ? sceneIndex.GetInt32() : 0;
        foreach (var top in root.GetProperty("scenes")[scene].GetProperty("nodes").EnumerateArray())
            Find(top.GetInt32(), Matrix4x4.Identity);
        return groups;
    }

    /// The file's shapes: all as one (keyed ""), each top node's apart (parts given), or each material's apart (byMaterial: keyed by
    /// its number, -1 for none).
    private static Dictionary<string, Shape> Load(string path, Dictionary<string, Shape>? parts, bool byMaterial = false, Func<string, bool>? leave = null)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67)
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a .glb");
        var jsonLength = BitConverter.ToInt32(bytes, 12);
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
        var root = document.RootElement;
        var binStart = 20 + jsonLength + 8;

        var (positions, normals, uvs, indices) = (new List<float3>(), new List<float3>(), new List<float2>(), new List<uint>());
        var materials = new Dictionary<int, (List<float3>, List<float3>, List<float2>, List<uint>)>();
        var nodes = root.GetProperty("nodes");

        // (A node's mesh drawn where it, under its parents, puts it.)
        var wears = new Dictionary<List<float3>, List<float2>>(ReferenceEqualityComparer.Instance);
        void Place(int index, Matrix4x4 parent)
        {
            var node = nodes[index];
            var local = Matrix4x4.Identity;
            if (node.TryGetProperty("matrix", out var m))
            {
                var v = m.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                local = new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
            }
            else
            {
                var s = node.TryGetProperty("scale", out var sc) ? Vector3Of(sc) : Vector3.One;
                var r = node.TryGetProperty("rotation", out var ro) ? new Quaternion(ro[0].GetSingle(), ro[1].GetSingle(), ro[2].GetSingle(), ro[3].GetSingle()) : Quaternion.Identity;
                var t = node.TryGetProperty("translation", out var tr) ? Vector3Of(tr) : Vector3.Zero;
                local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
            }

            var world = local * parent;
            if (node.TryGetProperty("mesh", out var meshIndex))
                foreach (var primitive in root.GetProperty("meshes")[meshIndex.GetInt32()].GetProperty("primitives").EnumerateArray())
                {
                    if (byMaterial)
                    {
                        var material = primitive.TryGetProperty("material", out var mi) ? mi.GetInt32() : -1;
                        if (!materials.TryGetValue(material, out var lists))
                            materials[material] = lists = ([], [], [], []);
                        (positions, normals, uvs, indices) = lists;
                    }

                    var attributes = primitive.GetProperty("attributes");
                    var first = (uint)positions.Count;
                    var p = Floats(root, bytes, binStart, attributes.GetProperty("POSITION").GetInt32(), 3);
                    var n = attributes.TryGetProperty("NORMAL", out var na) ? Floats(root, bytes, binStart, na.GetInt32(), 3) : null;
                    var uv = attributes.TryGetProperty("TEXCOORD_0", out var ta) ? Floats(root, bytes, binStart, ta.GetInt32(), 2) : null;
                    var count = p.Length / 3;
                    if (primitive.TryGetProperty("material", out var wi) && attributes.TryGetProperty("TEXCOORD_1", out var wa) && BringsWorn(root, wi.GetInt32(), !byMaterial))
                    {
                        if (!wears.TryGetValue(positions, out var worn))
                            wears[positions] = worn = [];
                        worn.AddRange(Enumerable.Repeat(default(float2), positions.Count - worn.Count));
                        var w = Floats(root, bytes, binStart, wa.GetInt32(), 2);
                        for (var k = 0; k < count; k++)
                            worn.Add(new float2(w[k * 2], w[k * 2 + 1]));
                    }

                    Matrix4x4.Invert(world, out var inverse);
                    var normalMatrix = Matrix4x4.Transpose(inverse);
                    for (var k = 0; k < count; k++)
                    {
                        var at = Vector3.Transform(new Vector3(p[k * 3], p[k * 3 + 1], p[k * 3 + 2]), world);
                        positions.Add(new float3(at.X, at.Y, at.Z));
                        var facing = n is null ? Vector3.UnitY : Vector3.Normalize(Vector3.TransformNormal(new Vector3(n[k * 3], n[k * 3 + 1], n[k * 3 + 2]), normalMatrix));
                        normals.Add(new float3(facing.X, facing.Y, facing.Z));
                        uvs.Add(uv is null ? default : new float2(uv[k * 2], uv[k * 2 + 1]));
                    }

                    if (primitive.TryGetProperty("indices", out var ia))
                        indices.AddRange(Indices(root, bytes, binStart, ia.GetInt32()).Select(i => first + i));
                    else
                        for (var k = 0u; k < count; k++)
                            indices.Add(first + k);
                }

            if (node.TryGetProperty("children", out var children))
                foreach (var child in children.EnumerateArray())
                    Place(child.GetInt32(), world);
        }

        var scene = root.TryGetProperty("scene", out var sceneIndex) ? sceneIndex.GetInt32() : 0;
        foreach (var top in root.GetProperty("scenes")[scene].GetProperty("nodes").EnumerateArray())
        {
            if (leave is not null && nodes[top.GetInt32()].TryGetProperty("name", out var left) && leave(left.GetString() ?? ""))
                continue;
            Place(top.GetInt32(), Matrix4x4.Identity);
            if (parts is null)
                continue;
            var name = nodes[top.GetInt32()].TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            parts[name] = new Shape([.. positions], [.. normals], [.. uvs], [.. indices], Worn: wears.TryGetValue(positions, out var its) && its.Count == positions.Count ? [.. its] : null);
            (positions, normals, uvs, indices) = ([], [], [], []);
        }

        if (byMaterial)
            return materials.ToDictionary(m => m.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                m => new Shape([.. m.Value.Item1], [.. m.Value.Item2], [.. m.Value.Item3], [.. m.Value.Item4], Worn: wears.TryGetValue(m.Value.Item1, out var worn) ? [.. worn, .. Enumerable.Repeat(default(float2), m.Value.Item1.Count - worn.Count)] : null));
        return parts ?? new Dictionary<string, Shape> { [""] = new Shape([.. positions], [.. normals], [.. uvs], [.. indices]) };
    }

    /// How an animation of the file's moves its nodes, by their names: each one's keys (seconds), and where it is and how it's turned at
    /// each (none, where it isn't moved so); keys straight on from one to the next. Empty where the file has no animation of that name.
    public static Dictionary<string, (float[] Keys, Vector3[]? Places, Quaternion[]? Turns)> ReadMotion(string path, string animation)
    {
        var motion = new Dictionary<string, (float[] Keys, Vector3[]? Places, Quaternion[]? Turns)>();
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67)
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a .glb");
        var jsonLength = BitConverter.ToInt32(bytes, 12);
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
        var root = document.RootElement;
        if (!root.TryGetProperty("animations", out var animations))
            return motion;
        foreach (var one in animations.EnumerateArray())
        {
            if (!one.TryGetProperty("name", out var named) || named.GetString() != animation)
                continue;
            foreach (var channel in one.GetProperty("channels").EnumerateArray())
            {
                var target = channel.GetProperty("target");
                var node = root.GetProperty("nodes")[target.GetProperty("node").GetInt32()].GetProperty("name").GetString() ?? "";
                var sampler = one.GetProperty("samplers")[channel.GetProperty("sampler").GetInt32()];
                var keys = Floats(root, bytes, 28 + jsonLength, sampler.GetProperty("input").GetInt32(), 1);
                var values = sampler.GetProperty("output").GetInt32();
                var known = motion.GetValueOrDefault(node);
                if (known.Keys is { } had && had.Length != keys.Length)
                    throw new InvalidDataException($"{Path.GetFileName(path)}: {node}'s place and turn have different keys");
                switch (target.GetProperty("path").GetString())
                {
                    case "translation":
                        var p = Floats(root, bytes, 28 + jsonLength, values, 3);
                        motion[node] = (keys, [.. Enumerable.Range(0, keys.Length).Select(k => new Vector3(p[k * 3], p[k * 3 + 1], p[k * 3 + 2]))], known.Turns);
                        break;
                    case "rotation":
                        var q = Floats(root, bytes, 28 + jsonLength, values, 4);
                        motion[node] = (keys, known.Places, [.. Enumerable.Range(0, keys.Length).Select(k => new Quaternion(q[k * 4], q[k * 4 + 1], q[k * 4 + 2], q[k * 4 + 3]))]);
                        break;
                }
            }
        }

        return motion;
    }

    private static Vector3 Vector3Of(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());

    /// Where an accessor's data starts in the file, its element count and stride.
    private static (int Start, int Count, int Stride) View(JsonElement root, int binStart, int accessorIndex, int elementBytes)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        var view = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var start = binStart + (view.TryGetProperty("byteOffset", out var vo) ? vo.GetInt32() : 0) + (accessor.TryGetProperty("byteOffset", out var ao) ? ao.GetInt32() : 0);
        var stride = view.TryGetProperty("byteStride", out var bs) ? bs.GetInt32() : elementBytes;
        return (start, accessor.GetProperty("count").GetInt32(), stride);
    }

    private static float[] Floats(JsonElement root, byte[] bytes, int binStart, int accessorIndex, int components)
    {
        var (start, count, stride) = View(root, binStart, accessorIndex, components * 4);
        var result = new float[count * components];
        for (var k = 0; k < count; k++)
            for (var c = 0; c < components; c++)
                result[k * components + c] = BitConverter.ToSingle(bytes, start + k * stride + c * 4);
        return result;
    }

    private static uint[] Indices(JsonElement root, byte[] bytes, int binStart, int accessorIndex)
    {
        var type = root.GetProperty("accessors")[accessorIndex].GetProperty("componentType").GetInt32();
        var size = type switch { 5121 => 1, 5123 => 2, _ => 4 };
        var (start, count, stride) = View(root, binStart, accessorIndex, size);
        var result = new uint[count];
        for (var k = 0; k < count; k++)
            result[k] = size switch
            {
                1 => bytes[start + k * stride],
                2 => BitConverter.ToUInt16(bytes, start + k * stride),
                _ => BitConverter.ToUInt32(bytes, start + k * stride),
            };
        return result;
    }
}
