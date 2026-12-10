using Brutal.ImGuiApi;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// The game's messages: a short stack at the top right, under where the menu bar drops down, newest on top, each going after a few
/// seconds. One said again with the same key takes the old one's place (a signal's, a switch's: never two at once). A live one's words
/// are asked for every frame (a signal's aspect as it changes, a time lock counting down), and it goes once they're none.
public sealed class Messages
{
    /// How long one stays (seconds), how long a live one's kept at most, how long it takes to fade, and how many are shown at once.
    private const double Stays = 4.0, LiveFor = 30.0, Fades = 0.5;

    private const int Most = 4;

    private sealed class Message(string key, Func<string?> words, Rgba colour, double left)
    {
        public readonly string Key = key;
        public readonly Func<string?> Words = words;
        public readonly Rgba Colour = colour;
        public double Left = left;
        public string Last = "";
    }

    private readonly List<Message> _shown = [];

    /// Why something couldn't be done (the host's word, or the game's), in the refusals' colour.
    public void Refused(string why) => Say(why, () => why, Stop, Stays);

    /// A message under a key (one with the same key let go first): its words asked for each frame (none: it goes), in a colour, kept
    /// so long at most.
    public void Say(string key, Func<string?> words, Rgba colour, double seconds = Stays)
    {
        _shown.RemoveAll(m => m.Key == key);
        _shown.Insert(0, new Message(key, words, colour, seconds));
        if (_shown.Count > Most)
            _shown.RemoveRange(Most, _shown.Count - Most);
    }

    /// A live message (asked for every frame) kept till its words are none, LiveFor at most.
    public void Live(string key, Func<string?> words, Rgba colour) => Say(key, words, colour, LiveFor);

    /// Drawn at the top right of a view so big, from so far down it (under the menu bar and any card there); time gone on by so much. How
    /// far down the screen they reach (top, with none).
    public float Draw(float2 size, float top, float seconds)
    {
        var (font, height, line, pad, gap, margin) = (MonoBold, S(12f), S(15f), S(10f), S(6f), S(16f));
        var draw = ImGui.GetForegroundDrawList();
        var y = top + margin;
        for (var k = 0; k < _shown.Count; k++)
        {
            var message = _shown[k];
            message.Left -= seconds;
            var words = message.Words();
            if (words is null && message.Left > Fades)
                message.Left = Fades;
            if (message.Left <= 0.0)
            {
                _shown.RemoveAt(k--);
                continue;
            }

            if (words is not null)
                message.Last = words.ToUpperInvariant();
            var fade = (float)Math.Clamp(message.Left / Fades, 0.0, 1.0);
            var width = Canvas.TextSize(font, height, message.Last).X + pad * 2f;
            var min = new float2(size.X - margin - width, y);
            var max = new float2(size.X - margin, y + line + pad);
            draw.AddRectFilled(min, max, Surface.WithAlpha(0.9f * fade), S(6f));
            draw.AddRect(min, max, Stroke.WithAlpha(fade), S(6f));
            Canvas.Text(draw, font, height, new float2(min.X + pad, min.Y + pad * 0.5f), message.Colour.WithAlpha(fade), message.Last);
            y = max.Y + gap;
        }

        return _shown.Count == 0 ? top : y - gap;
    }
}
