namespace RailWerkz.Core.Audio;

public enum MusicTrack
{
    None,
    Menu,
    Loading,
    Startup,

    /// A paused game's: the menus' music, played as a track of its own so going from the menus to a paused game starts it afresh.
    Paused,
}

/// Which event each track plays (in the Music bank, built from our FMOD project): the game starting's once from its start (the logos
/// show as long as it plays: Length); the loading screen's looping, from somewhere in it each time (not within RandomRoom of its end),
/// faded in over 2 seconds and out over 5; the menus' (a paused game's too: Paused), played over and over, each time Crossfade seconds
/// before its end crossfaded into itself from its start. Every track but the game starting's fades in. A track whose event isn't there is silence.
public static class Music
{
    /// A track's event, whether it starts somewhere in it at random, how long it fades in over as it starts (none: at once), and how
    /// long it fades out over when another's played.
    public readonly record struct Track(string? Event, bool RandomStart = false, float FadeIn = 2f, float FadeOut = 1.2f, float Crossfade = 0f);

    /// How far from its end a track starting at random can't start (seconds).
    public const double RandomRoom = 20.0;

    public static Track For(MusicTrack track) => track switch
    {
        MusicTrack.Startup => new("event:/Music/Startup", FadeIn: 0f),
        MusicTrack.Loading => new("event:/Music/Loading", RandomStart: true, FadeOut: 5f),
        MusicTrack.Menu or MusicTrack.Paused => new("event:/Music/Menu", FadeIn: 3f, FadeOut: 2.5f, Crossfade: 8f),
        _ => new(null),
    };

    /// How long a track plays (seconds), if it's there.
    public static double? Length(MusicTrack track) => For(track).Event is { } path ? AudioEngine.Length(path) : null;
}
