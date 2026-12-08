using System.Globalization;
using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// A wrecked car clicked in a game, on a card that looks as the coupling window's does and slides in and out where it does: the car,
/// how many cars its wreck has; putting it back on the track (asked for here, then placed as a train is, by a ghost where a click would
/// put it), mending the track its wreck tore up, and clearing the whole wreck away. Each is a command to the host; why the last couldn't
/// be done shown under it.
public sealed class WreckWindow
{
    private static float Inner => S(300f);

    private readonly RailWerkz.UI.Anim.Slide _slide = new();
    private WreckPose? _shown;
    private float _y;
    public float Height { get; private set; }

    /// Why the last thing asked of it couldn't be done (the host's word), till another wreck's shown.
    public string? Notice { get; set; }

    /// Drawn for a wrecked car (none: slid out), with all the wrecked cars (for how many share its wreck), what's done with a command,
    /// what's done when it's closed, and the room down the screen it's kept within (top and bottom).
    public void Draw(float2 size, WreckPose? wreck, IReadOnlyList<WreckPose> all, Action<Command> send, Action close, float top, float bottom)
    {
        if (wreck is { } now && _shown is { } was && was.Id != now.Id)
            Notice = null;
        if (wreck is not null)
            _shown = wreck;
        var slid = _slide.Update(wreck is not null);
        if (!_slide.Seen || _shown is not { } shown)
            return;

        var (margin, width) = (S(16f), Inner + S(24f));
        var (above, below) = (MathF.Max(top, 0f) + margin, MathF.Min(bottom, size.Y) - margin);
        var y = top <= 0f ? above : MathF.Max(above, (above + below - Height) * 0.5f);
        _y = _slide.Home && !RailWerkz.UI.Anim.Tween.ReduceMotion ? _y + (y - _y) * (1f - MathF.Exp(-ImGui.GetIO().DeltaTime * 10f)) : y;
        ImGui.SetNextWindowPos(new float2(size.X - margin - width + (width + margin * 2f) * (1f - slid), _y), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new float2(width, 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(12f), S(12f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(4f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new float2(S(6f), S(4f)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(6f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Surface.WithAlpha(0.9f).Float4);
        ImGui.PushStyleColor(ImGuiCol.Border, Stroke.Float4);
        ImGui.PushFont(MonoBold, S(12f));
        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollbar
            | ImGuiWindowFlags.AlwaysAutoResize | (_slide.Home && wreck is not null ? ImGuiWindowFlags.None : ImGuiWindowFlags.NoInputs);
        if (ImGui.Begin("##wreck"u8, flags))
        {
            Height = ImGui.GetWindowHeight();
            if (OverlayCard.Title("WRECK") && wreck is not null)
                close();
            var car = shown.Car;
            Reading("CAR", (car.RoadNumber.Length > 0 ? car.RoadNumber : car.Def.Name).ToUpperInvariant(), Inner);
            Reading("CARS IN THE WRECK", all.Count(w => w.Site == shown.Site).ToString(CultureInfo.InvariantCulture), Inner);
            Section("THIS CAR");
            if (ImGui.Button("PUT IT BACK ON THE TRACK"u8, new float2(Inner, 0f)))
                send(new WreckCommand(shown.Id, shown.Site, WreckAction.Rerail));
            Section("THE WRECK");
            if (ImGui.Button("MEND THE TORN TRACK"u8, new float2(Inner, 0f)))
                send(new WreckCommand(shown.Id, shown.Site, WreckAction.Repair));
            if (ImGui.Button("CLEAR THE WRECK AWAY"u8, new float2(Inner, 0f)))
                send(new WreckCommand(shown.Id, shown.Site, WreckAction.Clear));
            if (Notice is { } why)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, Stop.Float4);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Inner);
                ImGui.TextWrapped(why.ToUpperInvariant());
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
            }
        }

        ImGui.End();
        ImGui.PopFont();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(5);
    }
}
