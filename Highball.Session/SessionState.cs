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

    public void Write(NetWriter w)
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

    public SessionState Clone() => FromBytes(ToBytes());

    /// FNV-1a over the state's bytes: equal on two machines exactly when their states are.
    public ulong Hash() => Fnv(ToBytes());

    internal static ulong Fnv(ReadOnlySpan<byte> bytes)
    {
        var hash = 14695981039346656037UL;
        foreach (var b in bytes)
            hash = (hash ^ b) * 1099511628211UL;
        return hash;
    }
}
