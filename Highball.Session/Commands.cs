using RailWerkz.Network;

namespace Highball.Session;

/// One change to the shared state: placing track, throwing a switch, renaming the route. Every change any player
/// (or the server) makes is a command, and a command is the only thing that changes SessionState:
///  - the player's game sends it and shows it at once (predicted);
///  - the server checks it against the state as it stands, applies it, and gives it the next seq;
///  - every game, the sender's too, applies it in seq order.
/// Single player is the same thing with the server on a thread of the game.
public interface ICommand
{
    ushort Kind { get; }

    void Write(NetWriter w);

    /// Why it can't be applied to this state by this author, or null when it can. Run by the server before applying,
    /// and by the sender's game before predicting. Must only read the state.
    string? Check(SessionState state, int author);

    /// Applies it. Only ever called after Check said yes, and must do the same on every machine (no clocks, no random
    /// numbers, no hash-ordered loops).
    void Apply(SessionState state, int author);
}

/// A command's kind number and how it's read back. A new command is one class implementing this, plus its line in
/// Commands.All.
public interface ICommand<TSelf> : ICommand where TSelf : ICommand<TSelf>
{
    static abstract ushort Id { get; }

    static abstract TSelf Read(ref NetReader r);

    ushort ICommand.Kind => TSelf.Id;
}

public static class Commands
{
    private delegate ICommand Reader(ref NetReader r);

    private static readonly Dictionary<ushort, Reader> Readers = [];

    /// Every command the game knows. Ids are part of the protocol: never reuse one (bump Protocol.Version instead).
    static Commands()
    {
        Add<PlayerJoined>();
        Add<PlayerLeft>();
        Add<SetRouteTitle>();
        Add<Route.AddWay>();
        Add<Route.RemoveWay>();
        Add<Route.RestoreWay>();
        Add<Route.SetTrack>();
    }

    private static readonly Dictionary<ushort, Type> Types = [];

    private static void Add<T>() where T : ICommand<T>
    {
        lock (Readers)
        {
            if (Types.TryGetValue(T.Id, out var taken))
            {
                if (taken == typeof(T))
                    return;
                throw new InvalidOperationException($"Command id {T.Id} is taken twice ({taken.Name}, {typeof(T).Name}).");
            }

            Types[T.Id] = typeof(T);
            Readers[T.Id] = static (ref NetReader r) => T.Read(ref r);
        }
    }

    /// The tests' own commands (ids from 60000 up).
    internal static void AddForTests<T>() where T : ICommand<T> => Add<T>();

    public static byte[] Encode(ICommand command)
    {
        var w = new NetWriter().Reset();
        command.Write(w);
        return w.ToArray();
    }

    /// The command of this kind in these bytes, or null if the kind is unknown or the bytes aren't exactly one of it.
    public static ICommand? Decode(ushort kind, ReadOnlySpan<byte> body)
    {
        Reader? read;
        lock (Readers)
            if (!Readers.TryGetValue(kind, out read))
                return null;

        var r = NetReader.Raw(body);
        var command = read(ref r);
        return r.Complete ? command : null;
    }
}

/// The server's: a player has joined.
public sealed record PlayerJoined(int Player, string Name) : ICommand<PlayerJoined>
{
    public static ushort Id => 1;

    public static PlayerJoined Read(ref NetReader r) => new(r.I32(), r.LongStr());

    public void Write(NetWriter w) => w.I32(Player).LongStr(Name);

    public string? Check(SessionState state, int author) =>
        author != Protocol.ServerAuthor ? "Only the server adds players."
        : state.Players.ContainsKey(Player) ? "That player is already here."
        : null;

    public void Apply(SessionState state, int author) => state.Players[Player] = new PlayerInfo(Player, Name);
}

/// The server's: a player has left.
public sealed record PlayerLeft(int Player) : ICommand<PlayerLeft>
{
    public static ushort Id => 2;

    public static PlayerLeft Read(ref NetReader r) => new(r.I32());

    public void Write(NetWriter w) => w.I32(Player);

    public string? Check(SessionState state, int author) =>
        author != Protocol.ServerAuthor ? "Only the server removes players."
        : !state.Players.ContainsKey(Player) ? "No such player."
        : null;

    public void Apply(SessionState state, int author) => state.Players.Remove(Player);
}

/// Renames the route. The first editing command: small, but it goes the whole way (predicted, checked, ordered,
/// applied everywhere) exactly as placing track will.
public sealed record SetRouteTitle(string Title) : ICommand<SetRouteTitle>
{
    public const int MaxLength = 64;

    public static ushort Id => 3;

    public static SetRouteTitle Read(ref NetReader r) => new(r.LongStr());

    public void Write(NetWriter w) => w.LongStr(Title);

    public string? Check(SessionState state, int author) =>
        string.IsNullOrWhiteSpace(Title) ? "The title is empty."
        : Title.Length > MaxLength ? $"The title is over {MaxLength} characters."
        : author != Protocol.ServerAuthor && !state.Players.ContainsKey(author) ? "Not a player here."
        : null;

    public void Apply(SessionState state, int author) => state.RouteTitle = Title;
}
