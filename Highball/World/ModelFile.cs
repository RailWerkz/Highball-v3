using System.Numerics;
using System.Text.Json;

namespace Highball.World;

/// A model's shape from a binary glTF (.glb): every mesh its nodes place, its triangles' corners (where, which way they face, where on
/// their texture), the nodes' own moves, turns and sizes applied (their parents' too). Textures and materials aren't read: what draws
/// a model brings its own.
public static class ModelFile
{
    public sealed record Shape(float3[] Positions, float3[] Normals, float2[] Uvs, uint[] Indices);

    /// Every mesh in the file, as one shape.
    public static Shape Read(string path) => Load(path, null)[""];

    /// Each top-level node's meshes (its children's with them) as a shape of its own, by the node's name: a kit of parts.
    public static Dictionary<string, Shape> ReadParts(string path) => Load(path, []);

    /// The file's shapes: all as one (keyed ""), or each top node's apart (parts given).
    private static Dictionary<string, Shape> Load(string path, Dictionary<string, Shape>? parts)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67)
            throw new InvalidDataException($"{Path.GetFileName(path)}: not a .glb");
        var jsonLength = BitConverter.ToInt32(bytes, 12);
        using var document = JsonDocument.Parse(bytes.AsMemory(20, jsonLength));
        var root = document.RootElement;
        var binStart = 20 + jsonLength + 8;

        var (positions, normals, uvs, indices) = (new List<float3>(), new List<float3>(), new List<float2>(), new List<uint>());
        var nodes = root.GetProperty("nodes");

        // (A node's mesh drawn where it, under its parents, puts it.)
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
                    var attributes = primitive.GetProperty("attributes");
                    var first = (uint)positions.Count;
                    var p = Floats(root, bytes, binStart, attributes.GetProperty("POSITION").GetInt32(), 3);
                    var n = attributes.TryGetProperty("NORMAL", out var na) ? Floats(root, bytes, binStart, na.GetInt32(), 3) : null;
                    var uv = attributes.TryGetProperty("TEXCOORD_0", out var ta) ? Floats(root, bytes, binStart, ta.GetInt32(), 2) : null;
                    var count = p.Length / 3;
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
            Place(top.GetInt32(), Matrix4x4.Identity);
            if (parts is null)
                continue;
            var name = nodes[top.GetInt32()].TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            parts[name] = new Shape([.. positions], [.. normals], [.. uvs], [.. indices]);
            (positions, normals, uvs, indices) = ([], [], [], []);
        }

        return parts ?? new Dictionary<string, Shape> { [""] = new Shape([.. positions], [.. normals], [.. uvs], [.. indices]) };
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
