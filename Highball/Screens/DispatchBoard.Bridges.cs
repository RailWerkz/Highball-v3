using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using RailWerkz.UI;

namespace Highball.Screens;

/// The drawbridges on the board: each a bridge's symbol round its track (a line above it and one below, their ends turned out), grey shut and
/// locked, red till it is, its circuits red with it; worked by a click on it, or by its menu.
public sealed partial class DispatchBoard
{
    /// A drawbridge on a page: its building and the tile that's in, its symbol's middle and way along (the grid's), how far it goes each
    /// way along, and off to each side (its tracks between).
    private sealed record BridgeMark(int Id, Tile Tile, float2 At, float2 Way, float Half, float Above, float Below);

    private readonly Dictionary<int, List<BridgeMark>> _bridges = [];

    /// The circuits of the drawbridges not shut and locked, this frame; the one the pointer's on (none: 0), and the menu's.
    private readonly HashSet<int> _openCircuits = [];
    private int _bridgeHovered, _bridgeMenu;

    /// How long a symbol is each way from its middle, how far off its track its lines are, and how far its ends turn out (grid squares).
    private const float BridgeHalf = 0.55f, BridgeOff = 0.3f, BridgeFlare = 0.18f;

    /// The drawbridges on a page, found once.
    private List<BridgeMark> BridgesOf(BoardPage page, TrackNetwork copy)
    {
        if (_bridges.TryGetValue(_page, out var known))
            return known;
        var marks = new List<BridgeMark>();
        var own = page.Items.Where(i => i.Kind == BoardItemKind.Track).SelectMany(i => i.Segments).Distinct().Select(copy.Segments.GetValueOrDefault).OfType<TrackSegment>()
            .Where(s => copy.MovingOf(s) is { Model.Turntable: false }).ToList();

        // (Each of its tracks by the longest bit of the page it's on; more than one bridge on that, evenly along it.)
        var at = new List<(int Bridge, BoardItem Item)>();
        foreach (var bridge in own.GroupBy(s => s.Building))
            foreach (var track in bridge.GroupBy(s => copy.CircuitOf(s).Key))
                if (page.Items.Where(i => i.Kind == BoardItemKind.Track && track.Any(s => i.Segments.Contains(s.Id)))
                        .OrderBy(i => i.Junction >= 0).ThenByDescending(i => BoardCanvas.Distance(new float2(i.X0, i.Y0), new float2(i.X1, i.Y1))).FirstOrDefault() is { } item)
                    at.Add((bridge.Key, item));
        var spots = new List<(int Bridge, float2 At, float2 Way, float Length)>();
        foreach (var on in at.Distinct().GroupBy(a => a.Item, a => a.Bridge))
        {
            var (a, b) = (new float2(on.Key.X0, on.Key.Y0), new float2(on.Key.X1, on.Key.Y1));
            var length = Math.Max(BoardCanvas.Distance(a, b), 1e-3f);
            var bridges = on.ToList();
            for (var k = 0; k < bridges.Count; k++)
                spots.Add((bridges[k], a + (b - a) * ((k + 1f) / (bridges.Count + 1f)), (b - a) / length, length / bridges.Count));
        }

        foreach (var bridge in spots.GroupBy(s => s.Bridge))
        {
            var tile = copy.Objects[bridge.Key].Tile;
            // (Level tracks near one over the other, in one symbol; any other on its own.)
            var left = bridge.OrderBy(s => s.At.Y).ToList();
            while (left.Count > 0)
            {
                var first = left[0];
                var together = left.FindAll(s => s == first || first.Way.Y == 0f && s.Way.Y == 0f && Math.Abs(s.At.X - first.At.X) < 1.5f && s.At.Y - first.At.Y < 3.5f);
                left.RemoveAll(together.Contains);
                var half = Math.Clamp(together.Min(s => s.Length) * 0.5f, 0.3f, BridgeHalf);
                var middle = new float2(together.Average(s => s.At.X), first.At.Y);
                var below = together[^1].At.Y - first.At.Y + BridgeOff;
                var room = together.Min(s => s.Length) * 0.5f - half;
                marks.Add(new BridgeMark(bridge.Key, tile, middle + first.Way * Clear(page, middle, first.Way, half, BridgeOff, below, room), first.Way, half, BridgeOff, below));
            }
        }

        return _bridges[_page] = marks;
    }

    /// How far along from its middle a symbol goes to be clear of the signals and names there, as far as there's room; none clear, not at all.
    private static float Clear(BoardPage page, float2 at, float2 way, float half, float above, float below, float room)
    {
        for (var off = 0f; off <= Math.Max(room, 0f); off += 0.25f)
            foreach (var by in (ReadOnlySpan<float>)[off, -off])
            {
                var middle = at + way * by;
                if (!page.Items.Exists(i => i.Kind != BoardItemKind.Track && Math.Abs(i.X0 - middle.X) < half + 0.5f && i.Y0 > middle.Y - above - 0.35f && i.Y0 < middle.Y + below + 0.35f))
                    return by;
            }

        return 0f;
    }

    /// The circuits of the drawbridges that aren't shut and locked found, for the frame.
    private void FindOpen(TrackNetwork copy, Simulation simulation)
    {
        _openCircuits.Clear();
        foreach (var (id, _) in simulation.Railway.Bridges.Open)
            if (copy.Objects.TryGetValue(id, out var placed))
                foreach (var segment in copy.TrackOf(placed))
                    _openCircuits.Add(copy.CircuitOf(segment).Key);
    }

    /// The page's symbols drawn, and the one under the pointer found (marked as a switch's square is).
    private void DrawBridges(ImDrawListPtr draw, BoardPage page, TrackNetwork copy, Simulation simulation, BoardView view, float2 origin, bool hovered)
    {
        _bridgeHovered = 0;
        var unit = BoardCanvas.Unit(view);
        var mouse = BoardCanvas.ToGrid(view, origin, ImGui.GetIO().MousePos);
        foreach (var mark in BridgesOf(page, copy))
        {
            var (way, side) = (mark.Way, new float2(-mark.Way.Y, mark.Way.X));
            float2 At(float along, float off) => mark.At + way * along + side * off is var p ? BoardCanvas.ToScreen(view, origin, p.X, p.Y) : default;
            var colour = simulation.Railway.Bridges.IsOpen(mark.Id) ? BoardCanvas.Occupied : BoardCanvas.Unlined;
            var thick = Math.Max(unit * 0.07f, 1.5f);
            foreach (var (off, flare) in (ReadOnlySpan<(float, float)>)[(-mark.Above, -BridgeFlare), (mark.Below, BridgeFlare)])
            {
                draw.PathClear();
                draw.PathLineTo(At(-mark.Half - BridgeFlare, off + flare));
                draw.PathLineTo(At(-mark.Half, off));
                draw.PathLineTo(At(mark.Half, off));
                draw.PathLineTo(At(mark.Half + BridgeFlare, off + flare));
                draw.PathStroke(colour, ImDrawFlags.None, thick);
            }

            var by = mouse - mark.At;
            var (along, across) = (by.X * way.X + by.Y * way.Y, by.X * side.X + by.Y * side.Y);
            if (!hovered || Math.Abs(along) > mark.Half + BridgeFlare || across < -mark.Above - BridgeFlare || across > mark.Below + BridgeFlare)
                continue;
            _bridgeHovered = mark.Id;
            var (x, top, bottom) = (mark.Half + BridgeFlare + 0.05f, -mark.Above - BridgeFlare - 0.05f, mark.Below + BridgeFlare + 0.05f);
            draw.AddQuad(At(-x, top), At(x, top), At(x, bottom), At(-x, bottom), BoardCanvas.Hovered, Style.S(1.5f));
        }
    }

    /// The drawbridge a track item's track is on, if any is.
    private static int BridgeOn(BoardItem item, TrackNetwork copy)
    {
        foreach (var id in item.Segments)
            if (copy.Segments.TryGetValue(id, out var segment) && copy.MovingOf(segment) is ({ } placed, { Turntable: false }))
                return placed.Id;
        return 0;
    }

    /// How a drawbridge stands, in words.
    private static string BridgeText(int id, Simulation simulation) => simulation.Railway.Bridges.StateOf(id) switch
    {
        null => "Bridge closed and locked",
        { At: >= 1.0 } and { Target: not 0.0 } => "Bridge open",
        { Target: 1.0, Lock: > 0.0 } => "Bridge unlocking",
        { Target: 1.0 } s => $"Bridge opening, {s.At * 100.0:0}%",
        { Target: 0.0, At: <= 0.0 } => "Bridge locking",
        { Target: 0.0 } s => $"Bridge closing, {s.At * 100.0:0}%",
        { } s => $"Bridge stopped, {s.At * 100.0:0}% open",
    };

    private void OrderBridge(int id, BridgeOrder order, TrackNetwork copy, Func<Command, string?> send) =>
        Send(send, new BridgeCommand(id, order, Near: copy.Objects.TryGetValue(id, out var placed) ? placed.Tile : null), "Bridge");

    /// A drawbridge clicked: opened, or closed where it's open or on its way so.
    private void ClickBridge(int id, TrackNetwork copy, Simulation simulation, Func<Command, string?> send) =>
        OrderBridge(id, simulation.Railway.Bridges.StateOf(id) is null or { Target: 0.0 } ? BridgeOrder.Open : BridgeOrder.Close, copy, send);

    /// A drawbridge's menu, what can't be done as it stands greyed.
    private void BridgeMenu(int id, TrackNetwork copy, Simulation simulation, Func<Command, string?> send)
    {
        var state = simulation.Railway.Bridges.StateOf(id);
        if (ImGui.MenuItem("OPEN BRIDGE", "", false, state is not { Target: 1.0 }))
            OrderBridge(id, BridgeOrder.Open, copy, send);
        if (ImGui.MenuItem("CLOSE BRIDGE", "", false, state is not (null or { Target: 0.0 })))
            OrderBridge(id, BridgeOrder.Close, copy, send);
        if (ImGui.MenuItem("STOP BRIDGE", "", false, state is { Target: not null } && (state.At is > 0.0 and < 1.0)))
            OrderBridge(id, BridgeOrder.Stop, copy, send);
    }
}
