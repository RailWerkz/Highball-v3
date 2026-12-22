using System.Globalization;
using RailWerkz.Core.IO;

namespace Highball.World;

/// A pole, tower or lamp as OpenStreetMap has it, in the route's metres (x east, z south): its node's id, what it is (Kind), its place
/// along its line among the line's poles (Ordinal: none, -1, for a bend in the line that isn't a pole, or a lamp), and what's tagged on it.
public sealed record UtilityPole(long Id, double X, double Z, UtilityPoleKind Kind, int Ordinal, string? Material, string? Structure, string? Design,
    string? Mount);

public enum UtilityPoleKind : byte { Pole, Tower, Portal, TelecomPole, Lamp, Bend }

public enum UtilityLineKind : byte { Line, MinorLine, Telecom }

/// A power or telephone line as OpenStreetMap has it, the stretch of it in a tile and a point past each end (so its guide runs on into
/// the next tile): its way's id, kind, voltage (the highest tagged, volts; 0 untagged), name and operator, and its points in order.
public sealed record UtilityLine(long Id, UtilityLineKind Kind, int Voltage, string? Name, string? Operator, UtilityPole[] Poles);

/// A tile's power lines, telephone lines, and the poles and street lamps on none of them (Loose), from OpenStreetMap (Utilities.bin, fetched for the 1 m tiles: UtilityFetch),
/// shown in the editor as guides to place poles by (UtilityGuides.bin, baked from them: Guides): a dashed line along each line, a
/// marker at each pole and lamp, coloured by the model it'd be (ModelFor).
public sealed record UtilityTile(List<UtilityLine> Lines, List<UtilityPole> Loose)
{
    public const string FileName = "Utilities.bin", GuidesFileName = "UtilityGuides.bin";

    /// The guides' looks (guide.frag): a line's (transmission, 40 kV, distribution, telephone), then a marker's (the same, then a lamp).
    public const int LineLook = 9, MarkerLook = 13;

    /// How far a marker reaches each way from its pole, metres.
    private const float MarkerHalf = 1.2f;

    /// Utilities.bin, deflated: "HBU1", its lines (each its id, kind, voltage, name, operator, and its points), its loose poles and lamps.
    public static void Write(string path, UtilityTile tile)
    {
        using var w = Files.CreateDeflated(path, "HBU1"u8);
        w.Write(tile.Lines.Count);
        foreach (var line in tile.Lines)
        {
            w.Write(line.Id);
            w.Write((byte)line.Kind);
            w.Write(line.Voltage);
            w.Write(line.Name ?? "");
            w.Write(line.Operator ?? "");
            w.Write(line.Poles.Length);
            foreach (var pole in line.Poles)
                WritePole(w, pole);
        }

        w.Write(tile.Loose.Count);
        foreach (var pole in tile.Loose)
            WritePole(w, pole);
    }

    public static UtilityTile Read(string path)
    {
        using var r = Files.OpenDeflated(path, "HBU1"u8);
        var lines = new List<UtilityLine>();
        for (var n = r.ReadInt32(); n > 0; n--)
        {
            var (id, kind, voltage, name, owner) = (r.ReadInt64(), (UtilityLineKind)r.ReadByte(), r.ReadInt32(), r.ReadString(), r.ReadString());
            var poles = new UtilityPole[r.ReadInt32()];
            for (var k = 0; k < poles.Length; k++)
                poles[k] = ReadPole(r);
            lines.Add(new UtilityLine(id, kind, voltage, name.Length > 0 ? name : null, owner.Length > 0 ? owner : null, poles));
        }

        var loose = new List<UtilityPole>();
        for (var n = r.ReadInt32(); n > 0; n--)
            loose.Add(ReadPole(r));
        return new UtilityTile(lines, loose);
    }

    private static void WritePole(BinaryWriter w, UtilityPole pole)
    {
        w.Write(pole.Id);
        w.Write(pole.X);
        w.Write(pole.Z);
        w.Write((byte)pole.Kind);
        w.Write(pole.Ordinal);
        foreach (var tag in (ReadOnlySpan<string?>)[pole.Material, pole.Structure, pole.Design, pole.Mount])
            w.Write(tag ?? "");
    }

    private static UtilityPole ReadPole(BinaryReader r)
    {
        var (id, x, z, kind, ordinal) = (r.ReadInt64(), r.ReadDouble(), r.ReadDouble(), (UtilityPoleKind)r.ReadByte(), r.ReadInt32());
        string? Tag() => r.ReadString() is { Length: > 0 } s ? s : null;
        return new UtilityPole(id, x, z, kind, ordinal, Tag(), Tag(), Tag(), Tag());
    }

    /// A line's voltage tag as its highest voltage (volts; "40000;13200" is 40000): 0 if it has none.
    public static int VoltageOf(string? tag) =>
        tag?.Split(';', ',').Select(v => int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var volts) ? volts : 0)
            .DefaultIfEmpty(0).Max() ?? 0;

    /// The model a line's poles are drawn as by its kind and voltage: 0 transmission (100 kV and up), 1 subtransmission (25 kV up to
    /// 100 kV), 2 distribution (under 25 kV), 3 telephone. Untagged, a minor line's distribution and a line subtransmission.
    public static int ClassOf(UtilityLine line) => line.Kind switch
    {
        UtilityLineKind.Telecom => 3,
        _ when line.Voltage >= 100_000 => 0,
        _ when line.Voltage >= 25_000 => 1,
        _ when line.Voltage > 0 => 2,
        UtilityLineKind.MinorLine => 2,
        _ => 1,
    };

    /// The model a pole is most like, for its marker's colour (what's placed is the model picked): a tower a lattice tower; a steel or tubular pole, or one on a line of 100 kV and up, a
    /// monopole; a pole on a line of 25 kV up to 100 kV the 40 kV wood pole; under that the distribution pole; a telephone pole the
    /// telephone pole; a lamp on a high mast the yard tower, any other the cobra head. None for a portal (a substation's gantry) or a bend.
    public static string? ModelFor(UtilityLine? line, UtilityPole pole)
    {
        switch (pole.Kind)
        {
            case UtilityPoleKind.Lamp:
                return pole.Mount == "high_mast" ? "light_yard_mast" : "light_cobra";
            case UtilityPoleKind.Tower:
                return "pole_lattice";
            case UtilityPoleKind.TelecomPole:
                return "pole_telecom";
            case UtilityPoleKind.Pole:
                if (pole.Structure == "tubular" || pole.Material is "steel" or "metal")
                    return "pole_monopole";
                return (line is null ? 2 : ClassOf(line)) switch
                {
                    0 => "pole_monopole",
                    1 => "pole_40kv",
                    3 => "pole_telecom",
                    _ => "pole_distribution",
                };
            default:
                return null;
        }
    }

    /// Which of the guides' classes a model is (its colour): transmission, 40 kV, distribution, telephone, lamp.
    private static int ClassOfModel(string model) => model switch
    {
        "pole_lattice" or "pole_monopole" => 0,
        "pole_40kv" => 1,
        "pole_distribution" => 2,
        "pole_telecom" => 3,
        _ => 4,
    };

    /// What a pole is, as OpenStreetMap says, in a line: its kind, its line's voltage, its material and structure, and its operator.
    public static string Describe(UtilityLine? line, UtilityPole pole)
    {
        var parts = new List<string>();
        parts.Add(pole.Kind switch
        {
            UtilityPoleKind.Tower => "Tower",
            UtilityPoleKind.TelecomPole => "Telephone pole",
            UtilityPoleKind.Lamp => "Street lamp",
            UtilityPoleKind.Portal => "Portal",
            _ => "Pole",
        });
        if (line is { Voltage: > 0 })
            parts.Add(line.Voltage >= 1000 ? $"{line.Voltage / 1000.0:0.#} kV" : $"{line.Voltage} V");
        else if (line is { Kind: UtilityLineKind.MinorLine })
            parts.Add("minor line");
        foreach (var tag in (ReadOnlySpan<string?>)[pole.Material, pole.Structure, pole.Design, pole.Mount?.Replace('_', ' ')])
            if (tag is not null)
                parts.Add(tag.Replace('_', ' '));
        if (pole.Kind is UtilityPoleKind.Tower or UtilityPoleKind.Pole && pole is { Material: null, Structure: null, Design: null })
            parts.Add("no structure tag");
        if (line?.Operator is { } owner)
            parts.Add(owner);
        return string.Join(" · ", parts);
    }

    /// The tile's guides as ways to bake (TrackGuides.Bake: metres from its south-west corner, y north), each with its look: a dashed line
    /// along each line, and a short square ribbon (a marker) at each of its poles and lamps that'd be placed, coloured by its model.
    public List<(TileWay Way, int Look)> Guides(Tile tile)
    {
        var (x0, y0) = (tile.I * Tiles.Size, tile.J * Tiles.Size);
        var ways = new List<(TileWay, int)>();
        bool In(UtilityPole p) => Tiles.Under(p.X, p.Z) == tile;
        void Marker(UtilityPole p, string model)
        {
            var (x, y) = ((float)(p.X - x0), (float)(-p.Z - y0));
            ways.Add((new TileWay(p.Id, 0, [x - MarkerHalf, y, x + MarkerHalf, y]), MarkerLook + ClassOfModel(model)));
        }

        // (A pole two lines share marked once, as the higher voltage line's.)
        var marked = new HashSet<long>();
        foreach (var line in Lines.OrderBy(ClassOf))
            foreach (var pole in line.Poles)
                if (In(pole) && ModelFor(line, pole) is { } model && marked.Add(pole.Id))
                    Marker(pole, model);

        foreach (var line in Lines)
        {
            var points = new float[line.Poles.Length * 2];
            for (var k = 0; k < line.Poles.Length; k++)
                (points[2 * k], points[2 * k + 1]) = ((float)(line.Poles[k].X - x0), (float)(-line.Poles[k].Z - y0));
            if (points.Length >= 4)
                ways.Add((new TileWay(line.Id, 0, points), LineLook + ClassOf(line)));
        }

        foreach (var pole in Loose)
            if (In(pole) && ModelFor(null, pole) is { } model)
                Marker(pole, model);
        return ways;
    }
}
