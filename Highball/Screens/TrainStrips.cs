using System.Globalization;
using Brutal.ImGuiApi;
using Highball.App;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// What's drawn the length of a train, a band each across the foot of the screen (the Drive panel stands on them), its lead end on the
/// left. The driven train's: Air, a cell for each car, its brake pipe above (pale charged, darker as it's reduced) and its brake
/// cylinder below (filling red as it applies), the equalizing reservoir, the head's pipe and the rear's (its EOT's) on the left; and
/// Coupler, a cell for each coupling coloured from buff (blue) through slack to draft (yellow, then red), a bar up for draft and down for
/// buff, the hardest's figure on the left. Hovered, a cell's own figures; each shown from the Train menu or its key. Over them, while a
/// vehicle or a coupling's selected (VehicleWindow, CouplingWindow), its train, a picture of each car, clicked to select it.
public sealed class TrainStrips
{
    public bool Coupling { get; set; }
    public bool Air { get; set; }

    /// The coupling strip's full scale (newtons): the hardest force, eased so it doesn't jump about, never under ScaleLeast.
    private double _scale = ScaleLeast;
    private const double ScaleLeast = 100_000.0;

    public void Update()
    {
        if (Bindings.Pressed("Window.Coupling"))
        {
            Coupling = !Coupling;
            Sfx.Toggle();
        }

        if (Bindings.Pressed("Window.Air"))
        {
            Air = !Air;
            Sfx.Toggle();
        }
    }

    /// How tall a strip is, and the train's pictures (at 1080 lines); how far up the screen it all reaches, eased as it changes.
    private const float StripHeight = 30f, PicturesHeight = 80f;
    private float _height;

    /// Drawn for the driven train, and the train a vehicle or a coupling's selected in (its place in it, or the first and last
    /// of its two cars'; picked: another clicked), across the screen as far as right. How far down the screen their top is (the screen's bottom with none).
    public float Draw(float2 size, float right, Train? train, Train? shown, (int First, int Last) selected, Action<int> picked, float dt)
    {
        var k = MathF.Min(S(1f), size.X / 1920f);
        var driven = train is { Cars.Count: > 0 };
        var strip = MathF.Round(StripHeight * k);
        var pictures = shown is not null && selected.First >= 0 && selected.Last < shown.Cars.Count ? MathF.Round(PicturesHeight * k) : 0f;
        var want = pictures + (driven && Air ? strip : 0f) + (driven && Coupling ? strip : 0f);
        _height = RailWerkz.UI.Anim.Tween.ReduceMotion || MathF.Abs(want - _height) < 0.5f ? want : _height + (want - _height) * (1f - MathF.Exp(-dt * 14f));
        var y = size.Y;
        if (driven && Coupling)
        {
            y -= strip;
            DriveHud.Panel("##couplerstrip", new float2(0f, y), new float2(right, strip), true, (draw, at) => DrawCoupling(draw, train!, Flipped(train!), at, new float2(right, strip), k, dt));
        }

        if (driven && Air)
        {
            y -= strip;
            DriveHud.Panel("##airstrip", new float2(0f, y), new float2(right, strip), true, (draw, at) => DrawAir(draw, train!, Flipped(train!), at, new float2(right, strip), k));
        }

        if (pictures > 0f)
            DrawTrain(new float2(0f, y - pictures), new float2(right, pictures), k, shown!, selected, picked);
        else
            _seen = (-1, -1);
        return size.Y - _height;
    }

    /// Whether a train's lead end is its cars' other end from the first (its lead unit at its back).
    internal static bool Flipped(Train train) => train.LeadUnit >= 0 && train.LeadUnit >= train.Cars.Count / 2 && train.Cars.Count > 1;

    // --- The train's pictures. ---

    /// The vehicle last brought into view (its train, its place).
    private (int Train, int Car) _seen = (-1, -1);

    private void DrawTrain(float2 at, float2 size, float k, Train train, (int First, int Last) selected, Action<int> picked)
    {
        const float Metre = 8f;
        var (metre, pad, gap) = (Metre * k, 5f * k, 3f * k);
        ImGui.SetNextWindowPos(at, ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(0f, 0f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, new float2(1f, 1f));
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 7f * k);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(1f).Float4);
        PopOut.KeepNextIn();
        if (ImGui.Begin("##trainpictures", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings
            | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.HorizontalScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var draw = ImGui.GetWindowDrawList();
            var (flipped, n) = (Flipped(train), train.Cars.Count);
            float Wide(TrainCar car) => (float)car.Def.Length * metre + pad * 2f;
            var from = at.X + 10f * k - ImGui.GetScrollX();
            var (x, foot) = (from, at.Y + size.Y - 11f * k);
            for (var i = 0; i < n; i++)
            {
                var place = flipped ? n - 1 - i : i;
                var car = train.Cars[place];
                var wide = Wide(car);
                var on = place >= selected.First && place <= selected.Last;
                if (place == selected.First && _seen != (train.Id, place))
                {
                    // (Selected elsewhere: brought into view.)
                    if (x < at.X || x + wide > at.X + size.X)
                        ImGui.SetScrollX(MathF.Max(x - from - (size.X - wide) * 0.5f, 0f));
                    _seen = (train.Id, place);
                }

                if (x + wide > at.X && x < at.X + size.X)
                {
                    var (min, max) = (new float2(x, at.Y + 5f * k), new float2(x + wide, foot + 3f * k));
                    ImGui.SetCursorScreenPos(min);
                    if (ImGui.InvisibleButton($"##car{place}", max - min) && !(on && selected.First == selected.Last))
                    {
                        _seen = (train.Id, place);
                        picked(place);
                        Sfx.Toggle();
                    }

                    if (on)
                    {
                        draw.AddRectFilled(min, max, Well);
                        draw.AddRect(min, max, Accent, 0f, ImDrawFlags.None, 2f * k);
                    }
                    else if (ImGui.IsItemHovered())
                        draw.AddRectFilled(min, max, RaisedHover);
                    if (!VehiclePictures.Draw(draw, car, new float2(x + pad, foot), metre, frontRight: car.Reversed != flipped))
                        draw.AddRectFilled(new float2(x + pad, foot - 3.2f * metre), new float2(x + wide - pad, foot - 0.8f * metre), Raised);
                }

                x += wide + gap;
            }

            ImGui.SetCursorScreenPos(new float2(x + 7f * k, at.Y));
            ImGui.Dummy(new float2(1f, 1f));
            if (ImGui.IsWindowHovered() && ImGui.GetIO().MouseWheel is var wheel and not 0f)
                ImGui.SetScrollX(Math.Clamp(ImGui.GetScrollX() - wheel * 160f * k, 0f, ImGui.GetScrollMaxX()));
            Bevel(draw, at, at + size, null, false);
        }

        ImGui.End();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(5);
    }

    // --- Coupling. ---

    private static Rgba BuffColour => Info;
    private static Rgba SlackColour => RaisedHover;
    private static Rgba DraftColour => Approach;

    /// A coupling's colour, its force a share of full scale (- buff, + draft): blue through slack to yellow, red past three quarters.
    private static Rgba ForceColour(double share)
    {
        var k = (float)Math.Clamp(Math.Abs(share), 0.0, 1.0);
        if (share < 0.0)
            return Rgba.Mix(SlackColour, BuffColour, MathF.Min(k / 0.75f, 1f));
        return k <= 0.75f ? Rgba.Mix(SlackColour, DraftColour, k / 0.75f) : Rgba.Mix(DraftColour, Stop, (k - 0.75f) / 0.25f);
    }

    private void DrawCoupling(ImDrawListPtr draw, Train train, bool flipped, float2 at, float2 size, float k, float dt)
    {
        var forces = train.CouplerForce;
        var n = forces.Length;
        double ForceAt(int i) => flipped ? forces[n - 1 - i] : forces[i];
        var hardest = n == 0 ? -1 : Enumerable.Range(0, n).MaxBy(i => Math.Abs(ForceAt(i)));
        var most = hardest < 0 ? 0.0 : ForceAt(hardest);
        // (Up at once, down over a few seconds.)
        var want = Math.Max(Math.Abs(most) * 1.15, ScaleLeast);
        _scale = want > _scale ? want : _scale + (want - _scale) * Math.Min(dt / 3.0, 1.0);

        var figure = Math.Abs(most) < 500.0 ? DriveHud.Force(0.0) : $"{DriveHud.Force(Math.Abs(most))} {(most > 0.0 ? "draft" : "buff")}";
        var label = Label(draw, at, size, k, "Coupler", figure, Math.Abs(most) < 500.0 ? TextDim : ForceColour(most / _scale));
        if (n == 0)
            return;

        var (x0, x1) = (at.X + label, at.X + size.X - 8f * k);
        var (top, bottom) = (at.Y + 4f * k, at.Y + size.Y - 4f * k);
        var middle = (top + bottom) * 0.5f;
        var cell = (x1 - x0) / n;
        var pad = cell >= 4f * k ? MathF.Max(1f, cell * 0.12f) : 0f;
        draw.AddLine(new float2(x0, middle), new float2(x1, middle), Stroke, 1f);
        for (var i = 0; i < n; i++)
        {
            var share = ForceAt(i) / _scale;
            var colour = ForceColour(share);
            var (l, r) = (MathF.Round(x0 + i * cell + pad), MathF.Round(x0 + (i + 1) * cell - pad));
            if (r <= l)
                r = l + 1f;
            // (Faint across its whole height, its bar from the middle: up for draft, down for buff.)
            draw.AddRectFilled(new float2(l, top), new float2(r, bottom), colour.WithAlpha(0.22f));
            var reach = (float)Math.Clamp(Math.Abs(share), 0.0, 1.0) * (bottom - top) * 0.5f;
            if (reach >= 0.5f)
                draw.AddRectFilled(new float2(l, share > 0.0 ? middle - reach : middle), new float2(r, share > 0.0 ? middle : middle + reach), colour);
        }

        // (The hardest's marked above and below its cell.)
        if (Math.Abs(most) >= 500.0)
        {
            var (l, r) = (x0 + hardest * cell, x0 + (hardest + 1) * cell);
            draw.AddLine(new float2(l, top - 2f * k), new float2(MathF.Max(r, l + 2f), top - 2f * k), Text, 2f * k);
            draw.AddLine(new float2(l, bottom + 2f * k), new float2(MathF.Max(r, l + 2f), bottom + 2f * k), Text, 2f * k);
        }

        if (Hovered(x0, x1, at.Y, at.Y + size.Y, n) is { } over)
        {
            var (a, b) = flipped ? (n - over + 1, n - over) : (over + 1, over + 2);
            var f = ForceAt(over);
            ImGui.SetTooltip(string.Create(CultureInfo.InvariantCulture,
                $"Coupling {over + 1}, cars {Math.Min(a, b)}-{Math.Max(a, b)}: {(Math.Abs(f) < 500.0 ? "slack" : $"{DriveHud.Force(Math.Abs(f))} {(f > 0.0 ? "draft" : "buff")}")}"));
        }
    }

    // --- Air. ---

    private static Rgba PipeLow => Well;
    private static Rgba PipeFull => Rgba.Mix(TextDim, Text, 0.5f);
    private static Rgba CylinderOff => Well;

    /// The pipe's shade: most of it over the service range (a full service down to dark), the rest below it.
    private static Rgba PipeColour(double psi)
    {
        const double Service = 35.0;
        var floor = AirBrake.Charged - Service;
        var k = psi >= floor ? 0.25 + 0.75 * (psi - floor) / Service : 0.25 * Math.Max(psi, 0.0) / floor;
        return Rgba.Mix(PipeLow, PipeFull, (float)Math.Clamp(k, 0.0, 1.0));
    }

    /// A full emergency's cylinder pressure, about (psi): the cylinder's red at it.
    private const double CylinderFull = 75.0;

    private static void DrawAir(ImDrawListPtr draw, Train train, bool flipped, float2 at, float2 size, float k)
    {
        var cars = train.Cars;
        var n = cars.Count;
        TrainCar CarAt(int i) => cars[flipped ? n - 1 - i : i];
        var inv = CultureInfo.InvariantCulture;
        var head = train.LeadUnit >= 0 ? cars[train.LeadUnit] : CarAt(0);
        var rear = CarAt(n - 1);

        var figure = string.Create(inv, $"EQ {head.Equalizing:0}  BP {head.BrakePipe:0}  {(train.HasEot ? "EOT" : "REAR")} {rear.BrakePipe:0}");
        var label = Label(draw, at, size, k, "Air", figure, Text);

        var (x0, x1) = (at.X + label, at.X + size.X - 8f * k);
        var (top, bottom) = (at.Y + 4f * k, at.Y + size.Y - 4f * k);
        var middle = MathF.Round((top + bottom) * 0.5f);
        var cell = (x1 - x0) / n;
        var pad = cell >= 4f * k ? MathF.Max(1f, cell * 0.12f) : 0f;
        for (var i = 0; i < n; i++)
        {
            var car = CarAt(i);
            var (l, r) = (MathF.Round(x0 + i * cell + pad), MathF.Round(x0 + (i + 1) * cell - pad));
            if (r <= l)
                r = l + 1f;
            draw.AddRectFilled(new float2(l, top), new float2(r, middle - 1f), PipeColour(car.BrakePipe));
            var applied = (float)Math.Clamp(car.Cylinder / CylinderFull, 0.0, 1.0);
            draw.AddRectFilled(new float2(l, middle + 1f), new float2(r, bottom), applied < 0.02f ? CylinderOff : Rgba.Mix(CylinderOff, Stop, 0.25f + 0.75f * applied));
        }

        if (Hovered(x0, x1, at.Y, at.Y + size.Y, n) is { } over)
        {
            var car = CarAt(over);
            ImGui.SetTooltip(string.Create(inv,
                $"Car {(flipped ? n - over : over + 1)}: brake pipe {car.BrakePipe:0} psi, cylinder {car.Cylinder:0} psi, reservoir {car.Auxiliary:0} psi"));
        }
    }

    // --- Shared. ---

    /// Its name and figure on the left, each in its own column; how far in the cells start.
    private static float Label(ImDrawListPtr draw, float2 at, float2 size, float k, string name, string figure, Rgba colour)
    {
        var (type, left, nameWidth, figureWidth) = (14f * k, 18f * k, 74f * k, 216f * k);
        var y = at.Y + (size.Y - Canvas.TextSize(WordFont, type, name).Y) * 0.5f;
        Instruments.Words(draw, type, new float2(at.X + left, y), TextDim, name);
        Instruments.Figures(draw, type, new float2(at.X + left + nameWidth, at.Y + (size.Y - Canvas.TextSize(Mono, type, figure).Y) * 0.5f), colour, figure);
        return left + nameWidth + figureWidth;
    }

    /// The cell under the pointer, if it's over the strip.
    private static int? Hovered(float x0, float x1, float top, float bottom, int n)
    {
        var mouse = ImGui.GetIO().MousePos;
        if (!ImGui.IsWindowHovered() || mouse.X < x0 || mouse.X >= x1 || mouse.Y < top || mouse.Y > bottom)
            return null;
        return Math.Clamp((int)((mouse.X - x0) / (x1 - x0) * n), 0, n - 1);
    }
}
