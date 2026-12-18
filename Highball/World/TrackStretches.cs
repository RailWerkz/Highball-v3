namespace Highball.World;

/// A stretch of track between two places on it (a spot's, a yard track's ends: LineData's): the track walked straight on from one to
/// the other, how long it is, and a yard track's clear length between the fouling points at its ends.
public static class TrackStretches
{
    /// How far apart two tracks' centres must be for cars on them to clear each other (metres: 13 ft, the clearance point's).
    public const double Clearance = 3.9624;

    /// How far along the track the second place is looked for from the first, at most (metres).
    private const double Reach = 5000.0;

    /// How far apart the clear length's looked at (metres), and how far down a track that meets the stretch it's followed (metres).
    private const double Step = 0.5, MeetingReach = 120.0;

    /// The track from one place to another, walked straight on from the first (either way) till it reaches the second: its pieces in
    /// order (each the part walked), the segments they're on, and how long it is; none where either place isn't on loaded track, or
    /// the second isn't reached from the first.
    public static (List<TrackPart> Parts, HashSet<TrackSegment> Segments, double Length)? Between(TrackNetwork track, (double X, double Z) from, (double X, double Z) to)
    {
        if (track.SegmentsNear(from, LineData.OnTrack).MinBy(s => s.Part.DistanceTo(from)) is not { } start || start.Part.DistanceTo(from) > LineData.OnTrack)
            return null;
        var t = start.Part.NearestShare(from);
        foreach (var forward in (ReadOnlySpan<bool>)[true, false])
        {
            var (parts, segments, walked) = (new List<TrackPart>(), new HashSet<TrackSegment>(), 0.0);
            foreach (var (segment, part) in TrackNetwork.Walk(start, t, forward))
            {
                segments.Add(segment);
                if (part.DistanceTo(to) < LineData.OnTrack)
                {
                    var share = part.NearestShare(to);
                    if (share > 1e-6)
                        parts.Add(part.Between(0.0, share));
                    return (parts, segments, walked + share * part.Length);
                }

                parts.Add(part);
                walked += part.Length;
                if (walked > Reach)
                    break;
            }
        }

        return null;
    }

    /// A stretch's length along the track (metres); none, where it isn't on loaded track.
    public static double? LengthOf(TrackNetwork track, (double X, double Z) from, (double X, double Z) to) => Between(track, from, to)?.Length;

    /// A yard track's clear length (metres): its own where set, else its length between the fouling points at its ends, where every
    /// track that meets it (a turnout's other leg, off a node on it) has drawn Clearance away from it; none where it isn't on loaded
    /// track.
    public static double? ClearLength(TrackNetwork track, YardTrack yard)
    {
        if (yard.Clear is { } set)
            return set;
        if (Between(track, yard.From, yard.To) is not var (parts, segments, length))
            return null;

        // (The tracks that meet it: every other segment off a node of its own, followed on away from it as far as it matters.)
        var meeting = new List<TrackPart>();
        foreach (var segment in segments)
            foreach (var node in (ReadOnlySpan<TrackNode>)[segment.From, segment.To])
                foreach (var other in node.Segments)
                {
                    if (segments.Contains(other))
                        continue;
                    var walked = 0.0;
                    foreach (var (_, part) in TrackNetwork.Walk(other, other.From == node ? 0.0 : 1.0, other.From == node))
                    {
                        meeting.Add(part);
                        walked += part.Length;
                        if (walked > MeetingReach)
                            break;
                    }
                }

        if (meeting.Count == 0)
            return length;

        bool Fouled(double along)
        {
            var at = PlaceOn(parts, along);
            foreach (var part in meeting)
                if (part.DistanceTo(at) < Clearance)
                    return true;
            return false;
        }

        var near = 0.0;
        while (near < length && Fouled(near))
            near += Step;
        var far = length;
        while (far > near && Fouled(far))
            far -= Step;
        return Math.Max(far - near, 0.0);
    }

    /// The place so far along a stretch's parts.
    private static (double X, double Z) PlaceOn(List<TrackPart> parts, double along)
    {
        foreach (var part in parts)
        {
            if (along <= part.Length || part == parts[^1])
                return part.At(part.Length > 1e-9 ? Math.Clamp(along / part.Length, 0.0, 1.0) : 0.0);
            along -= part.Length;
        }

        return parts.Count > 0 ? parts[^1].To : (0.0, 0.0);
    }

    /// How long a car's taken as, where nothing better's known (metres: 60 ft).
    public const double UsualCar = 18.288;
}
