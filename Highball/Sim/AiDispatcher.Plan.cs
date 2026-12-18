namespace Highball.Sim;

/// The AI dispatcher's planning, on a background job from a copy of what it needs (no railway read): what each train may run over.
///
/// Each train keeps what it had reserved that's still under it or ahead, and everything it's lined over already. Then, highest priority
/// first, it's given more, a stretch at a time: on from where its reservation ends over the sections to the next passing place, and one
/// of that place's tracks it fits (standing there clear, the track that's that track's alone held for it alone). Nothing's given that
/// another train has reserved the other way, or where another stands. So two trains never head into the same single track towards each
/// other, and each always has somewhere ahead to stand clear: none's locked up by another. Which of a passing place's tracks: the way's
/// own first, but a siding first where a higher priority train's to meet it there or catch it up. And standing at a passing place, a
/// train isn't let on where a higher priority one would get to the far end of the single track before it's clear of it, or catch it up
/// before the next. Trains it isn't dispatching (a player's, nobody's, or an AI crew's done) hold the track they're on the way they face
/// or run, so none's sent towards one across it (one may follow up behind it, as the signals let it); what each train was held by is kept
/// (Blocked), for the board.
public sealed partial class AiDispatcher
{
    /// How much longer than a train a passing place's track must be for it to stand there clear (metres), and the slowest it's reckoned to
    /// run at in reckoning when it gets anywhere (metres a second).
    private const double FitMargin = 200.0, SlowestReckoned = 12.0;

    internal readonly record struct Hold(bool Forward, bool Standing);

    /// A section as the planner sees it: the signal it's entered at, its track, how long, how far ahead of the train it starts, and its
    /// tracks if it's a passing place (the way's own first).
    internal sealed record SectionView(int Entry, (int Id, bool Forward)[] Track, double Length, double At, AltView[]? Alts);

    /// One of a passing place's tracks: the signal at its far end, its track, its own track (no other of them runs over), how long.
    internal sealed record AltView(int Exit, (int Id, bool Forward)[] Track, int[] Own, double Length);

    /// A train as the planner sees it: its priority (1 the highest), length, speed, the track under it and on to its first signal, its
    /// way's sections, how many of them it's lined over already, and the last it may be lined to.
    internal sealed record TrainView(int Id, int Priority, double Length, double Speed, (int Id, bool Forward)[] Under, SectionView[] Sections,
        int Lined, int Reach);

    /// What held a train from more: the train (its id) whose track it is, or that it waits for (Yield).
    internal readonly record struct Blocker(int By, bool Yield);

    private sealed record Planned(Dictionary<int, Dictionary<int, Hold>> Held, Dictionary<int, Dictionary<int, int>> Choices, Dictionary<int, Blocker> Blocked);

    private static Planned Plan(List<TrainView> trains, List<(int Id, (int Id, bool Forward)[] Under)> others, Dictionary<int, Dictionary<int, Hold>> held,
        Dictionary<int, Dictionary<int, int>> choices)
    {
        var mine = new Dictionary<int, Dictionary<int, Hold>>();
        foreach (var (id, under) in others)
            mine[id] = under.ToDictionary(u => u.Id, u => new Hold(u.Forward, false));
        var chosen = new Dictionary<int, Dictionary<int, int>>();
        foreach (var t in trains)
        {
            var ahead = t.Under.Select(u => u.Id).Concat(t.Sections.SelectMany(s => s.Track.Select(x => x.Id))).ToHashSet();
            var m = new Dictionary<int, Hold>();
            foreach (var (id, hold) in held.GetValueOrDefault(t.Id) ?? [])
                if (ahead.Contains(id))
                    m[id] = hold;
            foreach (var (id, forward) in t.Under)
                m[id] = new Hold(forward, m.TryGetValue(id, out var h) && h.Standing);
            for (var k = 0; k < t.Lined; k++)
                foreach (var (id, forward) in t.Sections[k].Track)
                    m.TryAdd(id, new Hold(forward, false));
            mine[t.Id] = m;
            var entries = t.Sections.Select(s => s.Entry).ToHashSet();
            chosen[t.Id] = (choices.GetValueOrDefault(t.Id) ?? []).Where(c => entries.Contains(c.Key)).ToDictionary();
        }

        var blocked = new Dictionary<int, Blocker>();
        foreach (var t in trains.OrderBy(t => t.Priority).ThenBy(t => t.Id))
            if (Extend(t, trains, mine, chosen[t.Id]) is { } by)
                blocked[t.Id] = by;
        return new Planned(mine, chosen, blocked);
    }

    /// More given to a train, a stretch at a time, as far as its reach; what held it from more, if anything did.
    private static Blocker? Extend(TrainView t, List<TrainView> trains, Dictionary<int, Dictionary<int, Hold>> mine, Dictionary<int, int> chosen)
    {
        var m = mine[t.Id];
        var sections = t.Sections;
        var k = Array.FindIndex(sections, s => !Array.TrueForAll(s.Track, x => m.ContainsKey(x.Id)));
        // (A passing place it fits no track of is run through, on a free one: given only with the rest on to where it can stand.)
        var pending = new List<(int Id, bool Forward)>();
        var through = new List<(int Entry, int Exit)>();
        while (k >= 0 && k < sections.Length && (k <= t.Reach || pending.Count > 0))
        {
            var p = Array.FindIndex(sections, k, s => s.Alts is not null);
            var stretch = sections[k..(p < 0 ? sections.Length : p)].SelectMany(s => s.Track).ToArray();
            if (pending.Count == 0 && stretch.Length > 0 && m.Values.Any(h => h.Standing) && Yields(t, trains, m, k, p) is >= 0 and var yield)
                return new Blocker(yield, true);
            pending.AddRange(stretch);
            if (p < 0)
            {
                if (Conflicts(t, mine, [.. pending], []) is >= 0 and var by)
                    return new Blocker(by, false);
                Give(m, pending, through, chosen);
                return null;
            }

            var place = sections[p];
            AltView? taken = null;
            foreach (var alt in Order(t, trains, p))
                if (alt.Length - FitMargin >= t.Length && Conflicts(t, mine, [.. pending, .. alt.Track], alt.Own) < 0)
                {
                    taken = alt;
                    break;
                }

            if (taken is null)
            {
                var run = place.Alts!.FirstOrDefault(a => Conflicts(t, mine, [.. pending, .. a.Track], []) < 0);
                if (run is null)
                    return new Blocker(place.Alts!.Select(a => Conflicts(t, mine, [.. pending, .. a.Track], [])).FirstOrDefault(c => c >= 0, -1), false);
                pending.AddRange(run.Track);
                through.Add((place.Entry, run.Exit));
                k = p + 1;
                continue;
            }

            foreach (var id in m.Where(x => x.Value.Standing).Select(x => x.Key).ToList())
                m[id] = m[id] with { Standing = false };
            Give(m, pending, through, chosen);
            Reserve(m, taken.Track, taken.Own);
            chosen[place.Entry] = taken.Exit;
            // (Off the way: the way's found again from that track first.)
            if (taken != place.Alts![0] || through.Count > 0)
                return null;
            k = p + 1;
        }

        return null;
    }

    /// What's been found free given to a train: track run over, and the tracks it runs through passing places on.
    private static void Give(Dictionary<int, Hold> m, List<(int Id, bool Forward)> track, List<(int Entry, int Exit)> through, Dictionary<int, int> chosen)
    {
        Reserve(m, [.. track], []);
        foreach (var (entry, exit) in through)
            chosen[entry] = exit;
        track.Clear();
    }

    private static void Reserve(Dictionary<int, Hold> m, (int Id, bool Forward)[] track, int[] own)
    {
        foreach (var (id, forward) in track)
            m[id] = new Hold(forward, own.Contains(id));
    }

    /// Which other train (its id) has any of a stretch reserved the other way, or stands on it; -1, none.
    private static int Conflicts(TrainView t, Dictionary<int, Dictionary<int, Hold>> mine, (int Id, bool Forward)[] track, int[] own)
    {
        foreach (var (train, held) in mine)
        {
            if (train == t.Id)
                continue;
            foreach (var (id, forward) in track)
                if (held.TryGetValue(id, out var h) && (h.Forward != forward || h.Standing))
                    return train;
            foreach (var id in own)
                if (held.TryGetValue(id, out var h) && h.Standing)
                    return train;
        }

        return -1;
    }

    /// A passing place's tracks in the order a train's to try them: a siding first where a higher priority train meets it there or will
    /// catch it up before it's through the single track after it, or one coming the other way fits none of the sidings.
    private static IEnumerable<AltView> Order(TrainView t, List<TrainView> trains, int p)
    {
        var place = t.Sections[p];
        var alts = place.Alts!;
        var next = Array.FindIndex(t.Sections, p + 1, s => s.Alts is not null);
        var clear = ((next < 0 ? t.Sections[^1].At + t.Sections[^1].Length : t.Sections[next].At) + t.Length) / Reckoned(t);
        var track = Ways(alts.SelectMany(a => a.Track));
        var siding = trains.Any(o => o.Id != t.Id && (o.Priority < t.Priority
                                                      && (Meets(o, track) is not null || Behind(o, place.Entry) is { } at && at / Reckoned(o) < clear)
                                                      || Meets(o, track) is not null && !alts.Skip(1).Any(a => a.Length - FitMargin >= o.Length)));
        return siding ? [.. alts.Skip(1), alts[0]] : alts;
    }

    /// Standing at a passing place: whether a train's to wait there for a higher priority one, which would get to the far end of the single
    /// track on before it's clear of it, or would catch it up before the next passing place: that train's id; -1, none.
    private static int Yields(TrainView t, List<TrainView> trains, Dictionary<int, Hold> m, int k, int p)
    {
        var end = p < 0 ? t.Sections.Length : p;
        var track = Ways(t.Sections[k..end].SelectMany(s => s.Track));
        var last = t.Sections[end - 1];
        var clear = (last.At + last.Length + t.Length) / Reckoned(t);
        var standing = m.Where(h => h.Value.Standing).Select(h => h.Key).ToHashSet();
        foreach (var o in trains)
        {
            if (o.Id == t.Id || o.Priority >= t.Priority)
                continue;
            if (Meets(o, track) is { } at && at / Reckoned(o) < clear)
                return o.Id;
            // (Coming up behind on the same track, by another track than where this one stands.)
            if (Follows(o, track) is { } behind && behind / Reckoned(o) < clear && !o.Sections.Any(s => s.Track.Any(x => standing.Contains(x.Id))))
                return o.Id;
        }

        return -1;
    }

    /// How far ahead of a train its way first runs over any of some track the same way (none, it doesn't; not counting under it).
    private static double? Follows(TrainView o, Dictionary<int, bool> track)
    {
        foreach (var s in o.Sections)
            if (s.Track.Any(x => track.TryGetValue(x.Id, out var f) && f == x.Forward))
                return s.At;
        return null;
    }

    /// How far ahead of a train its way first runs over any of some track the other way to it (0: it's on it); none, it doesn't.
    private static double? Meets(TrainView o, Dictionary<int, bool> track)
    {
        if (o.Under.Any(u => track.TryGetValue(u.Id, out var f) && f != u.Forward))
            return 0.0;
        foreach (var s in o.Sections)
            if (s.Track.Any(x => track.TryGetValue(x.Id, out var f) && f != x.Forward))
                return s.At;
        return null;
    }

    /// How far a train is from a passing place it's coming up to behind another (its way enters it at the same signal); none, it isn't.
    private static double? Behind(TrainView o, int entry) => o.Sections.FirstOrDefault(s => s.Entry == entry)?.At;

    /// Which way track's run over, by segment (the first way it's run, where it's run twice).
    private static Dictionary<int, bool> Ways(IEnumerable<(int Id, bool Forward)> track)
    {
        var ways = new Dictionary<int, bool>();
        foreach (var (id, forward) in track)
            ways.TryAdd(id, forward);
        return ways;
    }

    private static double Reckoned(TrainView t) => Math.Max(t.Speed, SlowestReckoned);
}
