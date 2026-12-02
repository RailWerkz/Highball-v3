using RailWerkz.Core.Audio;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace RailWerkz.UI;

/// The interface's sounds, from Content/Audio/UI (read at startup): Select as the pointer or cursor lands on an item, Click as one's
/// chosen, Back going back, Slider as a slider's moved, Toggle as a choice is flipped; and the typewriter's key (SoundForge).
public static class Sfx
{
    public static void Register()
    {
        foreach (var (key, file) in (ReadOnlySpan<(string, string)>)[("ui.hover", "Select"), ("ui.confirm", "Click"), ("ui.dismiss", "Back"),
                     ("ui.slider", "Slider"), ("ui.toggle", "Toggle")])
        {
            var path = ContentPath.Get(Path.Combine("Audio", "UI", file + ".ogg"));
            try
            {
                AudioEngine.Add(key, Sound.FromOgg(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Log.Warn($"Couldn't read the interface sound {file}.ogg: {e.Message}");
            }
        }

        AudioEngine.Add("ui.tick", SoundForge.Tick());
    }

    public static void Hover() => AudioEngine.Play("ui.hover", AudioCategory.Interface, 0.45f, 0.97f + Random.Shared.NextSingle() * 0.06f);
    public static void Select() => AudioEngine.Play("ui.confirm", AudioCategory.Interface, 0.55f);
    public static void Back() => AudioEngine.Play("ui.dismiss", AudioCategory.Interface, 0.55f);
    public static void Slider() => AudioEngine.Play("ui.slider", AudioCategory.Interface, 0.45f);
    public static void Toggle() => AudioEngine.Play("ui.toggle", AudioCategory.Interface, 0.5f);
    public static void Tick() => AudioEngine.Play("ui.tick", AudioCategory.Interface, 0.35f, 0.9f + Random.Shared.NextSingle() * 0.2f);
}
