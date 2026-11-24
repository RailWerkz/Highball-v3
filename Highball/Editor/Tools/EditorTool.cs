using Highball.Session;
using Highball.Session.Route;

namespace Highball.Editor.Tools;

/// One tool of the route editor. A new tool is one file: a class deriving from this, plus its line in EditorTools.All.
/// The editor gives every tool the same frame: its button on the tool rail (by Group), its key, its panel in the
/// inspector, the pointer on the ground, Esc to drop what it's doing, and the session to send its edits through. A tool
/// never changes the route itself: it sends commands, so every player (and undo, and saving) sees the same change.
public abstract class EditorTool
{
    /// Shown on its button and at the top of its panel.
    public abstract string Name { get; }

    /// Which group of the rail it's in (by what it does: "Look", "Lay track", "Shape track", "Junctions", ...).
    public abstract string Group { get; }

    /// Its icon on the tools panel.
    public virtual ToolIcon Icon => ToolIcon.Look;

    /// Its key, or null for none.
    public virtual Brutal.ImGuiApi.ImGuiKey? Key => null;

    public virtual void Enter(EditorContext editor) { }

    public virtual void Exit(EditorContext editor) { }

    /// Every frame it's in hand: the pointer, the keys. Changes go through editor.Submit.
    public virtual void Update(EditorContext editor) { }

    /// Esc: drops what's in progress. False when there was nothing to drop (the editor then does its own Esc).
    public virtual bool Cancel(EditorContext editor) => false;
}

/// What a tool is handed: the route as this player sees it (their own edits included), where the pointer is on the
/// ground, and the session to send edits to.
public sealed class EditorContext(EditorScreen screen)
{
    public SessionClient Session => screen.Session;

    /// The route as shown: the server's, with this player's own edits still on their way laid on top.
    public RouteState Route => screen.Session.View.Route;

    /// Where the pointer meets the ground, on the route's plane (metres east and north), or null when it's off it.
    public RoutePoint? Pointer => screen.PointerOnGround;

    /// The pointer is over the world, not over a panel.
    public bool PointerFree => screen.PointerFree;

    /// Keys aren't being typed into a field.
    public bool KeysFree => screen.KeysFree;

    /// How many metres one pixel covers where the pointer is (for "near enough to pick").
    public float MetresPerPixel => screen.MetresPerPixel;

    /// Whether a line's on show to be picked: its finished track, or its line on the ground till it's built.
    public bool Shown(Way way) => screen.Shown(way);

    /// The line picked by whatever tool is in hand (drawn highlighted), or 0.
    public long PickedWay
    {
        get => screen.PickedWay;
        set => screen.PickedWay = value;
    }

    /// The loose ends of track, to carry on from (worked out again only when the route changes).
    public IReadOnlyList<TrackEnd> Ends => screen.Ends;

    /// The loose end nearest the pointer on the screen, within snapping reach, if any.
    public TrackEnd? EndUnderPointer => screen.EndUnderPointer();

    /// Draws the loose ends this frame, those given marked.
    public void ShowEnds(TrackEnd? marked, TrackEnd? also = null) => screen.ShowEnds(marked, also);

    /// A line on the ground drawn over the world this frame (what a tool's about to lay).
    public void Preview(RoutePoint from, RoutePoint to) => screen.AddPreview(from, to);

    /// A line through points on the ground drawn this frame (what a tool's about to lay), dotted only at its ends.
    public void Path(IReadOnlyList<RoutePoint> points) => screen.AddPath(points);

    /// A blue guide line on the ground this frame (which way laid track will run on).
    public void Guide(RoutePoint from, RoutePoint to) => screen.AddGuide(from, to);

    /// A short label by a place on the ground this frame (a length while laying).
    public void Label(RoutePoint at, string text) => screen.AddLabel(at, text);

    /// Sends an edit; shown at once, and taken back if the server refuses it (with a notice saying why).
    public bool Submit(ICommand command) => screen.Submit(command);

    public void Notice(string text) => screen.Notice(text);
}

/// A button on the tool rail: one tool, or a group of them opened beside the rail.
public sealed record ToolGroup(string Name, ToolIcon Icon, EditorTool[] Tools);

public static class EditorTools
{
    /// The rail, top to bottom. A new tool: its class, and its place here.
    public static ToolGroup[] Rail() =>
    [
        new("Look", ToolIcon.Look, [new LookTool()]),
        new("Track", ToolIcon.Track, [new StraightTool(), new CurveTool(), new JoinTool(), new SidingTool(), new PrefabsTool()]),
    ];
}
