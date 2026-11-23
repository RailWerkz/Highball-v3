using Highball.Session.Route;
using RailWerkz.Network;

namespace Highball.Session;

/// A player in the session, as everyone sees them.
public sealed record PlayerInfo(int Id, string Name);

/// Everything every player shares, and nothing else: changed only by commands applied in the server's order, so
/// every game that has applied the same commands holds exactly the same state, down to the byte (Hash).
///
/// It grows as the game does (the route, its track, switches, trains...). Two rules keep it safe to share:
///  - write and read every field, in a fixed order (sorted collections, never hash order), and
///  - only commands change it (never a timer, a random number or the local clock).
public sealed class SessionState
{
    /// How many commands have been applied: the seq of the last one.
    public ulong Seq { get; internal set; }

    public string RouteTitle { get; set; } = string.Empty;

    /// The players in the session, by id.
    public SortedDictionary<int, PlayerInfo> Players { get; } = [];

    /// The route being played or edited: its track, switches and everything placed on it, cell by cell.
    public RouteState Route { get; set; } = RouteState.Empty();

    public void Write(NetWriter w)
    {
        WriteHead(w);
        Route.Write(w);
    }

    /// Everything but the route.
    private void WriteHead(NetWriter w)
    {
        w.U64(Seq).LongStr(RouteTitle);
        w.I32(Players.Count);
        foreach (var player in Players.Values)
            w.I32(player.Id).LongStr(player.Name);
    }

    public static SessionState Read(ref NetReader r)
    {
        var state = new SessionState { Seq = r.U64(), RouteTitle = r.LongStr() };
        var count = r.I32();
        for (var i = 0; i < count && !r.Overrun; i++)
        {
            var player = new PlayerInfo(r.I32(), r.LongStr());
            state.Players[player.Id] = player;
        }

        state.Route = RouteState.Read(ref r);
        return state;
    }

    public byte[] ToBytes()
    {
        var w = new NetWriter().Reset();
        Write(w);
        return w.ToArray();
    }

    public static SessionState FromBytes(ReadOnlySpan<byte> bytes)
    {
        var r = NetReader.Raw(bytes);
        var state = Read(ref r);
        if (!r.Complete)
            throw new InvalidDataException("Session state: the bytes don't hold exactly one state.");
        return state;
    }

    /// A copy sharing the route's cells (never changed in place), so it costs nothing like the route's size.
    public SessionState Clone()
    {
        var copy = new SessionState { Seq = Seq, RouteTitle = RouteTitle, Route = Route.Clone() };
        foreach (var (id, player) in Players)
            copy.Players[id] = player;
        return copy;
    }

    /// Equal on two machines exactly when their states are: the head's bytes and the route's hash (put together from
    /// each cell's, worked out once per cell), so it stays cheap however big the route.
    public ulong Hash()
    {
        var w = new NetWriter().Reset();
        WriteHead(w);
        w.U64(Route.Hash());
        return Fnv(w.Span);
    }

    internal static ulong Fnv(ReadOnlySpan<byte> bytes)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in bytes)
            hash = (hash ^ b) * 1099511628211UL;
        return hash;
    }
}
