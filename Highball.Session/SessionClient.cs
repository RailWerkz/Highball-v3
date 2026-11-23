using RailWerkz.Core.Logging;
using RailWerkz.Network;

namespace Highball.Session;

/// A player's side of the session. It holds two states:
///  - Confirmed: exactly the server's, built only from what the server applied, in its order;
///  - View: Confirmed with this player's own commands the server hasn't answered yet laid on top, so what they do
///    shows at once, with no wait for the round trip.
/// When the server applies one of ours it moves from the pending list into Confirmed; when it rejects one, it's dropped
/// and View is rebuilt without it. Every checksum the server sends is compared with Confirmed on arrival; a
/// disagreement (which should never happen) is logged and the whole state fetched again.
public sealed class SessionClient : IDisposable
{
    public enum Phase { Connecting, Joining, Joined, Refused, Disconnected }

    private readonly IClientLink _link;
    private readonly string _name;
    private readonly List<LinkEvent> _events = [];
    private readonly NetWriter _writer = new();
    private readonly List<(uint Seq, ICommand Command)> _pending = [];
    private uint _nextSeq = 1;
    private bool _viewStale = true;
    private SessionState _view = new();

    public SessionClient(IClientLink link, string name)
    {
        _link = link;
        _name = name;
    }

    public Phase State { get; private set; } = Phase.Connecting;

    /// Why the server refused us or the link dropped.
    public string? Reason { get; private set; }

    /// Our player id, once joined.
    public int PlayerId { get; private set; }

    public SessionState Confirmed { get; private set; } = new();

    /// What to show: Confirmed plus our own commands still on their way.
    public SessionState View
    {
        get
        {
            if (_viewStale)
                RebuildView();
            return _view;
        }
    }

    public int PendingCount => _pending.Count;

    /// Checksums that agreed with the server, and ones that didn't.
    public int ChecksumsMatched { get; private set; }
    public int Desyncs { get; private set; }

    /// One of our commands the server refused, and why (shown to the player).
    public event Action<ICommand, string>? Rejected;

    /// Anything from the server changed Confirmed.
    public event Action? Changed;

    public bool Joined => State == Phase.Joined;

    /// Sends a command and shows it at once. False (and why) if it's refused here already, against what we show.
    public bool Submit(ICommand command, out string? why)
    {
        why = State != Phase.Joined ? "Not in a session." : command.Check(View, PlayerId);
        if (why is not null)
            return false;

        var seq = _nextSeq++;
        _pending.Add((seq, command));
        _viewStale = true;
        Send(_writer.Begin(Protocol.Command).U32(seq).U16(command.Kind).Bytes(Commands.Encode(command)));
        return true;
    }

    /// Takes in everything that arrived. Call once a frame.
    public void Update()
    {
        _events.Clear();
        _link.Poll(_events);
        foreach (var e in _events)
        {
            switch (e.Kind)
            {
                case LinkEventKind.Connected:
                    State = Phase.Joining;
                    Send(_writer.Begin(Protocol.Hello).I32(Protocol.Version).LongStr(_name));
                    break;

                case LinkEventKind.Failed:
                case LinkEventKind.Disconnected:
                    if (State != Phase.Refused)
                    {
                        State = e.Kind == LinkEventKind.Failed ? Phase.Refused : Phase.Disconnected;
                        Reason = e.Reason ?? (e.Kind == LinkEventKind.Failed ? "No answer from the server." : "The server closed the session.");
                    }
                    break;

                case LinkEventKind.Message when e.Data is not null:
                    Receive(e.Data);
                    break;
            }
        }
    }

    private void Receive(byte[] data)
    {
        var r = new NetReader(data);
        switch (r.MessageId)
        {
            case Protocol.Welcome:
            {
                PlayerId = r.I32();
                Adopt(r.U64(), r.Bytes());
                State = Phase.Joined;
                Log.Info($"Session: joined as player {PlayerId} at seq {Confirmed.Seq}");
                break;
            }

            case Protocol.Refused:
                State = Phase.Refused;
                Reason = r.LongStr();
                Log.Warn($"Session: refused: {Reason}");
                break;

            case Protocol.Snapshot:
                Adopt(r.U64(), r.Bytes());
                break;

            case Protocol.Applied:
            {
                var seq = r.U64();
                var author = r.I32();
                var clientSeq = r.U32();
                var kind = r.U16();
                var body = r.Bytes();

                if (author == PlayerId)
                    _pending.RemoveAll(p => p.Seq == clientSeq);

                if (seq != Confirmed.Seq + 1 || Commands.Decode(kind, body) is not { } command)
                {
                    // Reliable and ordered: only a bug gets here. The whole state fixes it.
                    Log.Error($"Session: applied {seq} (kind {kind}) doesn't follow {Confirmed.Seq}; asking for the state again");
                    Send(_writer.Begin(Protocol.Resync));
                    break;
                }

                command.Apply(Confirmed, author);
                Confirmed.Seq = seq;
                _viewStale = true;
                Changed?.Invoke();
                break;
            }

            case Protocol.Rejected:
            {
                var clientSeq = r.U32();
                var reason = r.LongStr();
                var index = _pending.FindIndex(p => p.Seq == clientSeq);
                if (index < 0)
                    break;
                var command = _pending[index].Command;
                _pending.RemoveAt(index);
                _viewStale = true;
                Log.Info($"Session: the server refused {command.GetType().Name}: {reason}");
                Rejected?.Invoke(command, reason);
                break;
            }

            case Protocol.Checksum:
            {
                var seq = r.U64();
                var hash = r.U64();
                if (seq != Confirmed.Seq)
                    break; // a resync is under way
                if (hash == Confirmed.Hash())
                    ChecksumsMatched++;
                else
                {
                    Desyncs++;
                    Log.Error($"Session: DESYNC at seq {seq}: the server's state isn't ours; asking for it again");
                    Send(_writer.Begin(Protocol.Resync));
                }
                break;
            }
        }
    }

    private void Adopt(ulong seq, byte[] bytes)
    {
        var state = SessionState.FromBytes(bytes);
        state.Seq = seq;
        Confirmed = state;
        _viewStale = true;
        Changed?.Invoke();
    }

    /// Confirmed, then our pending commands that still hold against it.
    private void RebuildView()
    {
        _view = Confirmed.Clone();
        foreach (var (_, command) in _pending)
            if (command.Check(_view, PlayerId) is null)
                command.Apply(_view, PlayerId);
        _viewStale = false;
    }

    private void Send(NetWriter message) => _link.Send(message.Span, Delivery.Reliable);

    public void Dispose() => _link.Dispose();
}
