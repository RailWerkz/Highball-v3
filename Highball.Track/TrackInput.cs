using System.Globalization;
using System.Text.Json;

namespace Highball.Track;

/// Road classes, biggest first (OpenStreetMap's highway=*), as a road way's Class.
public enum RoadClass { Highway, Major, Minor, Local, Service }

/// Rail classes, from OpenStreetMap's railway=, usage= and service= tags, as a rail way's Class.
public enum RailClass { Main, Branch, Industrial, Yard, Transit, NarrowGauge, Disused }

/// The tags on a way that the track build reads, beyond OpenStreetMap's own.
public static class TrackTags
{
    /// A yard's map way once it's cleared to be laid by hand: it isn't built, only followed.
    public const string Guide = "highball:guide";

    /// Track laid by hand along a guide: it's already what it should be, so it isn't fitted.
    public const string Exact = "highball:exact";

    /// What a track's laid on (TrackBed's name), and how high above the ground in metres, if set by hand.
    public const string Bed = "highball:bed";
    public const string BedHeight = "highball:bedheight";

    /// Heights pinned by hand at a rail way's nodes: "node=metres;node=metres" (NetworkLines.Pins.cs).
    public const string Heights = "highball:heights";

    /// How a track looks, chosen by hand (the editor's Inspector): the materials its ballast, its rails' sides and their tops are laid
    /// with (any under Content/Materials, by id: "Terrain/Rocks022"), and whether an oil absorbent mat lies on it ("yes"). None of them
    /// changes where the track runs.
    public const string Ballast = "highball:ballast";
    public const string RailSide = "highball:railside";
    public const string RailTop = "highball:railtop";
    public const string Mat = "highball:mat";

    /// Put on a mapped track's mark on the ground (a road-like line drawn where the track would go until it's laid by hand).
    public const string TrackMark = "highball:trackmark";

    /// Mapped rail that isn't built but marked on the ground: a guide, or any OpenStreetMap rail way not laid by hand.
    public static bool IsGuide(Way way) => way.Tags.ContainsKey(Guide) || (way.Rail && way.Id > 0 && !way.Tags.ContainsKey(Exact));

    /// A way's pinned heights by node (Heights).
    public static Dictionary<long, float> PinsOf(Way way)
    {
        var pins = new Dictionary<long, float>();
        if (!way.Tags.TryGetValue(Heights, out var text))
            return pins;
        foreach (var entry in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = entry.IndexOf('=');
            if (at > 0 && long.TryParse(entry.AsSpan(0, at), NumberStyles.Integer, CultureInfo.InvariantCulture, out var node) &&
                float.TryParse(entry.AsSpan(at + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var metres) && float.IsFinite(metres))
                pins[node] = metres;
        }

        return pins;
    }
}

/// The standard switch sizes: frog numbers and their lead curves' radii (US practice).
public static class TurnoutSizes
{
    public static readonly (int Number, float Radius)[] Sizes = [(6, 80f), (7, 112f), (8, 145f), (10, 237f), (15, 500f), (20, 890f)];

    public static float RadiusOf(int number) => Sizes.First(s => s.Number == number).Radius;

    /// A switch size chosen as this is left as it was mapped, built procedurally.
    public const int AsMapped = 0;
}

/// What a switch could be fitted to, from TurnoutFitting: the size it picks by itself (null if none fits), the sizes with room
/// before the next junction, the size chosen by hand, if any, and why nothing fits, if nothing does. Reach: how far along the
/// diverging track its curve ends; ReachByHand: whether that was set by hand.
public sealed record SwitchOptions(int? Auto, int[] Fits, int? Chosen, string? Why = null, float? Reach = null, bool ReachByHand = false);

/// A grade crossing placed on the route: where (degrees), the way its road runs (degrees from +X towards +Z) and the road's width.
public sealed record GradeCrossing(long Id, double Lat, double Lon, double Heading, float Width);

/// One straight or arc of a line's shape (TrackPiece): where along it a point is, and which way it heads there.
public static class TrackPieces
{
    public static (double X, double Z) At(this TrackPiece piece, double u)
    {
        if (Math.Abs(piece.Curvature) < 1e-9)
            return (piece.X + Math.Cos(piece.Heading) * u, piece.Z + Math.Sin(piece.Heading) * u);
        var end = piece.Heading + piece.Curvature * u;
        return (piece.X + (Math.Sin(end) - Math.Sin(piece.Heading)) / piece.Curvature, piece.Z - (Math.Cos(end) - Math.Cos(piece.Heading)) / piece.Curvature);
    }

    public static double HeadingAt(this TrackPiece piece, double u) => piece.Heading + piece.Curvature * u;
}

/// A hash that comes out the same in every run (.NET's own is seeded afresh each time): FNV-1a, 64 bit. Lines' keys and names.
internal struct StableHash
{
    public ulong Value { get; private set; } = 14695981039346656037UL;

    public StableHash()
    {
    }

    public void Add(long value)
    {
        for (var i = 0; i < 8; i++)
            Value = (Value ^ ((ulong)value >> (i * 8) & 0xFF)) * 1099511628211UL;
    }

    public void Add(double value) => Add(BitConverter.DoubleToInt64Bits(value));

    public void Add(string value)
    {
        foreach (var c in value)
            Add((long)c);
        Add(-1L);
    }
}

/// Everything the track's built from, read out of the route: its ways and tagged nodes (by id), the switch sizes and curves set
/// by hand, the lines shaped by hand, the bridges' hand settings and the grade crossings, with the plane and the terrain's grid.
public sealed class TrackInput
{
    public required RouteProjection Projection { get; init; }
    /// The terrain tiles' size (the route's cells), metres, their samples a side and the spacing between them.
    public required double TileSize { get; init; }
    public required int Samples { get; init; }
    public required float Spacing { get; init; }
    /// The built tiles: only lines over them are laid.
    public required HashSet<CellId> Built { get; init; }
    /// In id order.
    public required IReadOnlyList<Way> Ways { get; init; }
    public required IReadOnlyDictionary<long, TaggedNode> Nodes { get; init; }
    public required IReadOnlyDictionary<long, int> SwitchSizes { get; init; }
    public required IReadOnlyDictionary<long, float> SwitchCurves { get; init; }
    /// By the line's key.
    public required IReadOnlyDictionary<long, Alignment> Shapes { get; init; }
    public required IReadOnlyDictionary<long, BridgeEdit> BridgeEdits { get; init; }
    public required IReadOnlyList<GradeCrossing> Crossings { get; init; }
    /// Only the ways round an edit (LocalTrack): a hand shape whose line isn't among them is elsewhere, not lost.
    public bool Partial { get; init; }

    private static readonly JsonSerializerOptions Json = new();

    /// ways: only those it takes (round an edit, LocalTrack); every one if null.
    public static TrackInput From(RouteState route, ITerrainHeights terrain, Func<Way, bool>? ways = null)
    {
        var bridges = new Dictionary<long, BridgeEdit>();
        var crossings = new List<GradeCrossing>();
        // (Carried as v2 wrote them: each file's items in its own order, the last of a bridge's settings winning.)
        foreach (var item in route.AllItems.Where(i => i.Kind is "bridge" or "object").OrderBy(i => i.Kind).ThenBy(i => i.Order))
        {
            if (item.Kind == "bridge")
            {
                if (JsonSerializer.Deserialize<BridgeEdit>(item.Json, Json) is { } edit)
                    bridges[edit.Key] = edit;
                continue;
            }

            using var doc = JsonDocument.Parse(item.Json);
            var o = doc.RootElement;
            if (o.TryGetProperty("Kind"u8, out var kind) && kind.GetInt32() == GradeCrossingKind)
                crossings.Add(new GradeCrossing(o.GetProperty("Id"u8).GetInt64(), o.GetProperty("Lat"u8).GetDouble(), o.GetProperty("Lon"u8).GetDouble(),
                    o.GetProperty("Heading"u8).GetDouble(), o.TryGetProperty("Width"u8, out var width) ? width.GetSingle() : 0f));
        }

        return new TrackInput
        {
            Projection = route.Projection,
            TileSize = route.Info.CellSize,
            Samples = terrain.Samples,
            Spacing = terrain.Spacing,
            Built = [.. terrain.Tiles],
            Ways = [.. route.AllWays.Where(w => ways?.Invoke(w) ?? true).OrderBy(w => w.Id)],
            Nodes = route.AllNodes.ToDictionary(n => n.Id),
            SwitchSizes = route.AllSwitchSizes.ToDictionary(s => s.Key, s => s.Value),
            SwitchCurves = route.AllSwitchCurves.ToDictionary(s => s.Key, s => s.Value),
            Shapes = route.AllShapes.ToDictionary(s => s.Key, s => Alignment.Restored(s.Pieces, s.U)),
            BridgeEdits = bridges,
            Crossings = crossings,
            Partial = ways is not null,
        };
    }

    /// v2's PlacedKind.GradeCrossing, as its objects carry it.
    private const int GradeCrossingKind = 2;
}
