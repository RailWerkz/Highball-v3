using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The driven train's couplings and air, each a thin strip along the bottom of the screen (above the Drive panel while it's up), its
/// lead end on the left: Coupling, a cell for each coupling coloured from buff (blue) through slack (grey) to draft (orange, then red),
/// a bar up for draft and down for buff, the hardest's figure and where it is; Air, a cell for each car, its brake pipe above (pale
/// charged, darker as it's reduced) and its brake cylinder below (filling red as it applies), the equalizing reservoir, the head's pipe
/// and the rear's (its EOT's) on the left. Hovered, a cell's own figures. Each shown from the Train menu or its key.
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

    /// Drawn for the driven train, their bottom at bottom (the screen's, or the Drive panel's top), Air over Coupling.
    public void Draw(float2 size, Train? train, float bottom, float dt)
    {
        if (train is null || train.Cars.Count == 0 || !Coupling && !Air)
            return;
        // (The lead end on the left: the cars as the train has them, or the other way round where its lead unit's at its back.)
        var flipped = train.LeadUnit >= 0 && train.LeadUnit >= train.Cars.Count / 2 && train.Cars.Count > 1;
        var (margin, height, gap) = (S(24f), S(26f), S(6f));
        var y = MathF.Min(bottom, size.Y) - S(14f);
        if (Coupling)
        {
            y -= height;
            DrawCoupling(train, flipped, new float2(margin, y), new float2(size.X - margin * 2f, height), dt);
            y -= gap;
        }

        if (Air)
        {
            y -= height;
            DrawAir(train, flipped, new float2(margin, y), new float2(size.X - margin * 2f, height));
        }
    }

    // --- Coupling. ---

    private static readonly Rgba BuffColour = Rgba.Hex(0x4DA3FF), SlackColour = Rgba.Hex(0x3A3F47), DraftColour = Rgba.Hex(0xFF9F1C);

    /// A coupling's colour, its force a share of full scale (- buff, + draft): blue through grey to orange, red past three quarters.
    private static Rgba ForceColour(double share)
    {
        var k = (float)Math.Clamp(Math.Abs(share), 0.0, 1.0);
        if (share < 0.0)
            return Rgba.Mix(SlackColour, BuffColour, MathF.Min(k / 0.75f, 1f));
        return k <= 0.75f ? Rgba.Mix(SlackColour, DraftColour, k / 0.75f) : Rgba.Mix(DraftColour, Stop, (k - 0.75f) / 0.25f);
    }

    private void DrawCoupling(Train train, bool flipped, float2 at, float2 size, float dt)
    {
        var forces = train.CouplerForce;
        var n = forces.Length;
        double ForceAt(int i) => flipped ? forces[n - 1 - i] : forces[i];
        var hardest = n == 0 ? -1 : Enumerable.Range(0, n).MaxBy(i => Math.Abs(ForceAt(i)));
        var most = hardest < 0 ? 0.0 : ForceAt(hardest);
        // (Up at once, down over a few seconds.)
        var want = Math.Max(Math.Abs(most) * 1.15, ScaleLeast);
        _scale = want > _scale ? want : _scale + (want - _scale) * Math.Min(dt / 3.0, 1.0);

        var draw = Panel(at, size);
        var figure = Math.Abs(most) < 500.0 ? DriveHud.Force(0.0) : $"{DriveHud.Force(Math.Abs(most))} {(most > 0.0 ? "draft" : "buff")}";
        var label = Label(draw, at, size, "COUPLER", figure, Math.Abs(most) < 500.0 ? TextDim : ForceColour(most / _scale));
        if (n == 0)
            return;

        var (x0, x1) = (at.X + label, at.X + size.X - S(8f));
        var (top, bottom) = (at.Y + S(4f), at.Y + size.Y - S(4f));
        var middle = (top + bottom) * 0.5f;
        var cell = (x1 - x0) / n;
        var pad = cell >= S(4f) ? MathF.Max(1f, cell * 0.12f) : 0f;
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
            draw.AddLine(new float2(l, top - S(2f)), new float2(MathF.Max(r, l + 2f), top - S(2f)), Text, S(2f));
            draw.AddLine(new float2(l, bottom + S(2f)), new float2(MathF.Max(r, l + 2f), bottom + S(2f)), Text, S(2f));
        }

        if (Hovered(x0, x1, at.Y, at.Y + size.Y, n) is { } k)
        {
            var (a, b) = flipped ? (n - k + 1, n - k) : (k + 1, k + 2);
            var f = ForceAt(k);
            ImGui.SetTooltip(string.Create(CultureInfo.InvariantCulture,
                $"Coupling {k + 1}, cars {Math.Min(a, b)}-{Math.Max(a, b)}: {(Math.Abs(f) < 500.0 ? "slack" : $"{DriveHud.Force(Math.Abs(f))} {(f > 0.0 ? "draft" : "buff")}")}"));
        }
    }

    // --- Air. ---

    private static readonly Rgba PipeLow = Rgba.Hex(0x1C222B), PipeFull = Rgba.Hex(0xC9D6E6), CylinderOff = Rgba.Hex(0x1C222B);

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

    private static void DrawAir(Train train, bool flipped, float2 at, float2 size)
    {
        var cars = train.Cars;
        var n = cars.Count;
        TrainCar CarAt(int i) => cars[flipped ? n - 1 - i : i];
        var inv = CultureInfo.InvariantCulture;
        var head = train.LeadUnit >= 0 ? cars[train.LeadUnit] : CarAt(0);
        var rear = CarAt(n - 1);

        var draw = Panel(at, size);
        var figure = string.Create(inv, $"EQ {head.Equalizing:0}  BP {head.BrakePipe:0}  {(train.HasEot ? "EOT" : "REAR")} {rear.BrakePipe:0}");
        var label = Label(draw, at, size, "AIR", figure, Text);

        var (x0, x1) = (at.X + label, at.X + size.X - S(8f));
        var (top, bottom) = (at.Y + S(4f), at.Y + size.Y - S(4f));
        var middle = MathF.Round((top + bottom) * 0.5f);
        var cell = (x1 - x0) / n;
        var pad = cell >= S(4f) ? MathF.Max(1f, cell * 0.12f) : 0f;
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

        if (Hovered(x0, x1, at.Y, at.Y + size.Y, n) is { } k)
        {
            var car = CarAt(k);
            ImGui.SetTooltip(string.Create(inv,
                $"Car {(flipped ? n - k : k + 1)}: brake pipe {car.BrakePipe:0} psi, cylinder {car.Cylinder:0} psi, reservoir {car.Auxiliary:0} psi"));
        }
    }

    // --- Shared. ---

    /// The strip's plate drawn (behind the windows, over the world); its draw list.
    private static ImDrawListPtr Panel(float2 at, float2 size)
    {
        var draw = ImGui.GetBackgroundDrawList();
        draw.AddRectFilled(at, at + size, Surface.WithAlpha(0.86f), S(6f));
        return draw;
    }

    /// Its name and figure on the left, each in its own column; how far in the cells start.
    private static float Label(ImDrawListPtr draw, float2 at, float2 size, string name, string figure, Rgba colour)
    {
        var (type, nameWidth, figureWidth) = (S(13f), S(78f), S(210f));
        var y = at.Y + (size.Y - Canvas.TextSize(MonoBold, type, "0").Y) * 0.5f;
        Canvas.Text(draw, MonoBold, type, new float2(at.X + S(10f), y), TextDim, name);
        Canvas.Text(draw, MonoBold, type, new float2(at.X + S(10f) + nameWidth, y), colour, figure);
        return S(10f) + nameWidth + figureWidth;
    }

    /// The cell under the pointer, if it's over the strip (and no window is).
    private static int? Hovered(float x0, float x1, float top, float bottom, int n)
    {
        var mouse = ImGui.GetIO().MousePos;
        if (ImGui.GetIO().WantCaptureMouse || mouse.X < x0 || mouse.X >= x1 || mouse.Y < top || mouse.Y > bottom)
            return null;
        return Math.Clamp((int)((mouse.X - x0) / (x1 - x0) * n), 0, n - 1);
    }
}
