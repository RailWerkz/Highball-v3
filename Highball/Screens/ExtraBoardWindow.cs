using System.Text;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F4 in a game: the route's Extra Board (Sim.ExtraBoard), at the left (LeftPanel). The places saved are listed: Travel (or a
/// double-click) takes the camera to the one picked, Rename gives it the name typed, Delete takes it off; and under them, a name typed
/// and Save keeps where the camera is under it.
public sealed class ExtraBoardWindow
{
    private readonly LeftPanel _panel = new();
    private bool _shown;
    private ImInputString _name = new(ExtraBoard.LongestName * 4 + 1, []);
    private string? _picked, _failed;

    public void Update()
    {
        if (Bindings.Pressed("Window.ExtraBoard"))
            Shown = !Shown;
    }

    /// Shown or put away (its key, or the menu bar's Train menu).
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

    /// Drawn between top and bottom: here, where the camera is now (under a name; none, the ground's not open yet); travel takes it to a
    /// place.
    public void Draw(float2 size, string route, ExtraBoard? board, Func<string, ExtraBoardPlace>? here, Action<ExtraBoardPlace> travel, float top, float bottom)
    {
        if (!_panel.Update(ref _shown) || board is null || here is null)
            return;
        if (_panel.Draw("##extraboard", size, top, bottom, _shown, "Extra Board", route, page =>
        {
            var name = ExtraBoard.Fit(_name.ToString());
            var taken = board.Find(name);
            var places = board.Places;
            var picked = _picked is { } was ? board.Find(was) : null;

            page.Heading("Places");
            var (row, twice) = page.List("extralist", 220f, places.Count, i => places[i].Name, null, picked is null ? -1 : places.ToList().IndexOf(picked));
            if (row >= 0)
                (_picked, picked) = (places[row].Name, places[row]);
            // (Another's name isn't taken; its own, written another way, is.)
            var key = page.Keys("extra", new KeyOf("Travel", Enabled: picked is not null, Look: KeyLook.Primary),
                new KeyOf("Rename", Enabled: picked is not null && name.Length > 0 && (taken is null || taken == picked)), new KeyOf("Delete", Enabled: picked is not null));
            if (picked is not null)
            {
                if (key == 0 || twice)
                    travel(picked);
                else if (key == 1)
                {
                    _failed = board.Rename(picked, name);
                    _picked = name;
                    Clear();
                }
                else if (key == 2)
                {
                    _failed = board.Remove(picked);
                    _picked = null;
                }
            }

            page.Heading("Save where the camera is");
            page.Box("extraname", _name, "Name", 113f);
            if (page.KeyBeside("extrasave", "Save", 110f, name.Length > 0 && taken is null))
            {
                _failed = board.Add(here(name));
                _picked = name;
                Clear();
            }

            if (_failed is { } why)
                page.Said(why, Stop);
        }))
            Shown = false;
    }

    private void Clear() => _name = new ImInputString(ExtraBoard.LongestName * 4 + 1, Encoding.UTF8.GetBytes(""));
}
