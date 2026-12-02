using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F2 in a game: making up a train. Two panes: the vehicles there are (VehicleLibrary) on the left, the train being made up on the
/// right, front first; between them what's done to them: Add puts the vehicle picked on the train's end, Remove takes the car picked
/// off it, Copy puts another like it behind it, Load loads or empties it, Flip turns it round, Livery paints it the next of its
/// liveries. Place waits for a click on the track, which the game screen puts the train on (its front facing the camera); pressed
/// again, it stops waiting. What came of the last click shown beside it.
public sealed class ConsistWindow
{
    public bool Shown { get; private set; }

    /// The train being made up, front first.
    public List<TrainCar> Cars { get; } = [];

    /// What came of the last click on the track, if the train couldn't be put there (shown beside the button).
    public string? Refused { get; set; }

    /// Waiting for a click on the track to put the train there (until it's put on, or Place is pressed again).
    public bool Placing { get; set; }

    private int _vehicle, _car = -1;

    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F2, false))
            Shown = !Shown;
    }

    public void Draw(float2 size)
    {
        if (!Shown)
            return;
        var (width, height) = (MathF.Min(S(940f), size.X - S(40f)), MathF.Min(S(560f), size.Y - S(40f)));
        ImGui.SetNextWindowPos((size - new float2(width, height)) * 0.5f, ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(new float2(width, height), ImGuiCond.Appearing);
        var shown = Shown;
        // (Room round its edges and between its parts, its buttons and rows given space inside them.)
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(20f), S(16f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(12f), S(10f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(12f), S(8f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new float2(S(8f), S(6f)));
        if (ImGui.Begin("Consist", ref shown, ImGuiWindowFlags.NoCollapse))
        {
            var vehicles = VehicleLibrary.All;
            _vehicle = Math.Clamp(_vehicle, 0, Math.Max(vehicles.Count - 1, 0));
            _car = Cars.Count == 0 ? -1 : Math.Clamp(_car, 0, Cars.Count - 1);
            var middle = S(120f);
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var pane = (ImGui.GetContentRegionAvail().X - middle - gap * 2f) * 0.5f;
            var paneHeight = ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2f - ImGui.GetTextLineHeightWithSpacing();

            // (The vehicles there are.)
            ImGui.BeginGroup();
            ImGui.TextColored(TextDim.Float4, "Vehicles");
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            if (ImGui.BeginChild("##vehicles", new float2(pane, paneHeight), ImGuiChildFlags.Borders))
                for (var k = 0; k < vehicles.Count; k++)
                {
                    var v = vehicles[k];
                    if (ImGui.Selectable($"{v.Name}\n{v.KindName} · {Units.Length(v.Length)} · {Mass(v.MassEmpty)}##vehicle{k}", k == _vehicle))
                        _vehicle = k;
                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        Add(v);
                }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.EndGroup();

            // (What's done to them.)
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.Dummy(new float2(0f, ImGui.GetTextLineHeightWithSpacing()));
            var button = new float2(middle, 0f);
            var picked = _car >= 0 ? Cars[_car] : null;
            ImGui.BeginDisabled(vehicles.Count == 0);
            if (ImGui.Button("Add", button))
                Add(vehicles[_vehicle]);
            ImGui.EndDisabled();
            ImGui.BeginDisabled(picked is null);
            if (ImGui.Button("Remove", button))
            {
                Cars.RemoveAt(_car);
                _car = Math.Min(_car, Cars.Count - 1);
            }

            if (ImGui.Button("Copy", button) && picked is not null)
            {
                Cars.Insert(_car + 1, picked.Copy());
                _car++;
            }

            ImGui.BeginDisabled(picked is not { Def.Loads: true });
            if (ImGui.Button(picked is { Lading: > 0.0 } ? "Empty" : "Load", button) && picked is not null)
                picked.Lading = picked.Lading > 0.0 ? 0.0 : 1.0;
            ImGui.EndDisabled();
            if (ImGui.Button("Flip", button) && picked is not null)
                picked.Flipped = !picked.Flipped;
            ImGui.BeginDisabled(picked is null || picked.Def.Liveries.Count < 2);
            if (ImGui.Button("Livery", button) && picked is not null)
                picked.LiveryIndex = (picked.LiveryIndex + 1) % picked.Def.Liveries.Count;
            ImGui.EndDisabled();
            ImGui.EndDisabled();
            ImGui.EndGroup();

            // (The train, front first.)
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextColored(TextDim.Float4, "Consist");
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(8f), S(6f)));
            if (ImGui.BeginChild("##consist", new float2(pane, paneHeight), ImGuiChildFlags.Borders))
                for (var k = 0; k < Cars.Count; k++)
                {
                    var car = Cars[k];
                    var marks = string.Join(" · ", new[] { car.Livery.Name, car.Flipped ? "turned" : null, car.Def.Loads ? car.Lading > 0.0 ? "loaded" : "empty" : null }.OfType<string>());
                    if (ImGui.Selectable($"{k + 1}. {car.Def.Name}\n{marks}##car{k}", k == _car))
                        _car = k;
                }

            ImGui.EndChild();
            ImGui.PopStyleVar(2);
            ImGui.EndGroup();

            // (The whole train, and putting it on the track.)
            var length = Cars.Sum(c => c.Def.Length);
            var mass = Cars.Sum(c => c.Mass);
            ImGui.TextColored(TextDim.Float4, Cars.Count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"{Cars.Count} vehicles · {Units.Length(length)} · {Mass(mass)}"));
            Placing &= Cars.Count > 0;
            ImGui.BeginDisabled(Cars.Count == 0);
            if (Segment(Placing ? "Cancel placing" : "Place on the track", Placing, new float2(S(200f), 0f), Accent))
                (Placing, Refused) = (!Placing, null);
            ImGui.EndDisabled();
            if (Refused is { } why)
            {
                ImGui.SameLine();
                ImGui.TextColored(Stop.Float4, why);
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(4);
        Shown = shown;
    }

    private void Add(VehicleDef vehicle)
    {
        Cars.Add(new TrainCar(vehicle));
        _car = Cars.Count - 1;
    }

    /// A mass as the units set show it: short tons, or tonnes.
    public static string Mass(double kilograms) => Units.Imperial
        ? string.Create(CultureInfo.InvariantCulture, $"{kilograms / 907.18474:0} tons")
        : string.Create(CultureInfo.InvariantCulture, $"{kilograms / 1000.0:0} t");
}
