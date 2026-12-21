using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;

namespace Highball.World;

/// What a board page's item is: a stretch of track (its segments lit as their circuit is; with a switch's route given, grey unless the
/// switch is lined that way: a turnout's leg, a wye's side), a control point signal, or a label.
public enum BoardItemKind { Track, Signal, Label }

/// How a label's shown, in TMDS's colours: a control point's name (orange), a milepost (white), a siding's length (yellow), a place or
/// where another line joins (cyan).
public enum BoardLabelStyle { ControlPoint, Milepost, Siding, Place }

/// One thing on a board page, on its grid (X right, Y down, in grid squares: track runs straight or at 45° between grid points).
/// Track: from (X0, Y0) to (X1, Y1), its segments (by id, and each one's middle in the route's metres, to find it again after the track's
/// been split or laid again), and the switch whose route it is (Junction, -1 none; Route: the route that lines it). Signal: where it
/// stands, its id, facing left (Flip) or right. Label: where it is (its middle), its text and style. One that was drafted also has what
/// it's of (Key, its own on its page; none: put on by hand), and where it was drafted and what it said (Was, WasText), so what's been
/// moved or typed since is kept when its page is drafted again.
public sealed record BoardItem
{
    public BoardItemKind Kind { get; init; }
    public float X0 { get; init; }
    public float Y0 { get; init; }
    public float X1 { get; init; }
    public float Y1 { get; init; }
    public int[] Segments { get; init; } = [];
    public (double X, double Z)[] Middles { get; init; } = [];
    public int Junction { get; init; } = -1;
    public int Route { get; init; }
    public int Signal { get; init; } = -1;
    public bool Flip { get; init; }
    public string Text { get; init; } = "";
    public BoardLabelStyle Style { get; init; }
    public string Key { get; init; } = "";
    public float[] Was { get; init; } = [];
    public string WasText { get; init; } = "";
}

/// A board page: its name, what's on it, and the subdivision it's filed under ("": the one most of its track is named, SubdivisionOf),
/// and all it was last drafted with (each segment, and each signal's and label's key), so what's been thrown away since stays off it.
public sealed record BoardPage(string Name, List<BoardItem> Items, string Subdivision = "", string[]? Had = null);

/// The dispatch board's pages, drawn by hand in the editor (its Board tool) and worked in the game (F3): kept in the route's folder
/// (Board/Pages.xml), read whole (a page is a few hundred items), written whole when one changes.
public static class BoardPages
{
    private const string FolderName = "Board", FileName = "Pages.xml";

    public static string FileOf(string routeFolder) => Path.Combine(routeFolder, FolderName, FileName);

    /// The route's pages (none, if it has none yet or they can't be read).
    /// The route's board pages; none where it has none, or (logged) where its file can't be read.
    public static List<BoardPage> Load(string routeFolder) => TryLoad(routeFolder) ?? [];

    /// The route's board pages (none where it has no file), or null where its file can't be read (logged): not to be taken as none
    /// and saved over it.
    public static List<BoardPage>? TryLoad(string routeFolder)
    {
        var file = FileOf(routeFolder);
        if (!File.Exists(file))
            return [];
        try
        {
            var c = CultureInfo.InvariantCulture;
            var pages = new List<BoardPage>();
            foreach (var page in XDocument.Load(file).Root!.Elements("Page"))
            {
                var items = new List<BoardItem>();
                foreach (var e in page.Elements("Item"))
                {
                    float F(string name) => (float?)e.Attribute(name) ?? 0f;
                    var segments = ((string?)e.Attribute("Segments") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, c)).ToArray();
                    var middles = ((string?)e.Attribute("Middles") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, c)).ToArray();
                    items.Add(new BoardItem
                    {
                        Kind = Enum.TryParse<BoardItemKind>((string?)e.Attribute("Kind"), out var kind) ? kind : BoardItemKind.Track,
                        X0 = F("X0"), Y0 = F("Y0"), X1 = F("X1"), Y1 = F("Y1"),
                        Segments = segments,
                        Middles = [.. Enumerable.Range(0, middles.Length / 2).Select(k => (middles[2 * k], middles[2 * k + 1]))],
                        Junction = (int?)e.Attribute("Junction") ?? -1,
                        Route = (int?)e.Attribute("Route") ?? 0,
                        Signal = (int?)e.Attribute("Signal") ?? -1,
                        Flip = (bool?)e.Attribute("Flip") ?? false,
                        Text = (string?)e.Attribute("Text") ?? "",
                        Style = Enum.TryParse<BoardLabelStyle>((string?)e.Attribute("Style"), out var style) ? style : BoardLabelStyle.Place,
                        Key = (string?)e.Attribute("Key") ?? "",
                        Was = [.. ((string?)e.Attribute("Was") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.Parse(v, c))],
                        WasText = (string?)e.Attribute("WasText") ?? "",
                    });
                }

                pages.Add(new BoardPage((string?)page.Attribute("Name") ?? "Page", items, (string?)page.Attribute("Subdivision") ?? "",
                    ((string?)page.Attribute("Had"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
            }

            return pages;
        }
        catch (Exception e)
        {
            RailWerkz.Core.Logging.Log.Warn($"Board pages: {file}: {e.Message}");
            return null;
        }
    }

    /// The route's pages written.
    public static void Save(string routeFolder, IReadOnlyList<BoardPage> pages)
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<BoardPages Version=\"1\">\r\n");
        void Middles(BoardItem item) =>
            text.Append(" Middles=\"").AppendJoin(' ', item.Middles.Select(m => string.Create(c, $"{m.X:0.###} {m.Z:0.###}"))).Append('"');
        foreach (var page in pages)
        {
            text.Append($"  <Page Name=\"{System.Security.SecurityElement.Escape(page.Name)}\"");
            if (page.Subdivision.Length > 0)
                text.Append($" Subdivision=\"{System.Security.SecurityElement.Escape(page.Subdivision)}\"");
            if (page.Had is { } had)
                text.Append($" Had=\"{System.Security.SecurityElement.Escape(string.Join(' ', had))}\"");
            text.Append(">\r\n");
            foreach (var item in page.Items)
            {
                text.Append(c, $"    <Item Kind=\"{item.Kind}\" X0=\"{item.X0:0.##}\" Y0=\"{item.Y0:0.##}\"");
                if (item.Kind == BoardItemKind.Track)
                {
                    text.Append(c, $" X1=\"{item.X1:0.##}\" Y1=\"{item.Y1:0.##}\" Segments=\"{string.Join(' ', item.Segments)}\"");
                    Middles(item);
                    if (item.Junction >= 0)
                        text.Append(c, $" Junction=\"{item.Junction}\" Route=\"{item.Route}\"");
                }
                else if (item.Kind == BoardItemKind.Signal)
                {
                    text.Append(c, $" Signal=\"{item.Signal}\" Flip=\"{(item.Flip ? "true" : "false")}\"");
                    Middles(item);
                }
                else
                    text.Append($" Text=\"{System.Security.SecurityElement.Escape(item.Text)}\" Style=\"{item.Style}\"");
                if (item.Key.Length > 0)
                    text.Append($" Key=\"{System.Security.SecurityElement.Escape(item.Key)}\" Was=\"{string.Join(' ', item.Was.Select(v => v.ToString("0.##", c)))}\"");
                if (item.WasText.Length > 0)
                    text.Append($" WasText=\"{System.Security.SecurityElement.Escape(item.WasText)}\"");
                text.Append(" />\r\n");
            }

            text.Append("  </Page>\r\n");
        }

        text.Append("</BoardPages>\r\n");
        var file = FileOf(routeFolder);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Files.ReplaceText(file, text.ToString());
    }

    /// A track item's segments found again on a network where any's gone (split, joined or laid again): the segments there now under
    /// each of its middles. The item as it is if none's gone, or nothing's found where the track's not read in; none (it's gone off the
    /// page) where the track's read in and there's none there now. A signal item: none if its signal's gone where it stood.
    public static BoardItem? Refound(BoardItem item, TrackNetwork network)
    {
        bool Read() => item.Middles.All(m => network.IsLoaded(Tiles.Under(m)));
        if (item.Kind == BoardItemKind.Signal)
            return network.Signals.ContainsKey(item.Signal) || item.Middles.Length == 0 || !Read() ? item : null;
        if (item.Kind != BoardItemKind.Track || item.Segments.All(network.Segments.ContainsKey) || item.Middles.Length == 0)
            return item;
        // (Each on its own: one still there, or whose track's not read in, kept as it is.)
        var segments = new List<int>();
        var middles = new List<(double, double)>();
        for (var k = 0; k < item.Middles.Length; k++)
        {
            var middle = item.Middles[k];
            var id = k < item.Segments.Length ? item.Segments[k] : -1;
            if (id < 0 || (!network.Segments.ContainsKey(id) && network.IsLoaded(Tiles.Under(middle))))
            {
                if (network.SegmentsNear(middle, 1.0).OrderBy(s => Distance(s, middle)).FirstOrDefault() is not { } found)
                    continue;
                (id, middle) = (found.Id, MiddleOf(found));
            }

            if (segments.Contains(id))
                continue;
            segments.Add(id);
            middles.Add(middle);
        }

        if (segments.Count == 0)
            return Read() ? null : item;
        return segments.SequenceEqual(item.Segments) ? item : item with { Segments = [.. segments], Middles = [.. middles] };
    }

    /// A page as it's drafted: each thing on it marked with where it was drafted, and the page with all of them.
    public static BoardPage Drafted(BoardPage page)
    {
        var items = page.Items.Select(i => i with { Key = i.Key.Length > 0 ? i.Key : "t", Was = [i.X0, i.Y0, i.X1, i.Y1], WasText = i.Text }).ToList();
        return page with { Items = items, Had = [.. items.SelectMany(i => i.Kind == BoardItemKind.Track ? i.Segments.Select(id => $"t{id}") : [i.Key]).Distinct()] };
    }

    /// How much of a page's track another has (segments).
    public static int Shared(BoardPage page, BoardPage other)
    {
        var ids = page.Items.SelectMany(i => i.Segments).ToHashSet();
        return other.Items.SelectMany(i => i.Segments).Distinct().Count(ids.Contains);
    }

    /// A page drafted again: as it's drafted now (fresh), but what's been moved since it was last drafted moved as much, what's been typed
    /// kept, what was put on by hand still on, and what was thrown away still off.
    public static BoardPage Redrafted(BoardPage page, BoardPage fresh)
    {
        var old = page.Items.Where(i => i.Key.Length > 0).ToList();
        var hand = page.Items.Where(i => i.Key.Length == 0).ToList();
        var had = (page.Had ?? []).ToHashSet();
        var tracked = page.Items.SelectMany(i => i.Segments).ToHashSet();
        var byHand = hand.SelectMany(i => i.Segments).ToHashSet();
        var signals = hand.Where(i => i.Kind == BoardItemKind.Signal).Select(i => i.Signal).ToHashSet();
        var items = new List<BoardItem>();
        foreach (var item in fresh.Items)
        {
            var was = item.Kind != BoardItemKind.Track ? old.Find(o => o.Kind == item.Kind && o.Key == item.Key)
                : old.Where(o => o.Kind == BoardItemKind.Track && o.Junction == item.Junction && o.Route == item.Route && o.Segments.Intersect(item.Segments).Any())
                    .MaxBy(o => o.Segments.Intersect(item.Segments).Count());
            if (was is not null)
            {
                old.Remove(was);
                float Moved(int k, float now, float at) => was.Was.Length == 4 ? now + at - was.Was[k] : now;
                items.Add(item with
                {
                    X0 = Moved(0, item.X0, was.X0), Y0 = Moved(1, item.Y0, was.Y0), X1 = Moved(2, item.X1, was.X1), Y1 = Moved(3, item.Y1, was.Y1),
                    Text = was.Text != was.WasText ? was.Text : item.Text, Style = was.Style, Flip = was.Flip,
                });
                continue;
            }

            var off = item.Kind == BoardItemKind.Track
                ? item.Segments.Any(byHand.Contains) || (item.Segments.All(id => had.Contains($"t{id}")) && !item.Segments.Any(tracked.Contains))
                : had.Contains(item.Key) || (item.Kind == BoardItemKind.Signal && signals.Contains(item.Signal));
            if (!off)
                items.Add(item);
        }

        items.AddRange(hand);
        return page with { Items = items, Had = fresh.Had };
    }

    /// The subdivision a page's filed under: the one it's given, else the name most of its track (read in) carries; "" if none's known.
    public static string SubdivisionOf(BoardPage page, TrackNetwork network) =>
        page.Subdivision.Length > 0 ? page.Subdivision
            : page.Items.SelectMany(i => i.Segments).Select(id => network.Segments.TryGetValue(id, out var s) ? s.Name : null)
                .Where(n => !string.IsNullOrWhiteSpace(n)).GroupBy(n => n!).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";

    /// The pages grouped as the railroads run them: by railroad and division ("CSX · Chicago Division"), each page with its place in the
    /// list; those whose subdivision isn't filled in yet last ("Not filed").
    public static List<(string Heading, List<int> Pages)> ByDivision(IReadOnlyList<string> subdivisionOf, IReadOnlyDictionary<string, SubdivisionInfo> table)
    {
        (string Railroad, string Division) Of(int k) =>
            table.TryGetValue(subdivisionOf[k], out var info) && (info.Railroad.Length > 0 || info.Division.Length > 0) ? (info.Railroad, info.Division) : ("", "");
        return [.. Enumerable.Range(0, subdivisionOf.Count).GroupBy(Of)
            .OrderBy(g => g.Key.Railroad.Length == 0 && g.Key.Division.Length == 0).ThenBy(g => g.Key.Railroad, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key.Division, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key.Railroad.Length == 0 && g.Key.Division.Length == 0 ? "Not filed"
                : string.Join(" · ", new[] { g.Key.Railroad, g.Key.Division }.Where(t => t.Length > 0)), g.ToList()))];
    }

    /// A segment's middle (the route's metres).
    public static (double X, double Z) MiddleOf(TrackSegment segment) => segment.Part.At(0.5);

    private static double Distance(TrackSegment segment, (double X, double Z) p)
    {
        var q = segment.Part.At(segment.Part.NearestShare(p));
        return (q.X - p.X) * (q.X - p.X) + (q.Z - p.Z) * (q.Z - p.Z);
    }
}
