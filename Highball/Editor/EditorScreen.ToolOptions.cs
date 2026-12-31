using System.Globalization;
using Highball.World;
using RailWerkz.Core.Settings;

namespace Highball.Editor;

/// Each tool's options kept between runs, in the settings file (Settings.EditorTools): how many tracks and which side, the junction's
/// kind, number and spacing, the track type, the signal type and block length, the brushes' sizes and strengths, the lineside, sign
/// and building offsets and spacings, the road's type, whether it bridges track, the crossing's approach, the parking bays'. Only
/// options: never what's picked, placed, named or numbered, nor a tool's page. Read back when the editor opens, each checked (a value
/// unreadable or out of what the tool allows is left at its default); saved once the mouse is let go after one changes.
public sealed partial class EditorScreen
{
    /// An option: its name in the file, its value as text, and how a value read back is put (false if it can't be).
    private readonly record struct ToolOption(string Name, Func<string> Get, Func<string, bool> Set);

    private ToolOption[]? _toolOptions;
    private string? _toolOptionsSaved;

    private ToolOption[] ToolOptions => _toolOptions ??=
    [
        OptionInt("Track.Count", () => _trackCount, v => _trackCount = v, 1, 8),
        OptionChoice("Track.Side", () => _trackSide, v => _trackSide = v),
        OptionChoice("Track.Junction", () => _junction, v => _junction = v),
        OptionInt("Track.TurnoutNumber", () => _turnoutNumber, v => _turnoutNumber = v, 1, 100, v => JunctionGeometry.Numbers.Contains(v)),
        OptionFloat("Track.TurnoutSpacing", () => _turnoutSpacing, v => _turnoutSpacing = v, (float)JunctionGeometry.MinSpacing, (float)JunctionGeometry.MaxSpacing),
        OptionText("Track.Type", () => _trackType, v => _trackType = v, v => v == AutoType || TrackTypes.Contains(v)),
        OptionChoice("Signals.Type", () => _signalType, v => _signalType = v),
        OptionFloat("Signals.BlockLength", () => _blockLength, v => _blockLength = v, 400f, 8000f),
        OptionChoice("Terrain.Brush", () => _terrainBrush, v => _terrainBrush = v),
        OptionFloat("Terrain.Size", () => _terrainSize, v => _terrainSize = v, 2f, 200f),
        OptionFloat("Terrain.Strength", () => _terrainStrength, v => _terrainStrength = v, 0f, 1f),
        OptionChoice("Cover.Layer", () => _coverLayer, v => _coverLayer = v),
        OptionFloat("Cover.Size", () => _coverSize, v => _coverSize = v, 2f, 200f),
        OptionFloat("Cover.Strength", () => _coverStrength, v => _coverStrength = v, 0f, 1f),
        OptionFloat("Lineside.Offset", () => _linesideOffset, v => _linesideOffset = v, 1.5f, 40f),
        OptionFloat("Lineside.RoadOffset", () => _linesideRoadOffset, v => _linesideRoadOffset = v, 0.3f, 20f),
        OptionFloat("Lineside.Spacing", () => _linesideSpacing, v => _linesideSpacing = v, 3f, 300f),
        OptionChoice("Fence.Gate", () => _gateKind, v => _gateKind = v),
        OptionFloat("Buildings.Offset", () => _buildingOffset, v => _buildingOffset = v, 0f, 30f),
        OptionFloat("Buildings.Facing", () => _buildingTurn, v => _buildingTurn = v, 0f, 360f),
        OptionFloat("Signage.Offset", () => _signOffset, v => _signOffset = v, 0.3f, 6f),
        OptionFloat("Signage.TrackOffset", () => _signTrackOffset, v => _signTrackOffset = v, 1.5f, 15f),
        OptionBool("Signage.MilepostEvery", () => _milepostEvery, v => _milepostEvery = v),
        OptionFloat("Signage.MilepostCount", () => _milepostCount, v => _milepostCount = v, 2f, 50f),
        OptionChoice("Roads.Type", () => _roadType, v => (_roadType, _roadSurface) = (v, RoadSection.Of(v).Surface)),
        OptionBool("Roads.BridgesTrack", () => _roadBridgesTrack, v => _roadBridgesTrack = v),
        OptionFloat("Roads.CrossingApproach", () => _crossingApproach, v => _crossingApproach = v, (float)Crossings.MinApproach, (float)Crossings.MaxApproach),
        OptionText("Bays.Angle", () => _bayAngle, v => _bayAngle = v, BayAngles.Contains),
        OptionBool("Bays.Double", () => _bayDouble, v => _bayDouble = v),
        OptionFloat("Bays.Width", () => _bayWidth, v => _bayWidth = v, 2.2f, 4.0f),
        OptionFloat("Bays.Depth", () => _bayDepth, v => _bayDepth = v, 4.0f, 7.0f),
    ];

    /// Every option read back from the settings file, where it's there and allowed.
    private void RestoreToolOptions()
    {
        var kept = Settings.Current.EditorTools;
        foreach (var option in ToolOptions)
            if (kept.TryGetValue(option.Name, out var value) && !option.Set(value))
                RailWerkz.Core.Logging.Log.Warn($"Editor tool option {option.Name}: \"{value}\" not used");
        _toolOptionsSaved = Snapshot();
    }

    /// Once a frame: if an option's changed since they were saved, and the mouse isn't held (a slider being dragged), they're saved.
    private void SaveToolOptions()
    {
        if (ImGuiMouseHeld())
            return;
        var now = Snapshot();
        if (now == _toolOptionsSaved)
            return;
        _toolOptionsSaved = now;
        var kept = Settings.Current.EditorTools;
        foreach (var option in ToolOptions)
            kept[option.Name] = option.Get();
        Settings.Save();
    }

    private static bool ImGuiMouseHeld() => Brutal.ImGuiApi.ImGui.IsMouseDown(Brutal.ImGuiApi.ImGuiMouseButton.Left);

    private string Snapshot() => string.Join('\n', ToolOptions.Select(o => o.Get()));

    // --- Kinds of option. ---

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static ToolOption OptionInt(string name, Func<int> get, Action<int> set, int min, int max, Func<int, bool>? allowed = null) =>
        new(name, () => get().ToString(Invariant), text =>
        {
            if (!int.TryParse(text, NumberStyles.Integer, Invariant, out var v) || v < min || v > max || allowed?.Invoke(v) == false)
                return false;
            set(v);
            return true;
        });

    private static ToolOption OptionFloat(string name, Func<float> get, Action<float> set, float min, float max) =>
        new(name, () => get().ToString("R", Invariant), text =>
        {
            if (!float.TryParse(text, NumberStyles.Float, Invariant, out var v) || !float.IsFinite(v) || v < min || v > max)
                return false;
            set(v);
            return true;
        });

    private static ToolOption OptionBool(string name, Func<bool> get, Action<bool> set) =>
        new(name, () => get() ? "true" : "false", text =>
        {
            if (!bool.TryParse(text, out var v))
                return false;
            set(v);
            return true;
        });

    private static ToolOption OptionChoice<T>(string name, Func<T> get, Action<T> set) where T : struct, Enum =>
        new(name, () => get().ToString(), text =>
        {
            if (!Enum.TryParse<T>(text, false, out var v) || !Enum.IsDefined(v))
                return false;
            set(v);
            return true;
        });

    private static ToolOption OptionText(string name, Func<string> get, Action<string> set, Func<string, bool> allowed) =>
        new(name, get, text =>
        {
            if (!allowed(text))
                return false;
            set(text);
            return true;
        });
}
