using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;

namespace Highball.World;

/// Which trains a speed range is for, by the way they go along it: both ways, or only from its From to its To (Forward), or only from
/// its To to its From (Backward).
public enum LineWay { Both, Forward, Backward }

/// A permanent speed range on a line: from one place on the track to another (anchored by place, so it lasts through edits to the
/// track), a limit for passenger trains and one for freight (either may be none: no limit for that class), the way it's for, and a
/// note. A train's limit is the lowest of the track's own (its segments' SpeedLimit) and every range over it that's for its class and
/// way: so the track's limit is the fastest any train goes, and a range brings a class or a direction down from it.
public sealed record SpeedRange(int Id, string Line, (double X, double Z) From, (double X, double Z) To, double? Passenger, double? Freight,
    LineWay Way = LineWay.Both, string Note = "")
{
    public double? For(bool passenger) => passenger ? Passenger : Freight;
}

/// A milepost on a line at a place on its track: the milepost there. With Ahead, an equation: Mile is the milepost coming from behind
/// (Back), Ahead the milepost going on (MP 99.8 Back = MP 100.0 Ahead).
public sealed record MileAnchor(int Id, string Line, double X, double Z, double Mile, double? Ahead = null);

public enum LocationKind { Station, Siding, ControlPoint, OsPoint, Yard, Industry }

/// A named stretch of a line's track: from a place to a place (the same place, for a point: an OS point), what it is, and its name.
public sealed record LineLocation(int Id, LocationKind Kind, string Name, string Line, (double X, double Z) From, (double X, double Z) To);

/// A defect detector at a place on a line's track: the track it's on (its number, as the radio says it), whether it reads cars' tags
/// (AEI), what it checks, and what it says on the radio (its talk: "CSX equipment defect detector, milepost {mp}, track {track}").
public sealed record Detector(int Id, string Line, double X, double Z, string Track = "1", bool Aei = false, bool HotBox = true, bool Dragging = true,
    bool HighWide = false, string Talk = "");

/// What the editor knows of a route's lines that the track doesn't carry: permanent speed ranges, milepost anchors (and equations),
/// named locations, defect detectors, each line's interlocking limit, and which signals, joints and signs were made by the editor (by
/// Signal a subdivision, or from the mileposts), so they can be taken away again together. In Board/Lines.xml in the route's folder:
/// read whole, written whole when it changes (a route has hundreds of these, not millions).
public sealed class LineData
{
    public List<SpeedRange> Ranges { get; private set; } = [];
    public List<MileAnchor> Anchors { get; private set; } = [];
    public List<LineLocation> Locations { get; private set; } = [];
    public List<Detector> Detectors { get; private set; } = [];

    /// Each line's interlocking limit (metres): junctions closer than it are one control point. 600 ft unless set.
    public Dictionary<string, double> Interlocking { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    /// What the editor made by itself, by line: signals and joints (Signal a subdivision), and milepost signs (from the anchors).
    public Dictionary<string, HashSet<int>> AutoSignals { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<int>> AutoJoints { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<int>> AutoSigns { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public int NextId { get; set; } = 1;

    /// 600 ft, in metres.
    public const double DefaultInterlocking = 182.88;

    public double InterlockingOf(string line) => Interlocking.TryGetValue(line, out var limit) ? limit : DefaultInterlocking;

    public static HashSet<int> Of(Dictionary<string, HashSet<int>> table, string line) =>
        table.TryGetValue(line, out var set) ? set : table[line] = [];

    public LineData Copy()
    {
        static Dictionary<string, HashSet<int>> Sets(Dictionary<string, HashSet<int>> table) =>
            new(table.Select(p => KeyValuePair.Create(p.Key, new HashSet<int>(p.Value))), StringComparer.OrdinalIgnoreCase);
        return new LineData
        {
            Ranges = [.. Ranges], Anchors = [.. Anchors], Locations = [.. Locations], Detectors = [.. Detectors],
            Interlocking = new(Interlocking, StringComparer.OrdinalIgnoreCase),
            AutoSignals = Sets(AutoSignals), AutoJoints = Sets(AutoJoints), AutoSigns = Sets(AutoSigns), NextId = NextId,
        };
    }

    /// Every line anything here is on.
    public IEnumerable<string> Lines() =>
        Ranges.Select(r => r.Line).Concat(Anchors.Select(a => a.Line)).Concat(Locations.Select(l => l.Line)).Concat(Detectors.Select(d => d.Line))
            .Concat(Interlocking.Keys).Concat(AutoSignals.Keys).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string FileOf(string routeFolder) => Path.Combine(routeFolder, "Board", "Lines.xml");

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    public static LineData Load(string routeFolder)
    {
        var data = new LineData();
        var file = FileOf(routeFolder);
        if (!File.Exists(file))
            return data;
        try
        {
            var root = XDocument.Load(file).Root!;
            static double D(XElement e, string name) => double.Parse((string)e.Attribute(name)!, C);
            static double? N(XElement e, string name) => (string?)e.Attribute(name) is { Length: > 0 } v ? double.Parse(v, C) : null;
            static string S(XElement e, string name) => (string?)e.Attribute(name) ?? "";
            static (double, double) P(XElement e, string name)
            {
                var v = S(e, name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => double.Parse(t, C)).ToArray();
                return (v[0], v[1]);
            }

            foreach (var e in root.Elements("Range"))
                data.Ranges.Add(new SpeedRange((int)e.Attribute("Id")!, S(e, "Line"), P(e, "From"), P(e, "To"), N(e, "Passenger"), N(e, "Freight"),
                    Enum.TryParse<LineWay>(S(e, "Way"), out var way) ? way : LineWay.Both, S(e, "Note")));
            foreach (var e in root.Elements("Anchor"))
                data.Anchors.Add(new MileAnchor((int)e.Attribute("Id")!, S(e, "Line"), D(e, "X"), D(e, "Z"), D(e, "Mile"), N(e, "Ahead")));
            foreach (var e in root.Elements("Location"))
                if (Enum.TryParse<LocationKind>(S(e, "Kind"), out var kind))
                    data.Locations.Add(new LineLocation((int)e.Attribute("Id")!, kind, S(e, "Name"), S(e, "Line"), P(e, "From"), P(e, "To")));
            foreach (var e in root.Elements("Detector"))
                data.Detectors.Add(new Detector((int)e.Attribute("Id")!, S(e, "Line"), D(e, "X"), D(e, "Z"), S(e, "Track"), S(e, "Aei") == "true",
                    S(e, "HotBox") != "false", S(e, "Dragging") != "false", S(e, "HighWide") == "true", S(e, "Talk")));
            foreach (var e in root.Elements("Line"))
            {
                var line = S(e, "Name");
                if (N(e, "Interlocking") is { } limit)
                    data.Interlocking[line] = limit;
                static HashSet<int> Ids(string text) => [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, C))];
                if (Ids(S(e, "AutoSignals")) is { Count: > 0 } signals)
                    data.AutoSignals[line] = signals;
                if (Ids(S(e, "AutoJoints")) is { Count: > 0 } joints)
                    data.AutoJoints[line] = joints;
                if (Ids(S(e, "AutoSigns")) is { Count: > 0 } signs)
                    data.AutoSigns[line] = signs;
            }

            data.NextId = Math.Max(1, ((int?)root.Attribute("NextId") ?? 1));
            var most = data.Ranges.Select(r => r.Id).Concat(data.Anchors.Select(a => a.Id)).Concat(data.Locations.Select(l => l.Id))
                .Concat(data.Detectors.Select(d => d.Id)).DefaultIfEmpty(0).Max();
            data.NextId = Math.Max(data.NextId, most + 1);
        }
        catch (Exception)
        {
            return new LineData();
        }

        return data;
    }

    public void Save(string routeFolder)
    {
        static string E(string s) => System.Security.SecurityElement.Escape(s);
        static string P((double X, double Z) p) => string.Create(C, $"{p.X:0.000} {p.Z:0.000}");
        static string N(double? v) => v is { } x ? x.ToString("0.###", C) : "";
        var text = new StringBuilder();
        text.Append(C, $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Lines Version=\"1\" NextId=\"{NextId}\">\r\n");
        foreach (var r in Ranges.OrderBy(r => r.Id))
            text.Append(C, $"  <Range Id=\"{r.Id}\" Line=\"{E(r.Line)}\" From=\"{P(r.From)}\" To=\"{P(r.To)}\" Passenger=\"{N(r.Passenger)}\" Freight=\"{N(r.Freight)}\" Way=\"{r.Way}\" Note=\"{E(r.Note)}\" />\r\n");
        foreach (var a in Anchors.OrderBy(a => a.Id))
            text.Append(C, $"  <Anchor Id=\"{a.Id}\" Line=\"{E(a.Line)}\" X=\"{a.X:0.000}\" Z=\"{a.Z:0.000}\" Mile=\"{a.Mile:0.###}\" Ahead=\"{N(a.Ahead)}\" />\r\n");
        foreach (var l in Locations.OrderBy(l => l.Id))
            text.Append(C, $"  <Location Id=\"{l.Id}\" Kind=\"{l.Kind}\" Name=\"{E(l.Name)}\" Line=\"{E(l.Line)}\" From=\"{P(l.From)}\" To=\"{P(l.To)}\" />\r\n");
        foreach (var d in Detectors.OrderBy(d => d.Id))
            text.Append(C, $"  <Detector Id=\"{d.Id}\" Line=\"{E(d.Line)}\" X=\"{d.X:0.000}\" Z=\"{d.Z:0.000}\" Track=\"{E(d.Track)}\" Aei=\"{(d.Aei ? "true" : "false")}\" HotBox=\"{(d.HotBox ? "true" : "false")}\" Dragging=\"{(d.Dragging ? "true" : "false")}\" HighWide=\"{(d.HighWide ? "true" : "false")}\" Talk=\"{E(d.Talk)}\" />\r\n");
        foreach (var line in Interlocking.Keys.Concat(AutoSignals.Keys).Concat(AutoJoints.Keys).Concat(AutoSigns.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            static string Ids(Dictionary<string, HashSet<int>> table, string line) =>
                table.TryGetValue(line, out var set) ? string.Join(' ', set.Order().Select(i => i.ToString(C))) : "";
            text.Append(C, $"  <Line Name=\"{E(line)}\" Interlocking=\"{(Interlocking.TryGetValue(line, out var limit) ? N(limit) : "")}\" AutoSignals=\"{Ids(AutoSignals, line)}\" AutoJoints=\"{Ids(AutoJoints, line)}\" AutoSigns=\"{Ids(AutoSigns, line)}\" />\r\n");
        }

        text.Append("</Lines>\r\n");
        var file = FileOf(routeFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Files.ReplaceText(file, text.ToString());
    }

    /// How far off the track a place may be and still be on it (metres).
    public const double OnTrack = 3.0;

    /// Where a place is along a path of track pieces (each a segment, the way it's gone, how far along it the piece starts, and where
    /// along the path it starts and ends), or
    /// null if it isn't on it.
    public static double? Along(IReadOnlyList<(TrackSegment Segment, bool Forward, double From, double Start, double End)> path, (double X, double Z) p)
    {
        foreach (var (segment, forward, from, start, end) in path)
        {
            if (segment.Part.DistanceTo(p) > OnTrack)
                continue;
            var t = segment.Part.NearestShare(p);
            var along = (forward ? t : 1.0 - t) * segment.Part.Length;
            var at = start + along - from;
            if (at >= start - 0.01 && at <= end + 0.01)
                return at;
        }

        return null;
    }

    /// The speed ranges over a path for a class of train going along it (the way the path goes), each where it starts and ends along it
    /// and its limit. A range whose ends aren't both on the path counts from the path's own end where one is off it, if the other is on.
    public IEnumerable<(double Start, double End, double Mph)> RangesAlong(IReadOnlyList<(TrackSegment Segment, bool Forward, double From, double Start, double End)> path,
        bool passenger)
    {
        if (path.Count == 0)
            yield break;
        var (first, last) = (path[0].Start, path[^1].End);
        foreach (var range in Ranges)
        {
            if (range.For(passenger) is not { } mph)
                continue;
            var (a, b) = (Along(path, range.From), Along(path, range.To));
            if (a is null && b is null)
                continue;
            // (One end off the path: the range runs from the other to whichever end of the path is the way the range goes from it.)
            if (a is null || b is null)
            {
                var on = (a ?? b)!.Value;
                var off = a is null ? range.From : range.To;
                var ahead = path[^1].Segment.Part.DistanceTo(off) < path[0].Segment.Part.DistanceTo(off);
                (a, b) = a is null ? (ahead ? last : first, on) : (on, ahead ? last : first);
            }

            var forward = a!.Value <= b!.Value;
            if (range.Way == LineWay.Forward && !forward || range.Way == LineWay.Backward && forward)
                continue;
            yield return (Math.Min(a.Value, b.Value), Math.Max(a.Value, b.Value), mph);
        }
    }

    /// The milepost anchors on a path, each where it is along the path and its milepost (an equation twice: its Back just before, its
    /// Ahead just after, the way the path goes through it as the mileposts count).
    public IEnumerable<(double Distance, double Number, string Line)> AnchorsAlong(IReadOnlyList<(TrackSegment Segment, bool Forward, double From, double Start, double End)> path)
    {
        foreach (var anchor in Anchors)
        {
            if (Along(path, (anchor.X, anchor.Z)) is not { } at)
                continue;
            if (anchor.Ahead is not { } ahead)
            {
                yield return (at, anchor.Mile, anchor.Line);
                continue;
            }

            yield return (at - 0.05, anchor.Mile, anchor.Line);
            yield return (at + 0.05, ahead, anchor.Line);
        }
    }
}
