namespace Highball.Session;

/// What travels between a player's game and the server. Every message is a byte array whose first byte is
/// Session.UserBase + one of the ids below (NetWriter.Begin adds it, NetReader.MessageId takes it off).
///
///   Hello     player → server   protocol version, player name
///   Welcome   server → player   the player's id, then the whole state as it stands (its seq and bytes)
///   Refused   server → player   why it can't join (version, full); the link is closed after it
///   Command   player → server   the player's own number for it (clientSeq), its kind, its body
///   Applied   server → everyone the command's place in the one order everyone applies (seq), who sent it, their
///                               clientSeq, its kind, its body
///   Rejected  server → player   a command of theirs the server refused: their clientSeq and why
///   Checksum  server → everyone the state's hash at a seq, so every game can tell it agrees with the server
///   Resync    player → server   asks for the whole state again (after a checksum that didn't agree)
///   Snapshot  server → player   the whole state: its seq and bytes
///
/// Everything above goes reliable and in order, so a game sees Applied and Checksum exactly in the server's order and
/// can compare a checksum against its own state the moment it arrives. Unreliable messages (train positions, later)
/// never change the shared state.
public static class Protocol
{
    /// Bumped whenever a message or the state changes shape.
    public const int Version = 1;

    /// The port a server listens on unless told otherwise.
    public const int DefaultPort = 27960;

    /// The server's fixed step: everything shared moves on these ticks, the same on every machine.
    public const int TicksPerSecond = 30;
    public const double TickSeconds = 1.0 / TicksPerSecond;

    /// How often the server sends the state's hash, in ticks (once a second), and also after any tick that changed it.
    public const int ChecksumEveryTicks = TicksPerSecond;

    public const int MaxPlayers = 32;

    public const byte Hello = 1, Welcome = 2, Refused = 3, Command = 4, Applied = 5, Rejected = 6, Checksum = 7, Resync = 8, Snapshot = 9;

    /// The author of commands the server makes itself (a player joining, leaving).
    public const int ServerAuthor = 0;
}
