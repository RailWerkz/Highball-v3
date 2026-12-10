using Brutal.ImGuiApi;
using RailWerkz.Core.Audio;

namespace RailWerkz.UI;

/// The interface's sounds (the UI bank's events): Select as the pointer or cursor lands on an item, Click as one's chosen, Back going
/// back, Slider as a slider's moved, Toggle as a choice is flipped, and the typewriter's key (Tick). One press is one sound: a second
/// Click, Back or Toggle in the same frame (a window's own Toggle as a menu's item opens it, and the item's Click) isn't played.
public static class Sfx
{
    private static int _pressedFrame = -1;

    public static void Hover() => AudioEngine.Play("event:/UI/Select", 0.45f, 0.97f + Random.Shared.NextSingle() * 0.06f);
    public static void Select() => Press("event:/UI/Click", 0.55f);
    public static void Back() => Press("event:/UI/Back", 0.55f);
    public static void Slider() => AudioEngine.Play("event:/UI/Slider", 0.45f);
    public static void Toggle() => Press("event:/UI/Toggle", 0.5f);
    public static void Tick() => AudioEngine.Play("event:/UI/Tick", 0.35f, 0.9f + Random.Shared.NextSingle() * 0.2f);

    private static void Press(string sound, float volume)
    {
        var frame = ImGui.GetFrameCount();
        if (frame == _pressedFrame)
            return;
        _pressedFrame = frame;
        AudioEngine.Play(sound, volume);
    }
}
