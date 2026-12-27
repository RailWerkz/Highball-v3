using System.Globalization;
using System.Text;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Settings;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A page setting up a game (ScenarioScreen, JoinScreen): a list down the left, what's picked in it beside that, a train along under
/// them, and the page's keys along its foot. Its parts, in the game's own windows' look; sizes are at 1080 lines.
public abstract class SetupScreen : MenuScreen
{
    protected override bool Footed => true;
    protected override float ScaleOf(float2 size) => MenuParts.Framed(size);

    /// How wide the list is, how far apart the page's parts are, how tall the train's strip is, a list's row, and its names' row.
    protected const float ListWide = 680f, Gap = 14f, StripTall = 178f, RowTall = 42f, NamesTall = 34f;

    protected static ImInputString Filled(string text, int longest) => new(longest + 1, Encoding.UTF8.GetBytes(text));

    /// A port typed, if it's one.
    protected static int? PortOf(ImInputString typed) => int.TryParse(typed.ToString(), out var port) && port is > 0 and < 65536 ? port : null;

    protected static string When(DateTime saved) => saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// A saved consist's cars, as it's made up.
    protected static TrainCar[] Made(SavedConsist train) => [.. train.Cars.Select(c => c.Make()).OfType<TrainCar>()];

    /// Down a list with the arrows: the row they take it to.
    protected static int Stepped(int row, int by, int first, int count)
    {
        var to = Math.Clamp(row + by, first, Math.Max(count - 1, first));
        if (to != row)
            Sfx.Hover();
        return to;
    }

    /// A list filling a box, its columns' names over it (each so far across; the last at the right edge): which was clicked, and whether twice.
    protected static (int Row, bool Twice) Table(ImDrawListPtr draw, string id, float2 min, float2 max, float k, (string Name, float At)[] columns, int count, int on, bool reveal,
        MenuParts.DrawRow each)
    {
        Bevel(draw, min, max, Well, true);
        var line = new float2(MathF.Max(1f, k), MathF.Max(1f, k));
        var names = min.Y + NamesTall * k;
        draw.AddRectFilled(min + line, new float2(max.X - line.X, names), Rgba.Lerp(Well, Raised, 0.6f));
        for (var i = 0; i < columns.Length; i++)
        {
            var last = i > 0 && i == columns.Length - 1;
            MenuParts.Words(draw, 15f, new float2(last ? max.X - 16f * k : min.X + columns[i].At * k, min.Y + NamesTall * 0.5f * k), k, TextDim, columns[i].Name, last ? Align.Right : Align.Left);
        }

        return MenuParts.Rows(id, new float2(min.X + line.X, names), max - line, k, RowTall, count, on, reveal, each);
    }

    /// A short list, as tall as what's in it down to so far, each row's name and (kind) what it is at its right: which was clicked, and
    /// whether twice.
    protected static (int Row, bool Twice) Choices(ImDrawListPtr draw, string id, float2 min, float right, float foot, float k, int count, int on, Func<int, string> name, Func<int, string>? kind = null)
    {
        var line = new float2(MathF.Max(1f, k), MathF.Max(1f, k));
        var max = new float2(right, MathF.Min(min.Y + count * MathF.Round(RowTall * k) + 2f * line.Y + 1f, foot));
        Bevel(draw, min, max, Well, true);
        return MenuParts.Rows(id, min + line, max - line, k, RowTall, count, on, false, (list, i, a, b, picked) =>
        {
            var edge = b.X - 16f * k;
            if (kind?.Invoke(i) is { Length: > 0 } what)
            {
                MenuParts.Words(list, 16f, new float2(edge, (a.Y + b.Y) * 0.5f), k, picked ? OnAccent : TextDim, what, Align.Right);
                edge -= MenuParts.WordsWide(16f, k, what) + 12f * k;
            }

            Name(list, name(i), a, edge, b.Y, k, picked);
        });
    }

    /// A row's name, cut off where its room ends.
    protected static void Name(ImDrawListPtr list, string name, float2 min, float right, float foot, float k, bool picked, float inset = 16f)
    {
        list.PushClipRect(min, new float2(right, foot), true);
        MenuParts.Words(list, 18f, new float2(min.X + inset * k, (min.Y + foot) * 0.5f), k, picked ? OnAccent : Text, name);
        list.PopClipRect();
    }

    /// A name and when it was saved, across a row.
    protected static void NameAndWhen(ImDrawListPtr list, string name, DateTime saved, float2 a, float2 b, float k, bool picked)
    {
        var edge = b.X - 16f * k - MenuParts.Figures(list, 16f, new float2(b.X - 16f * k, (a.Y + b.Y) * 0.5f), k, picked ? OnAccent : TextDim, When(saved), Align.Right);
        Name(list, name, a, edge - 12f * k, b.Y, k, picked);
    }

    /// A heading in the accent.
    protected static void Section(ImDrawListPtr draw, string words, float2 at, float k) => MenuParts.Heading(draw, 20f, at + new float2(0f, 12f * k), k, Accent, words);

    /// A large name, cut off where its room ends.
    protected static void Large(ImDrawListPtr draw, string words, float2 at, float right, float k)
    {
        draw.PushClipRect(at, new float2(right, at.Y + 44f * k), true);
        MenuParts.Heading(draw, 32f, at + new float2(0f, 20f * k), k, Text, words);
        draw.PopClipRect();
    }

    /// Readings one under another, each its name and its figure at the right: how far down they come.
    protected static float Readings(ImDrawListPtr draw, float2 at, float wide, float k, IEnumerable<(string Name, string Figure)> readings)
    {
        foreach (var (name, figure) in readings)
        {
            MenuParts.Words(draw, 17f, at + new float2(0f, 11f * k), k, TextDim, name);
            MenuParts.Figures(draw, 16f, at + new float2(wide, 11f * k), k, Text, figure, Align.Right);
            at.Y += 34f * k;
        }

        return at.Y;
    }

    /// A consist's symbol, how many engines and cars, how long and how heavy.
    protected static IEnumerable<(string, string)> Facts(SavedConsist train, TrainCar[] cars)
    {
        var engines = cars.Count(c => c.Def.Kind == VehicleKind.Locomotive);
        if (train.Symbol.Length > 0)
            yield return ("Symbol", train.Symbol);
        yield return ("Engines", engines.ToString(CultureInfo.InvariantCulture));
        yield return ("Cars", (cars.Length - engines).ToString(CultureInfo.InvariantCulture));
        yield return ("Length", Units.Length(cars.Sum(c => c.Def.Length)));
        yield return ("Weight", ConsistWindow.Mass(cars.Sum(c => c.Mass)));
    }

    /// A box to type in, its name at its left.
    protected static void Field(ImDrawListPtr draw, string name, ImInputString into, float2 min, float left, float right, float tall, float k, bool digits)
    {
        MenuParts.Words(draw, 17f, new float2(min.X, min.Y + tall * 0.5f * k), k, TextDim, name);
        Instruments.Box(draw, $"##{name}", into, new float2(left, min.Y), new float2(right, min.Y + tall * k), k * 1.5f, digits: digits, all: true);
    }

    /// The train picked from the side, all its cars in their order (the wheel goes along it where it's longer than there's room for), each
    /// engine's name and number under it.
    protected static void Strip(ImDrawListPtr draw, string name, TrainCar[] cars, float2 min, float2 max, float k)
    {
        const float Metre = 10.4f, Coupling = 0.9f;
        MenuParts.Panel(draw, min, max);
        (min, max) = (min + new float2(16f, 12f) * k, max - new float2(16f, 8f) * k);
        ImGui.SetCursorScreenPos(min);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 9f * k);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new float4(0f, 0f, 0f, 0f));
        // (Each train's own, so another picked is seen from its front.)
        if (ImGui.BeginChild($"##cars{name}", max - min, ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0f)
                ImGui.SetScrollX(Math.Clamp(ImGui.GetScrollX() - wheel * 160f * k, 0f, ImGui.GetScrollMaxX()));
            var list = ImGui.GetWindowDrawList();
            var (start, foot) = (ImGui.GetCursorScreenPos().X, max.Y - 46f * k);
            var x = start;
            foreach (var car in cars)
            {
                var (a, b) = (x, x + (float)car.Def.Length * Metre * k);
                x = b + Coupling * Metre * k;
                if (b < min.X || a > max.X)
                    continue;
                VehiclePictures.Draw(list, car, new float2(a, foot), Metre * k, car.Reversed);
                if (car.Def.Kind != VehicleKind.Locomotive)
                    continue;
                var number = $"{car.Livery.Name} {(car.RoadNumber.Length > 0 ? car.RoadNumber : car.Livery.Number)}";
                var (wide, model, middle) = (MenuParts.WordsWide(16f, k, number), MenuParts.WordsWide(16f, k, " " + car.Def.Name), foot + 19f * k);
                var both = wide + model <= b - a;
                var left = MathF.Max((a + b - wide - (both ? model : 0f)) * 0.5f, a);
                list.PushClipRect(new float2(a, foot), new float2(b, max.Y), true);
                MenuParts.Words(list, 16f, new float2(left, middle), k, Text, number);
                if (both)
                    MenuParts.Words(list, 16f, new float2(left + wide, middle), k, TextDim, " " + car.Def.Name);
                list.PopClipRect();
            }

            var end = MathF.Max(x - Coupling * Metre * k, start + 1f);
            if (cars.Length > 0)
                list.AddRectFilled(new float2(start, foot), new float2(end, foot + MathF.Max(2f, 3f * k)), TextFaint);
            ImGui.Dummy(new float2(end - start, 1f));
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }
}
