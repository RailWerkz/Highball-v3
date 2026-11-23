using Highball.Session;
using Xunit;

namespace Highball.Tests;

/// A server and its players in one process, on a clock the test turns, so every run is the same.
internal sealed class Rig
{
    public double Now;
    public readonly Loopback Net;
    public readonly SessionServer Server;
    public readonly List<SessionClient> Players = [];

    public Rig(LinkConditions? conditions = null, SessionState? state = null)
    {
        Net = new Loopback(conditions, () => Now);
        Server = new SessionServer(Net.Server, state);
    }

    public SessionClient Join(string name)
    {
        var client = new SessionClient(Net.Connect(), name);
        Players.Add(client);
        return client;
    }

    /// Runs the server and every player for this long, a tick at a time.
    public void Run(double seconds)
    {
        var end = Now + seconds;
        while (Now < end)
        {
            Now += Protocol.TickSeconds;
            Server.Tick();
            foreach (var player in Players)
                player.Update();
        }
    }

    /// Every player still here holds exactly the server's state.
    public void AssertAgree()
    {
        var truth = Server.State.Hash();
        foreach (var player in Players.Where(p => p.Joined))
        {
            Assert.Equal(Server.State.Seq, player.Confirmed.Seq);
            Assert.Equal(truth, player.Confirmed.Hash());
            Assert.Equal(0, player.PendingCount);
            Assert.Equal(0, player.Desyncs);
        }
    }
}

public sealed class SessionTests
{
    private static readonly LinkConditions Bad = new(Latency: 0.15, Jitter: 0.10, Loss: 0.2, Seed: 7);

    [Fact]
    public void PlayersJoinAndSeeEachOther()
    {
        var rig = new Rig();
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(1.0);

        Assert.True(a.Joined);
        Assert.True(b.Joined);
        Assert.NotEqual(a.PlayerId, b.PlayerId);
        Assert.Equal(["Ann", "Bob"], a.Confirmed.Players.Values.Select(p => p.Name));
        rig.AssertAgree();
        Assert.True(a.ChecksumsMatched > 0);
    }

    [Fact]
    public void ACommandShowsAtOnceAndReachesEveryone()
    {
        var rig = new Rig(Bad);
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        Assert.True(a.Submit(new SetRouteTitle("Detroit"), out _));
        // Predicted: Ann sees it before the server has even heard of it; Bob doesn't yet.
        Assert.Equal("Detroit", a.View.RouteTitle);
        Assert.NotEqual("Detroit", a.Confirmed.RouteTitle);
        Assert.NotEqual("Detroit", b.View.RouteTitle);

        rig.Run(2.0);
        Assert.Equal("Detroit", b.View.RouteTitle);
        rig.AssertAgree();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ManyPlayersEditingAtOnceUnderBadNetworkAllAgree(int seed)
    {
        var rig = new Rig(Bad with { Seed = seed, Loss = 0.3 });
        var players = Enumerable.Range(1, 8).Select(i => rig.Join($"P{i}")).ToList();
        rig.Run(2.0);

        var random = new Random(seed);
        for (var round = 0; round < 200; round++)
        {
            var player = players[random.Next(players.Count)];
            player.Submit(new SetRouteTitle($"Title {round} by {player.PlayerId}"), out _);
            rig.Run(Protocol.TickSeconds * random.Next(0, 4));
        }

        rig.Run(3.0);
        rig.AssertAgree();
        // The last command the server ordered wins everywhere, whatever order they were sent in.
        Assert.All(players, p => Assert.Equal(rig.Server.State.RouteTitle, p.View.RouteTitle));
        Assert.Equal(208UL, rig.Server.State.Seq); // 8 joins + 200 titles
    }

    [Fact]
    public void ACommandTheServerRefusesIsTakenBackForItsSenderOnly()
    {
        Commands.AddForTests<ClaimTitle>();
        var rig = new Rig(Bad);
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        // Both claim the untitled route in the same instant: each sees their own claim at once...
        var refusals = 0;
        a.Rejected += (_, _) => refusals++;
        b.Rejected += (_, _) => refusals++;
        Assert.True(a.Submit(new ClaimTitle("Ann's"), out _));
        Assert.True(b.Submit(new ClaimTitle("Bob's"), out _));
        Assert.Equal("Ann's", a.View.RouteTitle);
        Assert.Equal("Bob's", b.View.RouteTitle);

        // ...the server takes whichever arrives first and refuses the other, whose sender sees theirs taken back.
        rig.Run(3.0);
        Assert.Equal(1, refusals);
        Assert.Contains(rig.Server.State.RouteTitle, new[] { "Ann's", "Bob's" });
        Assert.Equal(rig.Server.State.RouteTitle, a.View.RouteTitle);
        Assert.Equal(rig.Server.State.RouteTitle, b.View.RouteTitle);
        rig.AssertAgree();
    }

    [Fact]
    public void CommandsCaughtLocallyAreNeverSent()
    {
        var rig = new Rig(Bad, new SessionState { RouteTitle = "Start" });
        var a = rig.Join("Ann");
        rig.Run(2.0);
        var seq = rig.Server.State.Seq;

        Assert.False(a.Submit(new PlayerJoined(99, "Ghost"), out var why)); // only the server adds players
        Assert.NotNull(why);
        Assert.False(a.Submit(new SetRouteTitle(""), out _));
        rig.Run(1.0);
        Assert.Equal(seq, rig.Server.State.Seq);
        Assert.Equal("Start", a.View.RouteTitle);
        rig.AssertAgree();
    }

    [Fact]
    public void GarbageFromAPlayerIsRefusedAndChangesNothing()
    {
        var rig = new Rig();
        var a = rig.Join("Ann");
        rig.Run(1.0);
        var seq = rig.Server.State.Seq;

        var link = rig.Net.Connect();
        rig.Run(0.1);
        link.Send(new RailWerkz.Network.NetWriter().Begin(Protocol.Hello).I32(Protocol.Version).LongStr("Bad").Span, RailWerkz.Network.Delivery.Reliable);
        rig.Run(0.2);
        link.Send(new RailWerkz.Network.NetWriter().Begin(Protocol.Command).U32(1).U16(59999).Bytes([1, 2, 3]).Span, RailWerkz.Network.Delivery.Reliable);
        link.Send(new RailWerkz.Network.NetWriter().Begin(Protocol.Command).U32(2).U16(SetRouteTitle.Id).Bytes([255, 255]).Span, RailWerkz.Network.Delivery.Reliable);
        rig.Run(0.5);

        Assert.Equal(seq + 1, rig.Server.State.Seq); // only "Bad" joining
        rig.AssertAgree();
    }

    [Fact]
    public void ALateJoinerGetsTheWholeStateAndAgrees()
    {
        var rig = new Rig(Bad);
        var a = rig.Join("Ann");
        rig.Run(1.0);
        for (var i = 0; i < 20; i++)
        {
            a.Submit(new SetRouteTitle($"Edit {i}"), out _);
            rig.Run(0.1);
        }

        var late = rig.Join("Late");
        rig.Run(3.0);
        Assert.Equal("Edit 19", late.View.RouteTitle);
        Assert.Equal(2, late.Confirmed.Players.Count);
        rig.AssertAgree();
    }

    [Fact]
    public void APlayerLeavingIsSeenByEveryone()
    {
        var rig = new Rig(Bad);
        var a = rig.Join("Ann");
        var b = rig.Join("Bob");
        rig.Run(2.0);

        b.Dispose();
        rig.Players.Remove(b);
        rig.Run(2.0);
        Assert.Single(a.Confirmed.Players);
        Assert.Equal(1, rig.Server.PlayerCount);
        rig.AssertAgree();
    }

    [Fact]
    public void AnOldGameIsRefusedWithAReason()
    {
        var rig = new Rig();
        var link = rig.Net.Connect();
        rig.Run(0.1);
        var hello = new RailWerkz.Network.NetWriter().Begin(Protocol.Hello).I32(Protocol.Version - 1).LongStr("Old");
        link.Send(hello.Span, RailWerkz.Network.Delivery.Reliable);
        rig.Run(0.5);

        var events = new List<LinkEvent>();
        link.Poll(events);
        var refused = events.Where(e => e.Kind == LinkEventKind.Message).Select(e => new RailWerkz.Network.NetReader(e.Data).MessageId);
        Assert.Contains(Protocol.Refused, refused);
        Assert.Equal(0, rig.Server.PlayerCount);
    }

    [Fact]
    public void StatesRoundTripExactly()
    {
        var state = new SessionState { RouteTitle = "Ünïcödé route ✓" };
        state.Players[3] = new PlayerInfo(3, "Ann");
        state.Players[1] = new PlayerInfo(1, "Bob");
        var copy = SessionState.FromBytes(state.ToBytes());
        Assert.Equal(state.Hash(), copy.Hash());
        Assert.Equal(state.RouteTitle, copy.RouteTitle);
        Assert.Equal([1, 3], copy.Players.Keys);
    }

    [Fact]
    public void LocalSessionIsTheRealServerOnAThread()
    {
        using var local = LocalSession.Start("Solo", new SessionState { RouteTitle = "Mine" });
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!local.Client.Joined && DateTime.UtcNow < until)
        {
            local.Client.Update();
            Thread.Sleep(5);
        }

        Assert.True(local.Client.Joined);
        Assert.True(local.Client.Submit(new SetRouteTitle("Renamed"), out _));
        Assert.Equal("Renamed", local.Client.View.RouteTitle);

        while (local.Client.PendingCount > 0 && DateTime.UtcNow < until)
        {
            local.Client.Update();
            Thread.Sleep(5);
        }

        Assert.Equal("Renamed", local.Client.Confirmed.RouteTitle);
    }
}

/// Sets the title only if there isn't one yet: two players racing for it must end with one winner everywhere.
public sealed record ClaimTitle(string Title) : ICommand<ClaimTitle>
{
    public static ushort Id => 60000;

    public static ClaimTitle Read(ref RailWerkz.Network.NetReader r) => new(r.LongStr());

    public void Write(RailWerkz.Network.NetWriter w) => w.LongStr(Title);

    public string? Check(SessionState state, int author) => state.RouteTitle.Length > 0 ? "Already titled." : null;

    public void Apply(SessionState state, int author) => state.RouteTitle = Title;
}

public sealed class RealNetworkTests
{
    /// The headless server's own links (RakNet over UDP on this machine), with two players editing.
    [Fact]
    public void TwoPlayersOverRealUdpAgree()
    {
        var port = 24500 + Environment.ProcessId % 400;
        using var links = RakNetServerLinks.Listen(port, Protocol.MaxPlayers, out var error);
        Assert.True(links is not null, error);
        var server = new SessionServer(links!, new SessionState { RouteTitle = "Real" });

        var a = new SessionClient(RakNetClientLink.Join("127.0.0.1", port, out _)!, "Ann");
        var b = new SessionClient(RakNetClientLink.Join("127.0.0.1", port, out _)!, "Bob");

        bool Step(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < until)
            {
                server.Tick();
                a.Update();
                b.Update();
                if (done())
                    return true;
                Thread.Sleep(10);
            }
            return false;
        }

        Assert.True(Step(() => a.Joined && b.Joined && a.Confirmed.Players.Count == 2 && b.Confirmed.Players.Count == 2));
        Assert.True(a.Submit(new SetRouteTitle("Over the wire"), out _));
        Assert.True(Step(() => b.Confirmed.RouteTitle == "Over the wire" && a.PendingCount == 0));
        Assert.True(Step(() => a.ChecksumsMatched > 0 && b.ChecksumsMatched > 0));
        Assert.Equal(server.State.Hash(), a.Confirmed.Hash());
        Assert.Equal(server.State.Hash(), b.Confirmed.Hash());
        Assert.Equal(0, a.Desyncs + b.Desyncs);

        a.Dispose();
        b.Dispose();
    }
}
