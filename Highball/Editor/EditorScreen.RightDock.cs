using System.Globalization;
using Brutal.ImGuiApi;
using Highball.World;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The right dock's other two tabs beside the Inspector: Object, where the selected object is put by numbers, and Operations, the
/// signalling and checks of the line the selection's on, and the occupancy preview.
public sealed partial class EditorScreen
{
    /// The dock node the Inspector's in, so the Object and Operations tabs go in beside it the first time they're shown.
    private uint _inspectorDock;

    /// The Object tab's fields, as typed: X, height, Z, heading; filled from the selected object while none is being typed in.
    private double _objectX, _objectY, _objectZ, _objectHeading;

    private int _objectFieldsOf = -1;

    /// The selected object put by numbers: where it is (X and Z, the route's metres, and its height) and which way it faces, each
    /// applied on Enter as one change. A trackside object keeps to its track: only its heading's typed.
    private void DrawObjectTab()
    {
        if (!Holds(SelKind.Object) || Selected.Kind != SelKind.Object || _selectedObject is not { } o)
            return;
        var width = ImGui.GetContentRegionAvail().X;
        // (EDITOR_V4 has it under the Inspector's, its name over both.)
        if (!_v4)
            Title(ObjectName(o), KindName(o));
        if (_objectFieldsOf != o.Id || !ImGui.IsAnyItemActive())
            (_objectX, _objectY, _objectZ, _objectHeading, _objectFieldsOf) = (o.X, o.Y, o.Z, o.Heading, o.Id);

        // (A building joined to track stays where it is.)
        var joined = _world.Track.IsJoined(o);
        Heading("Position");
        ImGui.BeginDisabled(o.ByTrack || joined);
        var moved = NumberRow("X (m)##objectx", ref _objectX, "%.2f", width);
        moved |= NumberRow("Z (m)##objectz", ref _objectZ, "%.2f", width);
        moved |= NumberRow("Height (m)##objecty", ref _objectY, "%.2f", width);
        ImGui.EndDisabled();
        Heading("Rotation");
        ImGui.BeginDisabled(joined);
        var turned = NumberRow("Heading (°)##objectheading", ref _objectHeading, "%.1f", width);
        ImGui.EndDisabled();
        if (!moved && !turned)
            return;
        var heading = (_objectHeading % 360.0 + 360.0) % 360.0;
        var changed = o.ByTrack
            ? o with { Heading = heading }
            : o with { X = _objectX, Y = _objectY, Z = _objectZ, Heading = heading, Tile = Tiles.Under((_objectX, _objectZ)) };
        if (changed == o)
            return;
        BeginChange();
        _world.Track.Replace(o, changed);
        EndChange();
        _selectedObject = changed;
        _objectFieldsOf = -1;
    }

    /// A number typed in, its label dim before it; true on Enter.
    private static bool NumberRow(string label, ref double value, string format, float width)
    {
        var name = label[..label.IndexOf("##", StringComparison.Ordinal)];
        if (_form)
            FormLabel(name);
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(TextDim.Float4, name);
            ImGui.SameLine(S(110f));
        }

        ImGui.SetNextItemWidth(_form ? width : MathF.Max(S(60f), width - S(110f)));
        return ImGui.InputDouble($"##{label[(label.IndexOf("##", StringComparison.Ordinal) + 2)..]}", ref value, 0.0, 0.0, format, ImGuiInputTextFlags.EnterReturnsTrue);
    }

    /// The line the selection's on (the name of the track it's on), or "" if it's on none.
    private string SelectedLine() => Selected.Kind switch
    {
        SelKind.Run when _selectedRun is { Count: > 0 } run => run[0].Name ?? "",
        SelKind.Node when _selected is { } node => node.Segments.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "",
        SelKind.Signal when _selectedSignal is { } signal && _world.Track.Nodes.GetValueOrDefault(signal.Joint) is { } joint =>
            joint.Segments.Select(s => s.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "",
        _ => "",
    };

    /// The Operations tab: the occupancy preview; then, for the line the selection's on, signalling it and checking it, and its page in
    /// the route databases; for a junction, making its control point.
    private void DrawOperationsTab()
    {
        var width = ImGui.GetContentRegionAvail().X;
        // (EDITOR_V4 has the preview with the signals' tools.)
        if (!_v4)
        {
            Heading("Occupancy preview");
            PreviewRows();
        }

        if (Selected.Kind == SelKind.Junction && Holds(SelKind.Junction) && _selectedJunction is { } junction)
        {
            Heading("Junction");
            if (Press("Make control point##opscontrolpoint", new float2(width, 0f)))
            {
                BeginChange();
                _world.Track.MakeControlPoint(junction, _signalType, _world.Terrain is { } terrain ? HeightAt(terrain.Source) : null);
                EndChange();
            }
        }

        if (!Holds(Selected.Kind) || SelectedLine() is not { Length: > 0 } line)
            return;
        Heading("Line");
        Rows("##opsline", [("Line", line), ("Interlocking", Units.Length(Lines.InterlockingOf(line)))], width);
        ImGui.Dummy(new float2(0f, S(2f)));
        if (_signalPlan is not { } plan || plan.Line != line || plan.Version != _world.Track.Version)
        {
            var (points, stretches) = SignalPlan(line);
            _signalPlan = plan = (line, _world.Track.Version, points, stretches);
        }

        var c = CultureInfo.InvariantCulture;
        ImGui.TextColored(TextDim.Float4, string.Create(c, $"To make: {plan.Points.Count} control points, {plan.Stretches.Count} stretches"));
        ImGui.BeginDisabled(plan.Points.Count == 0 && plan.Stretches.Count == 0);
        if (Press("Signal the line##opssignalline", new float2(width, 0f)))
            SignalLine(line);
        ImGui.EndDisabled();
        var made = Lines.AutoSignals.GetValueOrDefault(line)?.Count(_world.Track.Signals.ContainsKey) ?? 0;
        ImGui.BeginDisabled(made == 0);
        if (Press($"Remove made signalling ({made})##opsunsignalline", new float2(width, 0f)))
            UnsignalLine(line);
        ImGui.EndDisabled();
        if (Press("Check the line##opscheckline", new float2(width, 0f)))
            CheckLine(line);
        if (Press("Signal table...##opssignaltable", new float2(width, 0f)))
            (_showLines, _linesPage, _line) = (true, LinesPage.Signalling, line);
    }
}
