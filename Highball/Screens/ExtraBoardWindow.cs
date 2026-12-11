using System.Text;
using Brutal.ImGuiApi;
using Highball.Input;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F4 in a game: the route's Extra Board (Sim.ExtraBoard). A name typed and Save keeps where the camera is under it; the places saved
/// are listed under that: Travel (or a double-click) takes the camera to the one picked, Rename gives it the name typed, Delete takes
/// it off.
public sealed class ExtraBoardWindow
{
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

    /// Drawn: here, where the camera is now (under a name; none, the ground's not open yet); travel takes it to a place.
    public void Draw(float2 size, ExtraBoard? board, Func<string, ExtraBoardPlace>? here, Action<ExtraBoardPlace> travel)
    {
        if (!_shown || board is null || here is null)
            return;
        var width = S(380f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.22f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin("Extra Board###extraboard", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var name = ExtraBoard.Fit(_name.ToString());
            var taken = board.Find(name);
            var picked = _picked is { } was ? board.Find(was) : null;

            var button = S(90f);
            ImGui.SetNextItemWidth(width - button - S(6f));
            ImGui.InputTextWithHint("##extraname"u8, "Name"u8, _name, ImGuiInputTextFlags.None, null, IntPtr.Zero);
            ImGui.SameLine();
            ImGui.BeginDisabled(name.Length == 0 || taken is not null);
            if (ImGui.Button("Save##extra", new float2(button, 0f)))
            {
                _failed = board.Add(here(name));
                _picked = name;
                Clear();
            }

            ImGui.EndDisabled();

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            if (ImGui.BeginChild("##extralist", new float2(width, S(320f)), ImGuiChildFlags.Borders))
                foreach (var place in board.Places.ToArray())
                    if (ImGui.Selectable($"{place.Name}##{place.Name}", place == picked, ImGuiSelectableFlags.AllowDoubleClick))
                    {
                        (_picked, picked) = (place.Name, place);
                        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                            travel(place);
                    }

            ImGui.EndChild();
            ImGui.PopStyleVar();

            var third = new float2((width - S(12f)) / 3f, 0f);
            ImGui.BeginDisabled(picked is null);
            if (ImGui.Button("Travel##extra", third) && picked is not null)
                travel(picked);
            ImGui.SameLine();
            // (Another's name isn't taken; its own, written another way, is.)
            ImGui.BeginDisabled(name.Length == 0 || taken is not null && taken != picked);
            if (ImGui.Button("Rename##extra", third) && picked is not null)
            {
                _failed = board.Rename(picked, name);
                _picked = name;
                Clear();
            }

            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Delete##extra", third) && picked is not null)
            {
                _failed = board.Remove(picked);
                _picked = null;
            }

            ImGui.EndDisabled();
            if (_failed is { } why)
            {
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
                ImGui.TextColored(Stop.Float4, why);
                ImGui.PopTextWrapPos();
            }
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
    }

    private void Clear() => _name = new ImInputString(ExtraBoard.LongestName * 4 + 1, Encoding.UTF8.GetBytes(""));
}
