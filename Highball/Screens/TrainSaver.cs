using System.Xml.Linq;
using Brutal.VulkanApi;
using Highball.App;
using Highball.Sim;
using Highball.World;

namespace Highball.Screens;

/// A train put on the track and saved there (Consist Creator's Save as train: TrainFiles): taken down as it's put on, its picture taken
/// once its models are in and it's been drawn a moment, and both written in the background.
public sealed class TrainSaver : IDisposable
{
    /// How many frames it's given to be drawn before its picture's taken, and how many more the picture's waited for; and how long its
    /// models are waited for (seconds).
    private const int Drawn = 30, LongestWait = 30;
    private const double LongestRead = 20.0;

    private readonly WorldPicture _picture = new();
    private readonly JobStream _writing = new("Train", 0.05);
    private (string Route, string Name, XDocument Train, Func<double> Down)? _pending;
    private double _since;
    private int _waited;
    private volatile Tuple<string, bool>? _written;

    /// A train taken down, to be written once its picture's come (one still waiting for its own is written without). down: how far down
    /// the screen it is, asked as its picture's taken.
    public void Save(string route, string name, XDocument train, Func<double> down)
    {
        Flush();
        (_pending, _waited, _since) = ((route, name, train, down), 0, RailWerkz.Core.Time.Time.Now);
    }

    /// Once a frame (reading: a train's models still being read in): what came of the last one written, once it has been (whether it failed).
    public (string Said, bool Failed)? Settle(bool reading)
    {
        if (_pending is var (route, name, train, down) && !_writing.Busy && (_waited > 0 || !reading || RailWerkz.Core.Time.Time.Now - _since > LongestRead))
        {
            if (++_waited == Drawn)
            {
                TrainFiles.Framed(train, down());
                _picture.Want();
            }

            var picture = _waited > Drawn ? _picture.Take() : null;
            if (picture is not null || _waited >= Drawn + LongestWait)
            {
                _pending = null;
                _writing.TryRun([(new Job("Save", () =>
                {
                    var why = TrainFiles.Write(route, name, train, picture is { } taken ? WorldPicture.Png(taken) : null);
                    _written = new(why is null ? $"Train saved as {name}" : $"Train not saved: {why}", why is not null);
                }), 1)]);
            }
        }

        if (_written is not { } written)
            return null;
        _written = null;
        return (written.Item1, written.Item2);
    }

    /// After the frame's world is drawn: its picture taken, if one's wanted.
    public void Record(CommandBuffer cmd, WorldRenderer renderer, int2 size) => _picture.Record(cmd, renderer, size);

    private void Flush()
    {
        if (_pending is var (route, name, train, _))
            TrainFiles.Write(route, name, train, null);
        _pending = null;
    }

    public void Dispose()
    {
        _writing.Dispose();
        Flush();
        _picture.Dispose();
    }
}
