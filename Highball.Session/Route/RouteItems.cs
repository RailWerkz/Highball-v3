using RailWerkz.Network;

namespace Highball.Session.Route;

/// The route's own facts: its name, where its plane is, how it's cut into cells, the next id for things laid by hand.
public sealed class RouteInfo
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Version { get; set; } = "0.0.1";

    /// The UTM zone the route's plane is laid out on (v2: Route.json's zone).
    public int Zone { get; set; }

    /// Where the route was started, in degrees (only shown; positions are on the zone's plane).
    public double OriginLat { get; set; }
    public double OriginLon { get; set; }

    /// Cells are this many metres square (v2's tiles: 2000).
    public double CellSize { get; set; } = 2000.0;

    /// The next id handed to a way or node laid by hand: they count down from -1 (v2: Ids.json).
    public long NextId { get; set; } = -1;

    public RouteInfo Clone() => (RouteInfo)MemberwiseClone();

    public void Write(NetWriter w) =>
        w.LongStr(Name).LongStr(Description).LongStr(Author).LongStr(Version).I32(Zone).F64(OriginLat).F64(OriginLon).F64(CellSize).I64(NextId);

    public static RouteInfo Read(ref NetReader r) => new()
    {
        Name = r.LongStr(), Description = r.LongStr(), Author = r.LongStr(), Version = r.LongStr(), Zone = r.I32(),
        OriginLat = r.F64(), OriginLon = r.F64(), CellSize = r.F64(), NextId = r.I64(),
    };
}

/// One line of the network: a track or a road, whole, as v2 kept it (an OpenStreetMap way, or one laid by hand with a
/// negative id). Its points are degrees, kept to the bit; node ids are shared where ways meet, which is how switches,
/// junctions and diamonds are found. Never changed in place: an edit makes a new one.
public sealed record Way(long Id, bool Rail, int Class, long[] Nodes, double[] Lat, double[] Lon, SortedDictionary<string, string> Tags)
{
    public void Write(NetWriter w)
    {
        w.I64(Id).Bool(Rail).I32(Class).I32(Nodes.Length);
        foreach (var n in Nodes)
            w.I64(n);
        w.I32(Lat.Length);
        foreach (var v in Lat)
            w.F64(v);
        w.I32(Lon.Length);
        foreach (var v in Lon)
            w.F64(v);
        RouteCodec.WriteTags(w, Tags);
    }

    public static Way Read(ref NetReader r)
    {
        var id = r.I64();
        var rail = r.Bool();
        var cls = r.I32();
        var nodes = new long[RouteCodec.Count(ref r, 8)];
        for (var i = 0; i < nodes.Length; i++)
            nodes[i] = r.I64();
        var lat = new double[RouteCodec.Count(ref r, 8)];
        for (var i = 0; i < lat.Length; i++)
            lat[i] = r.F64();
        var lon = new double[RouteCodec.Count(ref r, 8)];
        for (var i = 0; i < lon.Length; i++)
            lon[i] = r.F64();
        return new Way(id, rail, cls, nodes, lat, lon, RouteCodec.ReadTags(ref r));
    }
}

/// A node on the rail lines that's something itself: a switch, or a crossing of two tracks (a diamond), with its tags.
public sealed record TaggedNode(long Id, double Lat, double Lon, SortedDictionary<string, string> Tags)
{
    public void Write(NetWriter w)
    {
        w.I64(Id).F64(Lat).F64(Lon);
        RouteCodec.WriteTags(w, Tags);
    }

    public static TaggedNode Read(ref NetReader r) => new(r.I64(), r.F64(), r.F64(), RouteCodec.ReadTags(ref r));
}

/// One straight or arc of a line's shape: where it starts on the plane (metres), which way it heads (radians), how long it
/// is and how it curves (1/radius, signed). v2's TrackPiece, field for field.
public readonly record struct TrackPiece(double X, double Z, double Heading, double Length, double Curvature, bool Fitted);

/// A line shaped by hand: its pieces, and where along them each of its handles is (v2: TrackEdits.bin.gz).
public sealed record LineShape(long Key, TrackPiece[] Pieces, double[] U)
{
    public void Write(NetWriter w)
    {
        w.I64(Key).I32(Pieces.Length);
        foreach (var p in Pieces)
            w.F64(p.X).F64(p.Z).F64(p.Heading).F64(p.Length).F64(p.Curvature).Bool(p.Fitted);
        w.I32(U.Length);
        foreach (var u in U)
            w.F64(u);
    }

    public static LineShape Read(ref NetReader r)
    {
        var key = r.I64();
        var pieces = new TrackPiece[RouteCodec.Count(ref r, 41)];
        for (var i = 0; i < pieces.Length; i++)
            pieces[i] = new TrackPiece(r.F64(), r.F64(), r.F64(), r.F64(), r.F64(), r.Bool());
        var u = new double[RouteCodec.Count(ref r, 8)];
        for (var i = 0; i < u.Length; i++)
            u[i] = r.F64();
        return new LineShape(key, pieces, u);
    }
}

/// Something placed on the route that v3 hasn't rebuilt the tool for yet (a signal, a pole, a crossing, a bridge's
/// settings, a train left on the track, a circuit...), carried exactly as v2 wrote it: its kind, its place in v2's file,
/// and its JSON. When its tool comes back it gets a proper type of its own; until then nothing is lost.
public sealed record CarriedItem(string Kind, int Order, string Json)
{
    public void Write(NetWriter w) => w.LongStr(Kind).I32(Order).LongStr(Json);

    public static CarriedItem Read(ref NetReader r) => new(r.LongStr(), r.I32(), r.LongStr());
}

/// Hand edits to one terrain tile (v2: Tiles/I_J/Edits.bin.gz, its bytes as they were).
public sealed record TerrainEdit(CellId Tile, byte[] Data)
{
    public void Write(NetWriter w) => w.I32(Tile.I).I32(Tile.J).Bytes(Data);

    public static TerrainEdit Read(ref NetReader r) => new(new CellId(r.I32(), r.I32()), r.Bytes());
}

internal static class RouteCodec
{
    public static void WriteTags(NetWriter w, SortedDictionary<string, string> tags)
    {
        w.I32(tags.Count);
        foreach (var (key, value) in tags)
            w.LongStr(key).LongStr(value);
    }

    public static SortedDictionary<string, string> ReadTags(ref NetReader r)
    {
        var tags = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var count = Count(ref r, 8);
        for (var i = 0; i < count; i++)
            tags[r.LongStr()] = r.LongStr();
        return tags;
    }

    /// A count read back, refused if the bytes couldn't hold that many items of at least this size (a corrupt file).
    public static int Count(ref NetReader r, int leastBytes)
    {
        var count = r.I32();
        if (count < 0 || r.Overrun || (long)count * leastBytes > int.MaxValue)
            throw new InvalidDataException($"A route cell holds a count of {count}, which can't be right.");
        return count;
    }
}
