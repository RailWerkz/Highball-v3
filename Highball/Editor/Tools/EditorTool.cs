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

    /// One line on what it does, for the button's tooltip.
    public abstract string Hint { get; }

    /// Keys and clicks it takes, shown along the bottom while it's in hand.
    public virtual (string Key, string Action)[] Hints => [];

    public virtual void Enter(EditorContext editor) { }

    public virtual void Exit(EditorContext editor) { }

    /// Every frame it's in hand: the pointer, the keys. Changes go through editor.Submit.
    public virtual void Update(EditorContext editor) { }

    /// Its panel in the inspector (ImGui).
    public virtual void Panel(EditorContext editor) { }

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

    /// The line picked by whatever tool is in hand (drawn highlighted), or 0.
    public long PickedWay
    {
        get => screen.PickedWay;
        set => screen.PickedWay = value;
    }

    /// Sends an edit; shown at once, and taken back if the server refuses it (with a notice saying why).
    public bool Submit(ICommand command)
    {
        if (screen.Session.Submit(command, out var why))
            return true;
        screen.Notice(why ?? "Refused");
        return false;
    }

    public void Notice(string text) => screen.Notice(text);
}

public static class EditorTools
{
    /// Every tool, in rail order. A new tool: its class, and a line here.
    public static EditorTool[] All() =>
    [
        new LookTool(),
    ];
}
