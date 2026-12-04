using Brutal.ImGuiApi;
using Highball.Sim;
using RailWerkz.Core.Audio;
using RailWerkz.UI;
using static RailWerkz.UI.Style;

namespace Highball.Screens;

/// F6 in a game: the driven train's lead unit's horn and bell, picked from every one there is (the Horns and Bells banks), searched by
/// name; the first of each list its kind's own (Vehicle.xml Sounds). Each pick is the train's owner's command, so every player hears it
/// (as Run8 has each unit's own); Space blows it and B rings it to hear it.
public sealed class HornsWindow
{
    private bool _shown, _bells;
    private readonly ImInputString _search = new(64, ""u8);
    private IReadOnlyList<string>? _horns, _bellNames;

    public void Update()
    {
        if (ImGui.IsKeyPressed(ImGuiKey.F6, false))
        {
            _shown = !_shown;
            Sfx.Toggle();
        }
    }

    public void Draw(float2 size, Train? train, Action<Command> send)
    {
        if (!_shown || train is not { LeadUnit: >= 0 })
            return;
        var lead = train.LeadUnit;
        var car = train.Cars[lead];
        var width = S(340f);
        ImGui.SetNextWindowPos(new float2(S(40f), size.Y * 0.22f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSize(new float2(width + S(32f), 0f), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(16f), S(14f)));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new float2(S(6f), S(8f)));
        var open = _shown;
        if (ImGui.Begin($"{car.Def.Name} horn and bell###horns", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            var half = new float2((width - S(6f)) * 0.5f, 0f);
            if (Segment("Horn##horns", !_bells, half, Accent))
                _bells = false;
            ImGui.SameLine();
            if (Segment("Bell##horns", _bells, half, Accent))
                _bells = true;

            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##hornsearch"u8, "Search"u8, _search, ImGuiInputTextFlags.None, null, IntPtr.Zero);
            var search = _search.ToString().Trim();
            var names = _bells ? _bellNames ??= AudioEngine.EventNames("Bells", "event:/Bells/") : _horns ??= AudioEngine.EventNames("Horns", "event:/Horns/");
            var (chosen, own, tag) = _bells ? (car.Bell, car.Def.Sounds.Bell, Tag.Bell) : (car.Horn, car.Def.Sounds.Horn, Tag.Horn);

            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new float2(S(10f), S(10f)));
            if (ImGui.BeginChild("##hornlist", new float2(width, S(360f)), ImGuiChildFlags.Borders))
            {
                if (search.Length == 0 && ImGui.Selectable($"{own} (its own)##own", chosen.Length == 0))
                    send(new TagCommand(train.Id, lead, tag, ""));
                foreach (var name in names)
                {
                    if (search.Length > 0 && !name.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ImGui.Selectable($"{name}##{name}", chosen == name))
                        send(new TagCommand(train.Id, lead, tag, name));
                }
            }

            ImGui.EndChild();
            ImGui.PopStyleVar();
        }

        ImGui.End();
        ImGui.PopStyleVar(2);
        _shown = open;
    }
}
