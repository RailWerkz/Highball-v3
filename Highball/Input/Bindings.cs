using Brutal.ImGuiApi;
using RailWerkz.Core.Settings;
using RailWerkz.UI;

namespace Highball.Input;

/// What a bind's keys are read for: the game's own (pause, the windows), looking about (the views), moving the camera, driving the
/// train the player drives (Driving), and the editor's. A key may mean one thing in each, but not two in one (nor one also Global's).
public enum Context { Global, View, Camera, Driving, Editor }

/// How a bind's keys work it: once as it's pressed; as it's pressed and again as it repeats held; or for as long as it's held.
public enum Press { Once, Repeat, Held }

/// Something the keys can do, described once: its id (saved with its keys: Settings.Keybinds), its name and the heading it's under
/// where it's listed, what reads it, how its keys work it, and the keys it has till they're changed (none: unbound till they are).
public sealed record Bindable(string Id, string Label, string Group, Context Context, Press Press, params KeyChord[] Defaults);

/// Every bind there is, and the keys each has: its own (Settings.Keybinds, by its id) where they've been changed, else its defaults.
/// The menu bars show a bind's keys from here, and everything that reads keys reads them through here.
public static class Bindings
{
    public static readonly Bindable[] All =
    [
        // The game's own.
        new("Game.Pause", "Pause", "Game", Context.Global, Press.Once, K(ImGuiKey.P), K(ImGuiKey.Pause)),
        new("Window.Drive", "Drive panel", "Windows", Context.Global, Press.Once, K(ImGuiKey.F1)),
        new("Window.Consist", "Consist Creator", "Windows", Context.Global, Press.Once, K(ImGuiKey.F2)),
        new("Window.Board", "TMDS", "Windows", Context.Global, Press.Once, K(ImGuiKey.F3)),
        new("Window.ExtraBoard", "Extra Board", "Windows", Context.Global, Press.Once, K(ImGuiKey.F4)),
        new("Window.Map", "Map", "Windows", Context.Global, Press.Once),
        new("Window.Horns", "Horn & bell", "Windows", Context.Global, Press.Once, K(ImGuiKey.F6)),
        new("Window.Weather", "Time & Weather", "Windows", Context.Global, Press.Once),
        new("Window.Coupling", "Coupling", "Windows", Context.Global, Press.Once, K(ImGuiKey.F7)),
        new("Window.Air", "Air", "Windows", Context.Global, Press.Once, K(ImGuiKey.F9)),

        // The dispatch board's.
        new("Board.FastTravel", "Fast Travel", "TMDS", Context.Global, Press.Once, K(ImGuiKey.G)),

        // Looking about.
        new("View.Cab", "Cab view", "View", Context.View, Press.Once, K(ImGuiKey._1)),
        new("View.Follow", "Follow view", "View", Context.View, Press.Once, K(ImGuiKey._2)),
        new("View.Free", "Free view", "View", Context.View, Press.Once, K(ImGuiKey._3)),
        new("View.Tags", "Vehicle tags", "View", Context.View, Press.Once, K(ImGuiKey.T)),
        new("View.Ahead", "Vehicle ahead", "View", Context.View, Press.Repeat, K(ImGuiKey.PageUp)),
        new("View.Behind", "Vehicle behind", "View", Context.View, Press.Repeat, K(ImGuiKey.PageDown)),
        new("View.Flashlight", "Flashlight", "View", Context.View, Press.Held, K(ImGuiKey.F)),

        // Moving the camera (the cab's head, the follow and free cameras).
        new("Camera.Forward", "Forward", "Camera", Context.Camera, Press.Held, K(ImGuiKey.W)),
        new("Camera.Back", "Back", "Camera", Context.Camera, Press.Held, K(ImGuiKey.S)),
        new("Camera.Left", "Left", "Camera", Context.Camera, Press.Held, K(ImGuiKey.A)),
        new("Camera.Right", "Right", "Camera", Context.Camera, Press.Held, K(ImGuiKey.D)),
        new("Camera.Up", "Up", "Camera", Context.Camera, Press.Held, K(ImGuiKey.E)),
        new("Camera.Down", "Down", "Camera", Context.Camera, Press.Held, K(ImGuiKey.Q)),
        new("Camera.Faster", "Faster", "Camera", Context.Camera, Press.Held, K(ImGuiKey.LeftShift)),

        // Driving: none bound till the player binds them.
        new("Throttle.Increase", "Increase", "Throttle", Context.Driving, Press.Repeat),
        new("Throttle.Decrease", "Decrease", "Throttle", Context.Driving, Press.Repeat),
        new("Throttle.Idle", "Idle", "Throttle", Context.Driving, Press.Once),
        new("Dynamic.SetUp", "Set up", "Dynamic brake", Context.Driving, Press.Once),
        new("Dynamic.Increase", "Increase", "Dynamic brake", Context.Driving, Press.Repeat),
        new("Dynamic.Decrease", "Decrease", "Dynamic brake", Context.Driving, Press.Repeat),
        new("Dynamic.Off", "Off", "Dynamic brake", Context.Driving, Press.Once),
        new("Reverser.Forward", "Forward", "Reverser", Context.Driving, Press.Once),
        new("Reverser.Neutral", "Neutral", "Reverser", Context.Driving, Press.Once),
        new("Reverser.Reverse", "Reverse", "Reverser", Context.Driving, Press.Once),
        new("Automatic.Release", "Release", "Automatic brake", Context.Driving, Press.Once),
        new("Automatic.Apply", "Apply", "Automatic brake", Context.Driving, Press.Held),
        new("Automatic.FullService", "Full service", "Automatic brake", Context.Driving, Press.Once),
        new("Automatic.Emergency", "Emergency", "Automatic brake", Context.Driving, Press.Once),
        new("Independent.Release", "Release", "Independent brake", Context.Driving, Press.Held),
        new("Independent.Apply", "Apply", "Independent brake", Context.Driving, Press.Held),
        new("Independent.Bail", "Bail off", "Independent brake", Context.Driving, Press.Held),
        new("Handbrakes.Apply", "Apply all", "Handbrakes", Context.Driving, Press.Once),
        new("Handbrakes.Release", "Release all", "Handbrakes", Context.Driving, Press.Once),
        new("Horn", "Horn", "Horn and bell", Context.Driving, Press.Held),
        new("Bell", "Bell", "Horn and bell", Context.Driving, Press.Once),
        new("Alerter.Acknowledge", "Acknowledge", "Alerter", Context.Driving, Press.Once),
        new("Sand", "Sander", "Sanders", Context.Driving, Press.Once),
        new("LeadSand", "Lead sander", "Sanders", Context.Driving, Press.Once),
        new("Front.Up", "Front headlight up", "Lamps", Context.Driving, Press.Once),
        new("Front.Down", "Front headlight down", "Lamps", Context.Driving, Press.Once),
        new("Rear.Up", "Rear headlight up", "Lamps", Context.Driving, Press.Once),
        new("Rear.Down", "Rear headlight down", "Lamps", Context.Driving, Press.Once),
        new("Ditch", "Ditch lights", "Lamps", Context.Driving, Press.Once),
        new("Unit.EngineRun", "Engine run", "Engine", Context.Driving, Press.Once),
        new("Unit.GenField", "Generator field", "Engine", Context.Driving, Press.Once),
        new("Unit.DynamicBrake", "Dynamic brake switch", "Engine", Context.Driving, Press.Once),
        new("Unit.Control", "Control breaker", "Engine", Context.Driving, Press.Once),
        new("Unit.FuelPump", "Fuel pump breaker", "Engine", Context.Driving, Press.Once),
        new("Unit.EngineControl.Up", "Engine control up", "Engine", Context.Driving, Press.Once),
        new("Unit.EngineControl.Down", "Engine control down", "Engine", Context.Driving, Press.Once),
        new("Unit.EngineStart", "Engine start", "Engine", Context.Driving, Press.Once),
        new("Unit.FuelTrip", "Emergency fuel trip", "Engine", Context.Driving, Press.Once),
        new("Unit.MuHeadlights.Up", "MU headlights up", "Engine", Context.Driving, Press.Once),
        new("Unit.MuHeadlights.Down", "MU headlights down", "Engine", Context.Driving, Press.Once),
        new("Ifd.F1", "Distance counter", "IFD", Context.Driving, Press.Once),
        new("Ifd.1", "Distance counter up or down", "IFD", Context.Driving, Press.Once),
        new("Ptc.1", "Key 1", "PTC", Context.Driving, Press.Once),
        new("Ptc.2", "Key 2", "PTC", Context.Driving, Press.Once),
        new("Ptc.3", "Key 3", "PTC", Context.Driving, Press.Once),
        new("Ptc.4", "Key 4", "PTC", Context.Driving, Press.Once),
        new("Ptc.5", "Key 5", "PTC", Context.Driving, Press.Once),
        new("Ptc.6", "Key 6", "PTC", Context.Driving, Press.Once),
        new("Ptc.7", "Key 7", "PTC", Context.Driving, Press.Once),
        new("Ptc.8", "Key 8", "PTC", Context.Driving, Press.Once),
        new("Ptc.Dim", "Dimmer", "PTC", Context.Driving, Press.Once),

        // The editor's.
        new("Edit.Undo", "Undo", "Edit", Context.Editor, Press.Repeat, K(ImGuiKey.Z, Ctrl: true)),
        new("Edit.Redo", "Redo", "Edit", Context.Editor, Press.Repeat, K(ImGuiKey.Y, Ctrl: true), K(ImGuiKey.Z, Ctrl: true, Shift: true)),
        new("Brush.Smaller", "Brush smaller", "Brushes", Context.Editor, Press.Repeat, K(ImGuiKey.LeftBracket)),
        new("Brush.Larger", "Brush larger", "Brushes", Context.Editor, Press.Repeat, K(ImGuiKey.RightBracket)),
        new("Brush.Weaker", "Brush weaker", "Brushes", Context.Editor, Press.Repeat, K(ImGuiKey.Minus)),
        new("Brush.Stronger", "Brush stronger", "Brushes", Context.Editor, Press.Repeat, K(ImGuiKey.Equal)),
        new("Junction.Flip", "Flip junction", "Track", Context.Editor, Press.Once, K(ImGuiKey.X)),
        new("Building.TurnRound", "Turn building round", "Buildings", Context.Editor, Press.Once, K(ImGuiKey.B)),
        new("Node.Raise", "Raise node", "Track", Context.Editor, Press.Repeat, K(ImGuiKey.PageUp)),
        new("Node.Lower", "Lower node", "Track", Context.Editor, Press.Repeat, K(ImGuiKey.PageDown)),
        new("Node.Release", "Release node height", "Track", Context.Editor, Press.Once, K(ImGuiKey.Home)),
        new("Problems.Next", "Next problem", "Problems", Context.Editor, Press.Repeat, K(ImGuiKey.F8)),
        new("Problems.Previous", "Previous problem", "Problems", Context.Editor, Press.Repeat, K(ImGuiKey.F8, Shift: true)),
        new("Editor.GoTo", "Go to", "View", Context.Editor, Press.Once, K(ImGuiKey.K, Ctrl: true), K(ImGuiKey.G, Ctrl: true)),
        new("Editor.Hierarchy", "Hierarchy", "Panels", Context.Editor, Press.Once, K(ImGuiKey.H)),
        new("Editor.Databases", "Route databases", "Panels", Context.Editor, Press.Once, K(ImGuiKey.L)),
        new("Editor.Problems", "Problems", "Panels", Context.Editor, Press.Once, K(ImGuiKey.P)),
        new("Editor.Select", "Select", "Tools", Context.Editor, Press.Once, K(ImGuiKey._1)),
        new("Editor.Move", "Move", "Tools", Context.Editor, Press.Once, K(ImGuiKey._2)),
        new("Editor.Rotate", "Rotate", "Tools", Context.Editor, Press.Once, K(ImGuiKey._3)),
        new("Editor.LayTrack", "Lay track", "Tools", Context.Editor, Press.Once, K(ImGuiKey.T)),
        new("Editor.Junction", "Junction", "Tools", Context.Editor, Press.Once, K(ImGuiKey.J)),
        new("Editor.MoveNode", "Move node", "Tools", Context.Editor, Press.Once, K(ImGuiKey.N)),
        new("Editor.Measure", "Measure", "Tools", Context.Editor, Press.Once, K(ImGuiKey.M)),
        new("Editor.Road", "Road", "Tools", Context.Editor, Press.Once, K(ImGuiKey.R)),
        new("Editor.Focus", "Focus on the selection", "View", Context.Editor, Press.Once, K(ImGuiKey.F)),
        new("Editor.SelectionMenu", "Tools for the selection", "Edit", Context.Editor, Press.Once, K(ImGuiKey.F10, Shift: true)),
        new("Editor.NextColour", "Next colour view", "View", Context.Editor, Press.Once, K(ImGuiKey.V)),
        new("Track.CurveToggle", "Straight or curve", "Track", Context.Editor, Press.Once, K(ImGuiKey.C)),
    ];

    private static KeyChord K(ImGuiKey key, bool Ctrl = false, bool Shift = false) => new(key, Ctrl, Shift);

    private static readonly Dictionary<string, Bindable> ById = All.ToDictionary(b => b.Id);

    public static Bindable Of(string id) => ById[id];

    /// A bind's keys now: its own where they've been set (an empty list: unbound on purpose), else its defaults.
    public static KeyChord[] Keys(string id)
    {
        if (Settings.Current.Keybinds.TryGetValue(id, out var words))
            return [.. words.Select(KeyChord.Parse).OfType<KeyChord>()];
        return ById[id].Defaults;
    }

    /// Pressed this frame (as its Press has it: again as it repeats, where it does); never while text's being typed. A chord's taken with
    /// more modifiers held than it asks (Shift held for a bigger step), unless another bind it could clash with asks for those too
    /// (Ctrl+Shift+Z redoes, not Ctrl+Z's undo).
    public static bool Pressed(string id)
    {
        if (Keyboard.KeysBlocked)
            return false;
        var bind = ById[id];
        var repeat = bind.Press == Press.Repeat;
        foreach (var chord in Keys(id))
            if (chord.Pressed(repeat) && !Outranked(chord, bind))
                return true;
        return false;
    }

    /// Whether a bind that shares a context with this one has a chord on the same key asking for more modifiers, all held.
    private static bool Outranked(KeyChord chord, Bindable bind)
    {
        foreach (var other in All)
            if (Shares(other.Context, bind.Context))
                foreach (var more in Keys(other.Id))
                    if (more.Over(chord) && more.Held())
                        return true;
        return false;
    }

    private static bool Shares(Context a, Context b) => a == b || a == Context.Global || b == Context.Global;

    /// Held down now; never while text's being typed.
    public static bool Down(string id)
    {
        if (Keyboard.KeysBlocked)
            return false;
        foreach (var chord in Keys(id))
            if (chord.Down())
                return true;
        return false;
    }

    /// Its keys as a menu shows them beside it ("F1", "Ctrl+Z"; the first of them); none if it has none.
    public static string Shortcut(string id) => Keys(id) is [var first, ..] ? first.ToString() : "";

    /// The binds a chord would clash with in a context: those in it (or Global's, or any, for Global's own) already on that chord.
    public static IEnumerable<Bindable> Clashes(KeyChord chord, Context context, string except) =>
        All.Where(b => b.Id != except && Shares(b.Context, context) && Keys(b.Id).Contains(chord));

    /// A bind's keys set (saved once the settings are), or put back to its defaults.
    public static void Set(string id, KeyChord[] keys) => Settings.Current.Keybinds[id] = [.. keys.Select(k => k.ToString())];
    public static void Reset(string id) => Settings.Current.Keybinds.Remove(id);
}
