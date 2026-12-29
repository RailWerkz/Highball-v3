using System.Globalization;
using System.Text;
using Highball.World;
using RailWerkz.Core.Logging;

namespace Highball.Editor;

/// The editor's own messages: what each change did, what was undone and redone, what a tool refused and why. Shown in the Console
/// (its Editor view), the latest on the status line for a while; written to the log as well. The same message said again straight
/// after is counted on the one line, not repeated.
public sealed partial class EditorScreen
{
    /// A message: when it was said, how it's said (Info, Warn, Error), what, and how many times running.
    private sealed class Message(DateTime at, Log.Level level, string text)
    {
        public DateTime At { get; set; } = at;
        public Log.Level Level { get; } = level;
        public string Text { get; } = text;
        public int Count { get; set; } = 1;
    }

    private const int MessagesKept = 1000;

    /// How long the latest message stays on the status line, seconds.
    private const double StatusMessageSeconds = 10.0;

    private readonly List<Message> _messages = [];

    /// A message said: to the Console and the status line, and the log.
    private void Say(string text, Log.Level level = Log.Level.Info)
    {
        if (_messages.Count > 0 && _messages[^1] is { } last && last.Text == text && last.Level == level)
        {
            last.Count++;
            last.At = DateTime.Now;
        }
        else
        {
            _messages.Add(new Message(DateTime.Now, level, text));
            if (_messages.Count > MessagesKept)
                _messages.RemoveRange(0, _messages.Count - MessagesKept);
        }

        var logged = "Editor: " + text;
        switch (level)
        {
            case Log.Level.Warn: Log.Warn(logged); break;
            case Log.Level.Error: Log.Error(logged); break;
            default: Log.Info(logged); break;
        }
    }

    /// The latest message, while it's new enough to be on the status line.
    private Message? StatusMessage =>
        _messages.Count > 0 && (DateTime.Now - _messages[^1].At).TotalSeconds < StatusMessageSeconds ? _messages[^1] : null;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// What an undo step changed, in a few words ("3 track segments added, 1 removed, 2 nodes moved").
    private static string Summary(EditStep step)
    {
        var parts = new List<string>();
        void Count(int n, string what)
        {
            if (n > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{n} {what}"));
        }

        if (step.Change is { } t)
        {
            Count(t.Added.Count, t.Added.Count == 1 ? "track segment added" : "track segments added");
            Count(t.Removed.Count, t.Removed.Count == 1 ? "track segment removed" : "track segments removed");
            Count(t.Moved.Count, t.Moved.Count == 1 ? "node moved" : "nodes moved");
            Count(t.AddedJunctions.Count, t.AddedJunctions.Count == 1 ? "junction added" : "junctions added");
            Count(t.RemovedJunctions.Count, t.RemovedJunctions.Count == 1 ? "junction removed" : "junctions removed");
            Count(t.AddedSignals.Count, t.AddedSignals.Count == 1 ? "signal added" : "signals added");
            Count(t.RemovedSignals.Count, t.RemovedSignals.Count == 1 ? "signal removed" : "signals removed");
            Count(t.AddedObjects.Count, t.AddedObjects.Count == 1 ? "object added" : "objects added");
            Count(t.RemovedObjects.Count, t.RemovedObjects.Count == 1 ? "object removed" : "objects removed");
            Count(t.Joints.Count, t.Joints.Count == 1 ? "joint changed" : "joints changed");
            Count(t.Holds.Count, t.Holds.Count == 1 ? "height held or let go" : "heights held or let go");
            Count(t.BufferStops.Count, t.BufferStops.Count == 1 ? "buffer stop set" : "buffer stops set");
            Count(t.Speeds.Count, t.Speeds.Count == 1 ? "speed limit set" : "speed limits set");
            Count(t.Names.Count, t.Names.Count == 1 ? "name set" : "names set");
            Count(t.RuleSets.Count, t.RuleSets.Count == 1 ? "rule set set" : "rule sets set");
            Count(t.Types.Count, t.Types.Count == 1 ? "track type set" : "track types set");
            Count(t.Rides.Count, t.Rides.Count == 1 ? "ride or look set" : "rides or looks set");
            Count(t.Pavings.Count, t.Pavings.Count == 1 ? "paving set" : "pavings set");
        }

        if (step.Outlines is { } o)
        {
            Count(o.Added.Count, o.Added.Count == 1 ? "bridge outline added" : "bridge outlines added");
            Count(o.Removed.Count, o.Removed.Count == 1 ? "bridge outline removed" : "bridge outlines removed");
            Count(o.Changed.Count, o.Changed.Count == 1 ? "bridge outline changed" : "bridge outlines changed");
        }

        if (step.Walls is { } w)
        {
            Count(w.Added.Count, w.Added.Count == 1 ? "retaining wall added" : "retaining walls added");
            Count(w.Removed.Count, w.Removed.Count == 1 ? "retaining wall removed" : "retaining walls removed");
            Count(w.Changed.Count, w.Changed.Count == 1 ? "retaining wall changed" : "retaining walls changed");
        }

        if (step.Fences is { } f)
        {
            Count(f.Added.Count, f.Added.Count == 1 ? "fence added" : "fences added");
            Count(f.Removed.Count, f.Removed.Count == 1 ? "fence removed" : "fences removed");
            Count(f.Changed.Count, f.Changed.Count == 1 ? "fence changed" : "fences changed");
        }

        if (step.Roads is { } r)
        {
            Count(r.Added.Count, r.Added.Count == 1 ? "road segment added" : "road segments added");
            Count(r.Removed.Count, r.Removed.Count == 1 ? "road segment removed" : "road segments removed");
            Count(r.Moved.Count, r.Moved.Count == 1 ? "road node moved" : "road nodes moved");
            Count(r.Changed.Count, r.Changed.Count == 1 ? "road changed" : "roads changed");
            Count(r.Railed.Count, r.Railed.Count == 1 ? "guard rail changed" : "guard rails changed");
            Count(r.AddedAreas.Count, r.AddedAreas.Count == 1 ? "surface added" : "surfaces added");
            Count(r.RemovedAreas.Count, r.RemovedAreas.Count == 1 ? "surface removed" : "surfaces removed");
            Count(r.ChangedAreas.Count, r.ChangedAreas.Count == 1 ? "surface changed" : "surfaces changed");
        }

        if (step.Stroke is not null)
            parts.Add("terrain brushed");
        if (step.Board is not null)
            parts.Add("dispatching board changed");
        if (step.Subdivisions is not null)
            parts.Add("subdivisions changed");
        if (step.Lines is not null)
            parts.Add("line data changed");
        if (step.Discarded is not null)
            parts.Add("track being laid let go");
        if (parts.Count == 0)
            return "a change";
        var text = new StringBuilder(parts[0]);
        for (var k = 1; k < parts.Count; k++)
            text.Append(", ").Append(parts[k]);
        return text.ToString();
    }
}
