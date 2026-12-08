using System.Numerics;
using System.Text;
using System.Text.Json;
using RailWerkz.Core.Logging;

namespace Highball.Sim;

/// The road vehicles made in code while there are no real models (RoadVehicleDef: used only where Content/Meshes/RoadVehicles has
/// none): a sedan, an SUV, a pickup, a box truck and a semi (tractor and trailer), each built from its real sizes out of simple solids
/// (its body, its cabin's glass, its roof, bumpers, lamps and wheels), in each of the factory paints. Each is written once as a .glb
/// (one node, Body, its materials' own colours: no textures) into the local cache, and drawn as any vehicle model is (the semi as two:
/// its tractor, and its trailer hitched to it, RoadTrailer); its RoadVehicleDef
/// carries its real mass and sizes, so the traffic and a train hitting it behave as the real thing would whatever it looks like, and a
/// real model put in later changes nothing else.
public static class RoadVehicleModels
{
    /// Bumped whenever the shapes change, so the cached files are made again.
    private const int Version = 2;

    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Highball", "Generated", "RoadVehicles");

    /// The factory paints (linear colour): white, black, silver, red, blue, dark grey, green, beige.
    private static readonly (string Name, Vector3 Colour, float Metal)[] Paints =
    [
        ("White", new(0.80f, 0.80f, 0.78f), 0.0f), ("Black", new(0.02f, 0.02f, 0.02f), 0.3f), ("Silver", new(0.50f, 0.51f, 0.52f), 0.8f),
        ("Red", new(0.45f, 0.03f, 0.02f), 0.3f), ("Blue", new(0.03f, 0.07f, 0.25f), 0.4f), ("Grey", new(0.10f, 0.10f, 0.11f), 0.5f),
        ("Green", new(0.04f, 0.12f, 0.05f), 0.3f), ("Beige", new(0.45f, 0.38f, 0.26f), 0.1f),
    ];

    /// Each kind: its name, mass (kg), length, width and height (metres), and how it's built.
    private static readonly (string Name, double Mass, double Length, double Width, double Height, Action<Builder> Build)[] Kinds =
    [
        ("Sedan", 1550.0, 4.8, 1.84, 1.45, Sedan),
        ("Suv", 2150.0, 4.9, 1.95, 1.80, Suv),
        ("Pickup", 2450.0, 5.8, 2.02, 1.90, Pickup),
        ("BoxTruck", 11000.0, 8.0, 2.45, 3.50, BoxTruck),
        ("Semi", 30000.0, 21.6, 2.55, 4.10, Semi),
    ];

    /// Every made vehicle (writing the files the cache hasn't yet).
    public static List<RoadVehicleDef> All()
    {
        var all = new List<RoadVehicleDef>();
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var kind in Kinds)
                foreach (var paint in Paints)
                {
                    var file = Path.Combine(Folder, $"{kind.Name}_{paint.Name}_v{Version}.glb");
                    if (!File.Exists(file))
                    {
                        var builder = new Builder(paint.Colour, paint.Metal) { Shift = kind.Name == "Semi" ? TractorMiddle : 0f };
                        kind.Build(builder);
                        File.WriteAllBytes(file, builder.Glb());
                    }

                    if (kind.Name != "Semi")
                    {
                        all.Add(new RoadVehicleDef($"Made/{kind.Name}/{paint.Name}", file, kind.Mass, kind.Length, kind.Width, kind.Height));
                        continue;
                    }

                    // (The semi's trailer: its own file, white whatever the tractor's paint.)
                    var trailer = Path.Combine(Folder, $"SemiTrailer_v{Version}.glb");
                    if (!File.Exists(trailer))
                    {
                        var builder = new Builder(Paints[0].Colour, Paints[0].Metal) { Shift = TrailerMiddle };
                        SemiTrailer(builder);
                        File.WriteAllBytes(trailer, builder.Glb());
                    }

                    all.Add(new RoadVehicleDef($"Made/{kind.Name}/{paint.Name}", file, TractorMass, kind.Length, kind.Width, kind.Height,
                        new RoadTrailer(trailer, kind.Mass - TractorMass, SemiTrailerFront - SemiBack, FifthWheel - TrailerMiddle,
                            TrailerAxles - TrailerMiddle), SemiFront - TractorBack, FifthWheel - TractorMiddle, FrontAxle - TractorMiddle));
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Road vehicles: made models in {Folder}: {e.Message}");
        }

        return all;
    }

    // --- The kinds (metres: x across, y up from the road, z ahead; the origin under the middle) ---

    private static void Sedan(Builder b)
    {
        b.Solid(Builder.Paint, Sym(0.92f, 0.32f, -2.40f, 0.88f, 2.40f, top: 0.86f));
        b.Solid(Builder.Glass, Hex(0.86f, 0.88f, -1.25f, 1.00f, 0.72f, 1.40f, -0.75f, 0.35f));
        b.Solid(Builder.Paint, Sym(0.71f, 1.40f, -0.74f, 1.45f, 0.34f));
        Trim(b, 0.92f, 0.30f, 2.40f);
        Wheels(b, 0.33f, 0.22f, 0.92f, 1.42f, -1.42f);
    }

    private static void Suv(Builder b)
    {
        b.Solid(Builder.Paint, Sym(0.97f, 0.40f, -2.45f, 1.05f, 2.45f, top: 0.95f));
        b.Solid(Builder.Glass, Hex(0.93f, 1.05f, -2.15f, 1.05f, 0.82f, 1.74f, -2.10f, 0.25f));
        b.Solid(Builder.Paint, Sym(0.81f, 1.73f, -2.08f, 1.80f, 0.24f));
        Trim(b, 0.97f, 0.38f, 2.45f);
        Wheels(b, 0.38f, 0.25f, 0.97f, 1.45f, -1.45f);
    }

    private static void Pickup(Builder b)
    {
        b.Solid(Builder.Paint, Sym(1.01f, 0.45f, -2.90f, 1.05f, 2.90f, top: 0.98f));
        b.Solid(Builder.Glass, Hex(0.98f, 1.05f, -0.55f, 1.05f, 0.86f, 1.86f, -0.50f, 0.35f));
        b.Solid(Builder.Paint, Sym(0.85f, 1.85f, -0.49f, 1.90f, 0.34f));
        // (Its bed's sides and tailgate.)
        b.Solid(Builder.Paint, Span(0.93f, 1.01f, 1.05f, -2.88f, 1.50f, -0.60f));
        b.Solid(Builder.Paint, Span(-1.01f, -0.93f, 1.05f, -2.88f, 1.50f, -0.60f));
        b.Solid(Builder.Paint, Sym(1.01f, 1.05f, -2.90f, 1.48f, -2.80f));
        Trim(b, 1.01f, 0.43f, 2.90f);
        Wheels(b, 0.40f, 0.27f, 1.01f, 1.85f, -1.75f);
    }

    private static void BoxTruck(Builder b)
    {
        b.Solid(Builder.Trim, Sym(0.55f, 0.50f, -4.00f, 0.90f, 2.20f));
        b.Solid(Builder.Paint, Sym(1.20f, 0.50f, 2.20f, 1.45f, 4.00f, top: 1.15f));
        b.Solid(Builder.Glass, Hex(1.15f, 1.45f, 2.25f, 3.95f, 1.05f, 2.55f, 2.35f, 3.55f));
        b.Solid(Builder.Paint, Sym(1.04f, 2.54f, 2.34f, 2.62f, 3.54f));
        b.Solid(Builder.Body, Sym(1.22f, 0.90f, -4.00f, 3.50f, 2.10f));
        Trim(b, 1.20f, 0.45f, 4.00f);
        Wheels(b, 0.50f, 0.30f, 1.15f, 3.00f, -2.30f, -3.20f);
    }

    // (The semi, as one rig 21.6 m long, its middle at 0: its tractor from TractorBack to its front, its trailer from its back to
    // SemiTrailerFront; the trailer's kingpin on the tractor's fifth wheel, over its drive axles; each part's model about its own middle.)
    private const float SemiFront = 10.8f, SemiBack = -10.8f, TractorBack = 2.9f, SemiTrailerFront = 4.6f, FifthWheel = 3.95f, FrontAxle = 10.0f,
        TrailerAxles = -8.95f, TractorMass = 9000f;
    private const float TractorMiddle = (SemiFront + TractorBack) * 0.5f, TrailerMiddle = (SemiTrailerFront + SemiBack) * 0.5f;

    /// The semi's tractor: chassis, hood, cab with its glass and roof, sleeper, its fifth wheel, front and drive axles.
    private static void Semi(Builder b)
    {
        b.Solid(Builder.Trim, Sym(0.55f, 0.55f, TractorBack, 1.00f, SemiFront));
        b.Solid(Builder.Trim, Sym(0.60f, 1.00f, FifthWheel - 0.55f, 1.20f, FifthWheel + 0.55f));
        b.Solid(Builder.Paint, Sym(1.10f, 0.90f, 8.60f, 1.95f, SemiFront, top: 0.95f));
        b.Solid(Builder.Paint, Sym(1.25f, 0.90f, 6.40f, 2.10f, 8.60f));
        b.Solid(Builder.Glass, Hex(1.25f, 2.10f, 6.45f, 8.55f, 1.15f, 2.95f, 6.50f, 8.25f));
        b.Solid(Builder.Paint, Sym(1.14f, 2.94f, 6.50f, 3.02f, 8.24f));
        b.Solid(Builder.Paint, Sym(1.25f, 0.90f, 5.00f, 3.40f, 6.40f));
        Trim(b, 1.10f, 0.50f, SemiFront, atBack: false);
        Wheels(b, 0.52f, 0.30f, 1.15f, FrontAxle, FifthWheel + 0.55f, FifthWheel - 0.55f);
    }

    /// The semi's trailer: its box, on its bogie at the back, its front resting on the tractor's fifth wheel.
    private static void SemiTrailer(Builder b)
    {
        b.Solid(Builder.Body, Sym(1.27f, 1.25f, SemiBack, 4.10f, SemiTrailerFront));
        b.Solid(Builder.Trim, Sym(0.50f, 0.55f, SemiBack + 0.10f, 1.25f, -6.80f));
        Trim(b, 1.10f, 0.50f, SemiTrailerFront, rear: SemiBack, atFront: false);
        Wheels(b, 0.52f, 0.30f, 1.15f, TrailerAxles + 0.65f, TrailerAxles - 0.65f);
    }

    /// Bumpers front and back, headlamps and tail lamps (each end where it's wanted).
    private static void Trim(Builder b, float half, float low, float front, float? rear = null, bool atFront = true, bool atBack = true)
    {
        var back = rear ?? -front;
        if (atFront)
            b.Solid(Builder.Trim, Sym(half, low, front - 0.12f, low + 0.22f, front + 0.04f));
        if (atBack)
            b.Solid(Builder.Trim, Sym(half, low, back - 0.04f, low + 0.22f, back + 0.12f));
        foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
        {
            var x = side * (half - 0.25f);
            if (atFront)
                b.Solid(Builder.Lamp, Span(x - 0.18f, x + 0.18f, low + 0.30f, front - 0.02f, low + 0.45f, front + 0.06f));
            if (atBack)
                b.Solid(Builder.Tail, Span(x - 0.15f, x + 0.15f, low + 0.30f, back - 0.06f, low + 0.48f, back + 0.02f));
        }
    }

    /// Wheels each side at each axle's place along it (z), their middles their radius up, inside its sides.
    private static void Wheels(Builder b, float radius, float width, float half, params float[] axles)
    {
        foreach (var z in axles)
            foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
                b.Wheel(new Vector3(side * (half - width * 0.5f), radius, z), radius, width);
    }

    /// A box as wide as half either side of the middle, from low to high and back to front; its top's sides drawn in to top (each
    /// side), where it's given.
    private static Vector3[] Sym(float half, float low, float back, float high, float front, float? top = null) =>
        Hex(half, low, back, front, top ?? half, high, back, front);

    /// A box from one side (x) to the other, low to high, back to front.
    private static Vector3[] Span(float x0, float x1, float low, float back, float high, float front) =>
    [
        new(x1, low, back), new(x0, low, back), new(x0, low, front), new(x1, low, front),
        new(x1, high, back), new(x0, high, back), new(x0, high, front), new(x1, high, front),
    ];

    /// A solid with its bottom half-width, height, back and front, and its top's (a cabin narrowing and shorter at its roof).
    private static Vector3[] Hex(float halfLow, float low, float backLow, float frontLow, float halfHigh, float high, float backHigh, float frontHigh) =>
    [
        new(halfLow, low, backLow), new(-halfLow, low, backLow), new(-halfLow, low, frontLow), new(halfLow, low, frontLow),
        new(halfHigh, high, backHigh), new(-halfHigh, high, backHigh), new(-halfHigh, high, frontHigh), new(halfHigh, high, frontHigh),
    ];

    /// A vehicle's triangles by material, and the .glb they make.
    private sealed class Builder(Vector3 paint, float metal)
    {
        public const int Paint = 0, Glass = 1, Trim = 2, Lamp = 3, Tail = 4, Rubber = 5, Body = 6;

        /// Where along it (z) its model's origin goes: everything's moved back by this.
        public float Shift { get; init; }

        private readonly (List<Vector3> P, List<Vector3> N, List<uint> I)[] _parts = [.. Enumerable.Range(0, 7).Select(_ => (new List<Vector3>(), new List<Vector3>(), new List<uint>()))];

        /// A solid of eight corners (its bottom four then its top four, each round the same way), each face flat, facing out.
        public void Solid(int material, Vector3[] c)
        {
            var middle = c.Aggregate(Vector3.Zero, (s, v) => s + v) / 8f;
            ReadOnlySpan<(int, int, int, int)> faces = [(0, 1, 2, 3), (4, 7, 6, 5), (0, 4, 5, 1), (1, 5, 6, 2), (2, 6, 7, 3), (3, 7, 4, 0)];
            foreach (var (a, b, cc, d) in faces)
                Quad(material, c[a], c[b], c[cc], c[d], middle);
        }

        /// A wheel: a cylinder across the vehicle (x), its tyre and its two sides.
        public void Wheel(Vector3 at, float radius, float width)
        {
            const int sides = 14;
            var (left, right) = (at + Vector3.UnitX * (width * 0.5f), at - Vector3.UnitX * (width * 0.5f));
            Vector3 Rim(Vector3 face, int k) => face + new Vector3(0f, MathF.Sin(k * MathF.Tau / sides), MathF.Cos(k * MathF.Tau / sides)) * radius;
            for (var k = 0; k < sides; k++)
            {
                Quad(Rubber, Rim(right, k), Rim(left, k), Rim(left, k + 1), Rim(right, k + 1), at);
                Triangle(Rubber, left, Rim(left, k), Rim(left, k + 1), at);
                Triangle(Rubber, right, Rim(right, k + 1), Rim(right, k), at);
            }
        }

        private void Quad(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 inside)
        {
            Triangle(material, a, b, c, inside);
            Triangle(material, a, c, d, inside);
        }

        /// A triangle, its corners turned so it faces away from inside (glTF's front: its corners anticlockwise seen from in front).
        private void Triangle(int material, Vector3 a, Vector3 b, Vector3 c, Vector3 inside)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-12f)
                return;
            n = Vector3.Normalize(n);
            if (Vector3.Dot(n, (a + b + c) / 3f - inside) < 0f)
                (b, c, n) = (c, b, -n);
            var (p, ns, i) = _parts[material];
            var first = (uint)p.Count;
            var shift = new Vector3(0f, 0f, Shift);
            p.AddRange([a - shift, b - shift, c - shift]);
            ns.AddRange([n, n, n]);
            i.AddRange([first, first + 1, first + 2]);
        }

        /// The file: a .glb of one node (Body), one mesh, a primitive for each material used.
        public byte[] Glb()
        {
            var bin = new MemoryStream();
            var views = new List<object>();
            var accessors = new List<object>();
            var primitives = new List<object>();
            var materials = new List<object>();
            int View(byte[] data)
            {
                while (bin.Length % 4 != 0)
                    bin.WriteByte(0);
                views.Add(new { buffer = 0, byteOffset = bin.Length, byteLength = data.Length });
                bin.Write(data);
                return views.Count - 1;
            }

            static byte[] Bytes<T>(IEnumerable<T> values, Func<T, IEnumerable<float>> floats) =>
                [.. values.SelectMany(floats).SelectMany(BitConverter.GetBytes)];

            for (var m = 0; m < _parts.Length; m++)
            {
                var (p, n, i) = _parts[m];
                if (i.Count == 0)
                    continue;
                var (min, max) = (p.Aggregate(Vector3.Min), p.Aggregate(Vector3.Max));
                accessors.Add(new { bufferView = View(Bytes(p, v => new[] { v.X, v.Y, v.Z })), componentType = 5126, count = p.Count, type = "VEC3",
                    min = new[] { min.X, min.Y, min.Z }, max = new[] { max.X, max.Y, max.Z } });
                var position = accessors.Count - 1;
                accessors.Add(new { bufferView = View(Bytes(n, v => new[] { v.X, v.Y, v.Z })), componentType = 5126, count = n.Count, type = "VEC3" });
                var normal = accessors.Count - 1;
                accessors.Add(new { bufferView = View(new byte[p.Count * 8]), componentType = 5126, count = p.Count, type = "VEC2" });
                var uv = accessors.Count - 1;
                accessors.Add(new { bufferView = View([.. i.SelectMany(BitConverter.GetBytes)]), componentType = 5125, count = i.Count, type = "SCALAR" });
                var indices = accessors.Count - 1;
                materials.Add(Material(m));
                primitives.Add(new { attributes = new Dictionary<string, int> { ["POSITION"] = position, ["NORMAL"] = normal, ["TEXCOORD_0"] = uv }, indices,
                    material = materials.Count - 1 });
            }

            while (bin.Length % 4 != 0)
                bin.WriteByte(0);
            var gltf = new
            {
                asset = new { version = "2.0", generator = "Highball road vehicles" },
                scene = 0,
                scenes = new[] { new { nodes = new[] { 0 } } },
                nodes = new[] { new { name = "Body", mesh = 0 } },
                meshes = new[] { new { primitives } },
                materials, accessors, bufferViews = views,
                buffers = new[] { new { byteLength = bin.Length } },
            };
            var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(gltf));
            var jsonPadded = (json.Length + 3) / 4 * 4;
            var body = bin.ToArray();
            using var file = new MemoryStream();
            using var w = new BinaryWriter(file);
            w.Write(0x46546C67u);
            w.Write(2u);
            w.Write((uint)(12 + 8 + jsonPadded + 8 + body.Length));
            w.Write((uint)jsonPadded);
            w.Write(0x4E4F534Au);
            w.Write(json);
            for (var k = json.Length; k < jsonPadded; k++)
                w.Write((byte)' ');
            w.Write((uint)body.Length);
            w.Write(0x004E4942u);
            w.Write(body);
            w.Flush();
            return file.ToArray();
        }

        /// A material's colour, roughness and metalness (glass seen through).
        private object Material(int m)
        {
            var (name, colour, alpha, rough, metallic) = m switch
            {
                Paint => ("Paint", paint, 1f, 0.35f, metal),
                Glass => ("Glass", new Vector3(0.02f, 0.025f, 0.03f), 0.55f, 0.05f, 0f),
                Trim => ("Trim", new Vector3(0.015f, 0.015f, 0.015f), 1f, 0.7f, 0f),
                Lamp => ("Lamp", new Vector3(0.9f, 0.9f, 0.85f), 1f, 0.1f, 0f),
                Tail => ("Tail", new Vector3(0.5f, 0.01f, 0.01f), 1f, 0.15f, 0f),
                Rubber => ("Rubber", new Vector3(0.012f, 0.012f, 0.012f), 1f, 0.9f, 0f),
                _ => ("Box", new Vector3(0.75f, 0.75f, 0.73f), 1f, 0.5f, 0.2f),
            };
            return alpha < 1f
                ? new { name, pbrMetallicRoughness = new { baseColorFactor = new[] { colour.X, colour.Y, colour.Z, alpha }, roughnessFactor = rough, metallicFactor = metallic }, alphaMode = "BLEND" }
                : (object)new { name, pbrMetallicRoughness = new { baseColorFactor = new[] { colour.X, colour.Y, colour.Z, 1f }, roughnessFactor = rough, metallicFactor = metallic } };
        }
    }
}
