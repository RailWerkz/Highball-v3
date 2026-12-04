using RailWerkz.Core.Audio;

namespace RailWerkz.UI;

/// The interface's sounds (the UI bank's events): Select as the pointer or cursor lands on an item, Click as one's chosen, Back going
/// back, Slider as a slider's moved, Toggle as a choice is flipped, and the typewriter's key (Tick).
public static class Sfx
{
    public static void Hover() => AudioEngine.Play("event:/UI/Select", 0.45f, 0.97f + Random.Shared.NextSingle() * 0.06f);
    public static void Select() => AudioEngine.Play("event:/UI/Click", 0.55f);
    public static void Back() => AudioEngine.Play("event:/UI/Back", 0.55f);
    public static void Slider() => AudioEngine.Play("event:/UI/Slider", 0.45f);
    public static void Toggle() => AudioEngine.Play("event:/UI/Toggle", 0.5f);
    public static void Tick() => AudioEngine.Play("event:/UI/Tick", 0.35f, 0.9f + Random.Shared.NextSingle() * 0.2f);
}
