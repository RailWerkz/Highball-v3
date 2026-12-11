using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Net;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;
using static RailWerkz.UI.Style;
using Row = Highball.Screens.OverlayCard.Row;

namespace Highball.Screens;

/// Developer > Network in a game: how it's connected, on a card in the bottom left corner (OverlayCard), as the hardware and performance cards are in the top corners.
/// Joined: the host and the connection to it (its ping, packets lost, bytes in and out a second); the snapshots (how many came in the
/// last second and how big, how old the last was, how unevenly they come: HostClock); and the trains (the most a snapshot put one right
/// by, and how many jumped, too far out to be eased in). Hosting: the players, all that goes out and comes in, the biggest snapshot,
/// and each player's ping and what goes out to them. Alone, just that. Figures coloured from green to red by how bad they are. Read
/// twice a second. Joined, a button over it starts an audit (NetworkAudit) and stops it, saving it; where it was saved is on the card.
public sealed class NetworkOverlay
{
    private bool _shown;
    private double _readAt;
    private Row[] _rows = [];
    private float _width;
    private readonly NetworkAudit _audit = new();
    private ClientLink? _client;
    private string? _saved;

    /// Shown or put away (from the menu bar's Developer menu); shown, its figures read at once.
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            (_shown, _readAt) = (value, 0.0);
            Sfx.Toggle();
        }
    }

    /// Once a frame: twice a second, shown, its figures read from the game's link.
    public void Update(GameLink? link)
    {

        _client = link as ClientLink;

        if (!_shown || ImGui.GetTime() < _readAt)
            return;
        _readAt = ImGui.GetTime() + 0.5;
        _rows = link switch
        {
            ClientLink client => Joined(client),
            HostLink { Alone: false } host => Hosting(host),
            _ => [Row.Heading("NETWORK"), new("PLAYING", "ALONE")],
        };
    }

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    private static string Rate(ulong bytes) => string.Create(C, $"{bytes / 1024.0:0.0} KB/s");

    private static string Milliseconds(double seconds) => string.Create(C, $"{seconds * 1000.0:0} ms");

    private Row[] Joined(ClientLink client)
    {
        var rows = new List<Row> { Row.Heading("CONNECTION"), new("HOST", client.Address) };
        if (client.Link is { } link)
        {
            rows.Add(new("PING", string.Create(C, $"{link.Ping} ms"), OverlayCard.Scale(link.Ping, 60f, 250f)));
            rows.Add(new("LOSS", string.Create(C, $"{link.Loss * 100f:0.0} %"), OverlayCard.Scale(link.Loss, 0.005f, 0.05f)));
            rows.Add(new("IN", Rate(link.In)));
            rows.Add(new("OUT", Rate(link.Out)));
        }

        var clock = client.Clock;
        var expected = (float)(1.0 / Simulation.SnapshotEvery);
        rows.Add(Row.Heading("SNAPSHOTS"));
        rows.Add(new("RATE", string.Create(C, $"{client.SnapshotRate} /s"), OverlayCard.Scale(client.SnapshotRate, expected * 0.9f, expected * 0.5f)));
        rows.Add(new("SIZE", string.Create(C, $"{client.SnapshotBytes} B")));
        rows.Add(new("AGE", Milliseconds(clock.Age), OverlayCard.Scale((float)clock.Age, 0.1f, 0.25f)));
        rows.Add(new("SPREAD", Milliseconds(clock.Spread), OverlayCard.Scale((float)clock.Spread, 0.05f, 0.15f)));
        rows.Add(Row.Heading("TRAINS"));
        rows.Add(new("CORRECTED", string.Create(C, $"{client.Corrected * 100.0:0.0} cm"),
            OverlayCard.Scale((float)client.Corrected, (float)Train.EasedMost * 0.2f, (float)Train.EasedMost)));
        rows.Add(new("JUMPS", string.Create(C, $"{client.Jumps} /s"), OverlayCard.Scale(client.Jumps, 0f, 1f)));
        if (_saved is { } saved)
        {
            rows.Add(Row.Heading("AUDIT"));
            rows.Add(new("SAVED", saved));
        }

        return [.. rows];
    }

    private static Row[] Hosting(HostLink host)
    {
        var players = host.Players.ToList();
        var links = players.Select(p => p.Link).OfType<Session.Link>().ToList();
        var rows = new List<Row>
        {
            Row.Heading("HOSTING"),
            new("PLAYERS", string.Create(C, $"{players.Count} / {Protocol.Players}")),
            new("OUT", Rate(links.Aggregate(0UL, (sum, l) => sum + l.Out))),
            new("IN", Rate(links.Aggregate(0UL, (sum, l) => sum + l.In))),
            new("SNAPSHOT", string.Create(C, $"{host.SnapshotBytes} B")),
        };
        if (players.Count > 0)
            rows.Add(Row.Heading("PLAYERS"));
        foreach (var (player, link) in players.OrderBy(p => p.Player))
            if (link is { } l)
                rows.Add(new(string.Create(C, $"PLAYER {player}"), string.Create(C, $"{l.Ping} ms   {Rate(l.Out)}"), OverlayCard.Scale(l.Ping, 60f, 250f)));
        return [.. rows];
    }

    /// A frame of the audit, while it's running: so many seconds long, the train watched (driven, else followed), whether this player's
    /// driving it, and the tile under the camera.
    public void Record(double seconds, Train? watched, bool driving, Tile? camera)
    {
        if (_client is { } client && _audit.Running)
            Saved(_audit.Record(seconds, client, watched, driving, camera));
    }

    /// The game left: the audit, if it's running, stopped and saved.
    public void Exit()
    {
        if (_audit.Running)
            Saved(_audit.Stop());
    }

    /// The audit's stopped: where it was saved (none: it couldn't be), shown on the card.
    private void Saved(string? path)
    {
        if (_audit.Running)
            return;
        (_saved, _readAt) = (path is null ? "COULDN'T BE SAVED" : Path.GetFileName(path), 0.0);
    }

    /// The card in the bottom left corner of a view so big, slid in from the left as it's shown and back out as it's put away; joined,
    /// the audit's button over it.
    public void Draw(ImDrawListPtr draw, float2 size)
    {
        var slid = _slide.Update(_shown);
        Top = _slide.Seen ? size.Y - (size.Y - OverlayCard.Draw(draw, _rows, size, right: false, ref _width, slid, bottom: true)) * slid : float.MaxValue;
        if (!_slide.Seen || _client is not { } client)
            return;

        var (button, margin) = (new float2(S(240f), S(30f)), S(16f));
        ImGui.SetNextWindowPos(new float2(margin - (button.X + margin * 2f) * (1f - slid), Top - S(8f)), ImGuiCond.Always, new float2(0f, 1f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        PopOut.KeepNextIn();
        ImGui.Begin("##audit"u8, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoNav
            | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing);
        var label = _audit.Running
            ? string.Create(C, $"STOP AUDIT  {(int)(_audit.Elapsed / 60.0):00}:{(int)(_audit.Elapsed % 60.0):00} / {(int)(NetworkAudit.Longest / 60.0)}:00")
            : "START AUDIT";
        if (ImGui.Button(label, button))
        {
            if (_audit.Running)
                Saved(_audit.Stop());
            else
            {
                _audit.Start(client);
                (_saved, _readAt) = (null, 0.0);
            }
        }

        ImGui.End();
        ImGui.PopStyleVar();
    }

    /// How far down the screen the card's top is, as far as it's slid in (out of sight: past the bottom): what's put above it keeps clear
    /// of it.
    public float Top { get; private set; } = float.MaxValue;

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
}
