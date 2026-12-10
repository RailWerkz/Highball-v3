using RailWerkz.Core.Settings;

namespace Highball.Options;

/// Where a setting's offered: in a game's menu bar, the editor's, and the main menu's Settings.
[Flags]
public enum Where
{
    Game = 1,
    Editor = 2,
    Front = 4,
    All = Game | Editor | Front,
}

/// The menu (and the main menu's Settings tab) a setting's under.
public enum Page { General, Display, Graphics, Physics, View, Audio, Weather }

/// One setting, described once (SettingList) and drawn by each place that shows it: the main menu's Settings (as a Menu row) and the
/// menu bar (as an ImGui widget). Each reads and writes the Settings it's given, so the main menu's draft and the live settings are
/// changed alike. Its value's words are as they'd be read (the main menu writes them in capitals).
public abstract class Setting
{
    public required string Label { get; init; }
    public required Page Page { get; init; }

    /// The heading it's under on its page (none: at the top, before any heading).
    public string Group { get; init; } = "";

    public Where Where { get; init; } = Where.All;

    /// Whether it can be changed now (as the others are set).
    public Func<Settings, bool>? Enabled { get; init; }

    /// Whether it's offered at all on this machine (frame generation where the GPU runs it).
    public Func<bool>? Offered { get; init; }

    /// The host's in a joined game: shown there, not changed.
    public bool Hosted { get; init; }

    /// Put into effect only once Apply's pressed (the window's mode, monitor, resolution and refresh rate), not as it changes.
    public bool Confirmed { get; init; }

    /// What has to happen once it's changed in the live settings, beyond its being read where it's used (the accent's colour, the
    /// interface's motion).
    public Action? Applied { get; init; }

    public bool IsEnabled(Settings s) => Enabled?.Invoke(s) ?? true;
    public bool IsOffered => Offered?.Invoke() ?? true;

    /// Its value, as it reads.
    public abstract string Shown(Settings s);

    /// Stepped one way or the other (left or right on the main menu's row).
    public abstract void Step(Settings s, int direction);

    /// How far along its range it is (0 to 1), where it's a range.
    public virtual float? Meter(Settings s) => null;
}

/// On or off.
public sealed class Toggle : Setting
{
    public required Func<Settings, bool> Get { get; init; }
    public required Action<Settings, bool> Set { get; init; }

    public override string Shown(Settings s) => Get(s) ? "On" : "Off";
    public override void Step(Settings s, int direction) => Set(s, !Get(s));
}

/// One of a list, held as its place in it.
public sealed class Choice : Setting
{
    public required Func<Settings, string[]> Names { get; init; }
    public required Func<Settings, int> Get { get; init; }
    public required Action<Settings, int> Set { get; init; }

    /// Stepped past either end, round to the other (else it stops there).
    public bool Wrap { get; init; }

    /// Whether a place in the list can be picked, on this machine (an anti-aliasing the GPU runs) or as the others are set (what can
    /// fall at the temperature set); stepping passes those that can't.
    public Func<Settings, int, bool>? Allowed { get; init; }

    /// Its value's words made from its name (the tree distance with how far that reaches).
    public Func<Settings, string, string>? Words { get; init; }

    public bool IsAllowed(Settings s, int at) => Allowed?.Invoke(s, at) ?? true;

    public override string Shown(Settings s)
    {
        var names = Names(s);
        var name = names.Length == 0 ? "" : names[Math.Clamp(Get(s), 0, names.Length - 1)];
        return Words is null ? name : Words(s, name);
    }

    public override void Step(Settings s, int direction)
    {
        var count = Names(s).Length;
        if (count == 0)
            return;
        var at = Math.Clamp(Get(s), 0, count - 1);
        for (var tried = 0; tried < count; tried++)
        {
            var next = at + direction;
            if (Wrap)
                next = (next + count) % count;
            else if (next < 0 || next >= count)
                return;
            at = next;
            if (IsAllowed(s, at))
            {
                Set(s, at);
                return;
            }
        }
    }
}

/// A number between two, a step at a time on the main menu's row and slid smoothly in the menu bar (snapped to its steps).
public sealed class Range : Setting
{
    public required Func<Settings, float> Get { get; init; }
    public required Action<Settings, float> Set { get; init; }
    public required float Min { get; init; }
    public required float Max { get; init; }

    /// How far one step moves it.
    public required float Increment { get; init; }

    /// Its value as it reads.
    public required Func<Settings, float, string> Words { get; init; }

    /// Stepped past either end, round to the other (the time of day, the wind's direction).
    public bool Wrap { get; init; }

    /// Its own stepping, where it isn't an even increment (the view distance a whole mile or kilometre at a time, as Units has it).
    public Func<Settings, float, int, float>? Stepper { get; init; }

    public override string Shown(Settings s) => Words(s, Get(s));

    public override void Step(Settings s, int direction) => Set(s, Stepper?.Invoke(s, Get(s), direction) ?? Snap(Get(s) + direction * Increment));

    /// A value kept on its steps and within its range (round, where it wraps).
    public float Snap(float value)
    {
        var stepped = MathF.Round((value - Min) / Increment) * Increment + Min;
        if (Wrap)
        {
            var span = Max - Min;
            return ((stepped - Min) % span + span) % span + Min;
        }

        return Math.Clamp(stepped, Min, Max);
    }

    public override float? Meter(Settings s) => Max <= Min ? 0f : Math.Clamp((Get(s) - Min) / (Max - Min), 0f, 1f);
}
