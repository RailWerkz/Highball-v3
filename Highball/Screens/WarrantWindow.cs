using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The driven train's track warrants (the menu bar's Train menu), at the left (LeftPanel): each one's number, limits, track,
/// instructions and when it was issued, and Report clear, once the train's out of its limits.
public sealed class WarrantWindow
{
    private readonly LeftPanel _panel = new();
    private bool _shown;

    /// Shown or put away.
    public bool Shown
    {
        get => _shown;
        set
        {
            if (value == _shown)
                return;
            _shown = value;
            Sfx.Toggle();
        }
    }

    public void Draw(float2 size, Train? train, Interlocking signals, Action<Command> send, float top, float bottom)
    {
        if (!_panel.Update(ref _shown) || train is null)
            return;
        if (_panel.Draw("##warrants", size, top, bottom, _shown, "Track warrants", train.Symbol, page =>
        {
            var k = page.Width / (SidePanel.Wide - SidePanel.Margin * 2f);
            var draw = ImGui.GetWindowDrawList();
            foreach (var w in signals.Warrants.Values.Where(w => w.Train == train.Id).OrderBy(w => w.Id))
            {
                var (min, max) = (new float2(page.X, page.Y), new float2(page.X + page.Width, page.Y + 130f * k));
                Bevel(draw, min, max, Well, true);
                var (left, right) = (min.X + 15f * k, max.X - 15f * k);
                void Plate(float down, float size, Rgba colour, string words, float to) =>
                    Instruments.Clipped(draw, PlateFont, size * k * HeadingScale, new float2(left, min.Y + down * k), to, colour, words);
                var issued = $"Issued {w.Issued}";
                Plate(10f, 18f, Accent, $"Warrant {w.Id}", right);
                Instruments.Figures(draw, 14f * k, new float2(right, min.Y + 12f * k), TextDim, issued, Align.Right);
                Plate(37f, 17f, Text, w.From == w.To ? w.FromName : $"{w.FromName} to {w.ToName}", right);
                var track = w.Track.Length == 0 ? "Main" : char.IsDigit(w.Track[0]) ? $"Main {w.Track}" : w.Track;
                Instruments.Words(draw, 14f * k, new float2(left, min.Y + 61f * k), TextDim, $"{track}, {(w.Work == WarrantWork.WorkBetween ? "work between" : "proceed")}");
                var within = signals.Within(train, w);
                ImGui.BeginDisabled(within);
                if (Instruments.Key(draw, $"##clear{w.Id}", within ? "Still in its limits" : "Report clear", new float2(left, min.Y + 89f * k), new float2(right, min.Y + 117f * k), k, false,
                        look: KeyLook.Primary))
                    send(new WarrantClearCommand(w.Id));
                ImGui.EndDisabled();
                page.Space(138f);
            }
        }))
            Shown = false;
    }
}
