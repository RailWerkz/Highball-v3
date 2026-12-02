namespace RailWerkz.Core.Audio;

public enum MusicTrack
{
    None,
    Menu,
    Loading,
    Startup,
}

/// Which files in Content/Audio each track plays: every MP3 in the Music folder named after it (Music/Menu/*.mp3), in name order;
/// the loading screen's, UI/Waitring.mp3, from somewhere in it each time (not within RandomRoom of its end), faded out over 5 seconds;
/// the game starting's, UI/Startup.mp3, once from its start (the BRUTAL screen shows as long as it plays: Length).
/// A looping track runs through its files and starts again. An empty or missing folder is silence.
public static class Music
{
    /// A track's files (from Content/Audio), whether it loops, whether it starts somewhere in its first file at random, and how long
    /// it fades out over when another's played.
    public readonly record struct Track(string[] Files, bool Loop, bool RandomStart = false, float FadeOut = 1.2f);

    /// How far from its end a track starting at random can't start (seconds).
    public const double RandomRoom = 20.0;

    /// How long a track's first file plays (seconds), if it has one that reads.
    public static double? Length(MusicTrack track)
    {
        if (For(track).Files is not [var first, ..])
            return null;
        try
        {
            using var file = new NLayer.MpegFile(IO.ContentPath.Audio(first));
            return file.Duration.TotalSeconds;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static readonly Dictionary<MusicTrack, Track> Cache = [];

    /// The tracks that are one file of their own (from Content/Audio), as they play.
    private static readonly Dictionary<MusicTrack, Track> Fixed = new()
    {
        [MusicTrack.Startup] = new(["UI/Startup.mp3"], false),
        [MusicTrack.Loading] = new(["UI/Waitring.mp3"], true, RandomStart: true, FadeOut: 5f),
    };

    public static Track For(MusicTrack track)
    {
        if (track == MusicTrack.None)
            return new([], false);

        if (Cache.TryGetValue(track, out var cached))
            return cached;
        if (Fixed.TryGetValue(track, out var one))
            return Cache[track] = File.Exists(IO.ContentPath.Audio(one.Files[0])) ? one : one with { Files = [] };

        var folder = IO.ContentPath.Audio(Path.Combine("Music", track.ToString()));
        var files = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.mp3").Order(StringComparer.OrdinalIgnoreCase).Select(f => $"Music/{track}/{Path.GetFileName(f)}").ToArray()
            : [];

        return Cache[track] = new Track(files, true);
    }
}
