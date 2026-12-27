using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A wrecked car clicked in a game, down the right of the screen where a vehicle's window is (SidePanel): the car, and its picture,
/// tipped off the rails; putting it back on the track (asked for here, then placed as a train is, by a ghost where a click would put
/// it); the wreck it's in, a picture of each of its cars, clicked to select it; whether it tore the track up, mending that, and clearing
/// the whole wreck away. Each is a command to the host.
public sealed class WreckWindow
{
    private const float Wide = SidePanel.Wide, Margin = SidePanel.Margin;
    private readonly SidePanel _panel = new();

    /// The wrecked car shown, kept while it slides out; and how much of the screen's right it covers.
    private WreckPose? _shown;
    public float Covers => _panel.Covers;

    /// Drawn for a wrecked car (none: slid out), with all the wrecked cars (for those that share its wreck), whether a wreck's track is
    /// torn up (none: not known here, a joined player's), whether it's waiting for a click on the track to put the car there, what's done
    /// with another car picked (its id) and with a command, what's done when it's closed, and the room down the screen it fills.
    public void Draw(float2 size, WreckPose? wreck, IReadOnlyList<WreckPose> all, Func<int, bool>? torn, bool placing, Action<int> picked, Action<Command> send,
        Action close, float top, float bottom)
    {
        var showing = wreck is { Car: not null };
        if (showing)
            _shown = wreck;
        if (!_panel.Update(showing) || _shown is not { } shown)
            return;

        _panel.Draw("##wreck", size, top, bottom, showing, (draw, at, k, box) =>
        {
            if (Head(draw, at, k, shown.Car) && showing)
                close();
            Tipped(draw, at + new float2(Margin, 92f) * k, k, shown.Car);
            _panel.Page("##wreckpage", at, box, k, 262f, page =>
            {
                page.Heading("This car");
                if (page.Keys("rerail", new KeyOf("Put it back on the track", placing, Look: KeyLook.Primary)) == 0)
                    send(new WreckCommand(shown.Id, shown.Site, WreckAction.Rerail));

                var cars = all.Where(w => w.Site == shown.Site).ToList();
                page.Heading("The wreck", cars.Count == 1 ? "1 car" : string.Create(CultureInfo.InvariantCulture, $"{cars.Count} cars"), Text);
                Cars(page, k, cars, shown.Id, picked);
                var up = torn?.Invoke(shown.Site);
                if (up is { } broken)
                    page.Reading("Track", broken ? "Torn up" : "Good", broken ? Stop : Clear);
                if (page.Keys("mend", new KeyOf("Mend the torn track", Enabled: up is not false)) == 0)
                    send(new WreckCommand(shown.Id, shown.Site, WreckAction.Repair));
                if (page.Keys("clear", new KeyOf("Clear the wreck away", Look: KeyLook.Danger)) == 0)
                    send(new WreckCommand(shown.Id, shown.Site, WreckAction.Clear));
            });
        });
    }

    private static bool Head(ImDrawListPtr draw, float2 at, float k, TrainCar car)
    {
        var (min, max) = (at + new float2(Margin, Margin) * k, at + new float2(Wide - Margin, 86f) * k);
        Bevel(draw, min, max, Well, true);
        var name = VehicleWindow.NameOf(car);
        var under = car.RoadNumber.Length > 0 ? $"{car.Def.Name}, derailed" : "Derailed";
        var type = 26f * k * HeadingScale;
        type *= MathF.Min((max.X - min.X - 56f * k) / Canvas.TextSize(PlateFont, type, name).X, 1f);
        var tall = Canvas.TextSize(PlateFont, type, name).Y;
        var y = (min.Y + max.Y - tall - 2f * k - Canvas.TextSize(WordFont, 14f * k, under).Y) * 0.5f;
        draw.AddText(PlateFont, type, new float2(min.X + 16f * k, y), Text, name);
        Instruments.Words(draw, 14f * k, new float2(min.X + 16f * k, y + tall + 2f * k), TextDim, under);
        return SidePanel.Cross(draw, new float2(max.X, min.Y), k);
    }

    /// The car tipped off the rails, as large as fits.
    private static void Tipped(ImDrawListPtr draw, float2 at, float k, TrainCar car)
    {
        const float Tip = 0.15f, Most = 400f, Highest = 20f;
        var (min, max) = (at, at + new float2(Wide - Margin * 2f, 170f) * k);
        Bevel(draw, min, max, Well, true);
        var metre = MathF.Min(Most / (float)car.Def.Length, Highest) * k;
        var foot = max.Y - 16f * k;
        draw.PushClipRect(min + new float2(k, k), max - new float2(k, k), true);
        draw.AddRectFilled(new float2(min.X, foot - 2f * k), new float2(max.X, foot + k), BevelLight);
        VehiclePictures.Draw(draw, car, new float2((min.X + max.X - (float)car.Def.Length * metre * MathF.Cos(Tip)) * 0.5f + 8f * k, foot + 5f * k), metre, tip: Tip);
        draw.PopClipRect();
    }

    /// The wreck's cars, in as many rows as they take, the one selected outlined.
    private static void Cars(Column page, float k, List<WreckPose> cars, int selected, Action<int> picked)
    {
        const float Metre = 6.9f, Tall = 50f, Pad = 6f;
        var draw = ImGui.GetWindowDrawList();
        var width = SidePanel.Inside * k;
        float Of(WreckPose car) => (float)car.Car.Def.Length * Metre * k + Pad * 2f * k;

        // (Which row each is in, for how tall it all is, first.)
        var places = new List<float2>(cars.Count);
        var (x, row) = (Pad * k, 0);
        foreach (var car in cars)
        {
            if (x > Pad * k && x + Of(car) > width - Pad * k)
                (x, row) = (Pad * k, row + 1);
            places.Add(new float2(x, (Pad + row * Tall) * k));
            x += Of(car);
        }

        var from = new float2(page.X, page.Y);
        Bevel(draw, from, from + new float2(width, ((row + 1) * Tall + Pad * 2f) * k), Well, true);
        for (var i = 0; i < cars.Count; i++)
        {
            var min = from + places[i];
            var max = min + new float2(Of(cars[i]), Tall * k);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"##wrecked{cars[i].Id}", max - min) && cars[i].Id != selected)
            {
                picked(cars[i].Id);
                Sfx.Toggle();
            }

            if (cars[i].Id == selected)
                draw.AddRect(min, max, Accent, 0f, ImDrawFlags.None, 2f * k);
            else if (ImGui.IsItemHovered())
                draw.AddRectFilled(min, max, RaisedHover);
            VehiclePictures.Draw(draw, cars[i].Car, new float2(min.X + Pad * k, max.Y - 6f * k), Metre * k);
        }

        page.Space((row + 1) * Tall + Pad * 2f + 6f);
    }
}
