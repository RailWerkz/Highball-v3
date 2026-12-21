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

/// A stretch of dark territory on a line: main track from a place to a place on it (the track nearest the first), with no lineside
/// signals, where trains run on track warrants (Sim.TrackWarrant).
public sealed record DarkStretch(int Id, string Line, (double X, double Z) From, (double X, double Z) To);

/// What a location is. Beyond: a place off the route (Alliance, beyond the route's end), at the place on the track it's reached
/// through, for symbols and trains going there to be told apart by the way they leave.
public enum LocationKind { Station, Siding, ControlPoint, OsPoint, Yard, Beyond }

/// A named place on a line's track: one point (a siding's on its siding track; a yard's anywhere in it), what it is, its name, and its
/// code (BAR, LMC: what train symbols and jobs call it by; none, not set); and, off the world (Beyond), the places beyond the route
/// reached through it (codes or names, semicolons between: KCK; GAL; Kansas City), for trains bound there to be sent its way.
public sealed record LineLocation(int Id, LocationKind Kind, string Name, string Line, (double X, double Z) At, string Code = "", string Reaches = "")
{
    /// The places beyond reached through it, each trimmed.
    public string[] Reached => Reaches.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// A train on the route's own symbol list (Operations/Symbols.xml): its symbol, railroad, type (Loaded Coal, Intermodal, Manifest), the
/// way it's bound (NB, EB...), where it's from and going beyond the route (Norris Yard - Irondale, AL), and where it comes on and goes
/// off the route (its in and out points: a location's id; 0, by name), with their names as written (found by name where there's no id);
/// how often it runs (Daily, Mon Wed Fri: as written); and the symbol database train it was taken from (its railroad and symbol,
/// CSX:M327; none, not from it).
public sealed record ListedSymbol(int Id, string Symbol, string Railroad, string Type, string Direction, string Origin, string Destination,
    int In, string InName, int Out, string OutName, string Runs = "", string Source = "");

/// A place beyond or on the route as the symbol database writes it (Wixom, MI (LSRC)), and the route's location trains from or to it
/// come on or go off at (an off-world one beyond the route, or one on it; 0, none: not where it'd be found by its name).
public sealed record PlaceMapping(string Place, int Location);

/// An industry: its name, its code (the tag cars are sent to it by), the symbol of the local freight that works it, its line, and the
/// car types it takes. Its track: IndustryTrack.
public sealed record Industry(int Id, string Name, string Code, string Symbol, string Line, IndustryCar[] Cars);

/// A car type an industry takes (VehicleDef.KindName): how many it works at once, how long each takes (hours), whether it makes loads
/// of empties (else empties of loads), and the tags a finished car's sent on to, one picked (none: the nearest yard).
public sealed record IndustryCar(string Kind, int Capacity, double Hours, bool Loads, string[] Out);

/// A stretch of one track an industry works cars on, from a place to a place on it, and its doors (places along it a car's spotted to:
/// none, anywhere on it).
public sealed record IndustryTrack(int Id, int Industry, string Line, (double X, double Z) From, (double X, double Z) To, (double X, double Z)[] Doors);

/// What a yard track's for: trains arriving (Receiving), leaving (Departure), sorting cars into blocks (Classification), trains running
/// through to change crews or set out (RunThrough), locomotives (Engine), switching from (Lead), or cars kept (Storage).
public enum YardRole { Receiving, Departure, Classification, RunThrough, Engine, Lead, Storage }

/// A yard's track: the yard (a Yard location's Id), its name (Track 3, Rec 1), from a place to a place on it, what it's for, and its
/// clear length (metres: between the fouling points at its ends) where it's set by hand (none: worked out, YardTracks.ClearLength).
public sealed record YardTrack(int Id, int Yard, string Name, string Line, (double X, double Z) From, (double X, double Z) To, YardRole Role, double? Clear);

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
    public List<Industry> Industries { get; private set; } = [];
    public List<IndustryTrack> IndustryTracks { get; private set; } = [];
    public List<YardTrack> YardTracks { get; private set; } = [];
    public List<DarkStretch> Dark { get; private set; } = [];
    public List<ScheduledTrain> Schedule { get; private set; } = [];
    public List<ListedSymbol> SymbolList { get; private set; } = [];
    public List<PlaceMapping> PlaceMap { get; private set; } = [];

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
            Industries = [.. Industries], IndustryTracks = [.. IndustryTracks], YardTracks = [.. YardTracks], Dark = [.. Dark], Schedule = [.. Schedule], SymbolList = [.. SymbolList], PlaceMap = [.. PlaceMap],
            Interlocking = new(Interlocking, StringComparer.OrdinalIgnoreCase),
            AutoSignals = Sets(AutoSignals), AutoJoints = Sets(AutoJoints), AutoSigns = Sets(AutoSigns), NextId = NextId,
        };
    }

    /// Every line anything here is on.
    public IEnumerable<string> Lines() =>
        Ranges.Select(r => r.Line).Concat(Anchors.Select(a => a.Line)).Concat(Locations.Select(l => l.Line)).Concat(Detectors.Select(d => d.Line))
            .Concat(IndustryTracks.Select(s => s.Line)).Concat(Industries.Select(i => i.Line)).Concat(YardTracks.Select(t => t.Line)).Concat(Dark.Select(d => d.Line))
            .Concat(Interlocking.Keys).Concat(AutoSignals.Keys).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string FileOf(string routeFolder) => Path.Combine(routeFolder, "Board", "Lines.xml");

    /// The route's industries and their tracks, and its yard tracks: kept apart from the lines' own data, in its Operations folder.
    public static string IndustriesFileOf(string routeFolder) => Path.Combine(routeFolder, "Operations", "Industries.xml");

    public static string YardsFileOf(string routeFolder) => Path.Combine(routeFolder, "Operations", "Yards.xml");

    /// The route's schedule (Schedule.xml in its Operations folder).
    public static string ScheduleFileOf(string routeFolder) => Path.Combine(routeFolder, "Operations", "Schedule.xml");

    /// The route's own symbol list (Symbols.xml in its Operations folder).
    public static string SymbolsFileOf(string routeFolder) => Path.Combine(routeFolder, "Operations", "Symbols.xml");

    private static readonly CultureInfo C = CultureInfo.InvariantCulture;

    /// The route's line data; none where it has none, or (logged) where its files can't be read.
    public static LineData Load(string routeFolder) => TryLoad(routeFolder) ?? new LineData();

    /// Every one of the route's line data files (Lines, Industries, Yards, Schedule, Symbols), to be kept aside together.
    public static string[] FilesOf(string routeFolder) =>
        [FileOf(routeFolder), IndustriesFileOf(routeFolder), YardsFileOf(routeFolder), ScheduleFileOf(routeFolder), SymbolsFileOf(routeFolder)];

    /// The route's line data (empty where it has no files), or null where they can't be read (logged): not to be taken as none and
    /// saved over them.
    public static LineData? TryLoad(string routeFolder)
    {
        var data = new LineData();
        try
        {
            static XElement Root(string file) => File.Exists(file) ? XDocument.Load(file).Root! : new XElement("None");
            var root = Root(FileOf(routeFolder));
            var (industries, yards, schedule) = (Root(IndustriesFileOf(routeFolder)), Root(YardsFileOf(routeFolder)), Root(ScheduleFileOf(routeFolder)));
            var symbols = Root(SymbolsFileOf(routeFolder));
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
                    data.Locations.Add(new LineLocation((int)e.Attribute("Id")!, kind, S(e, "Name"), S(e, "Line"), P(e, e.Attribute("At") is null ? "From" : "At"),
                        S(e, "Code"), S(e, "Reaches")));
            foreach (var e in root.Elements("Dark"))
                data.Dark.Add(new DarkStretch((int)e.Attribute("Id")!, S(e, "Line"), P(e, "From"), P(e, "To")));
            foreach (var e in root.Elements("Detector"))
                data.Detectors.Add(new Detector((int)e.Attribute("Id")!, S(e, "Line"), D(e, "X"), D(e, "Z"), S(e, "Track"), S(e, "Aei") == "true",
                    S(e, "HotBox") != "false", S(e, "Dragging") != "false", S(e, "HighWide") == "true", S(e, "Talk")));
            foreach (var e in industries.Elements("Industry"))
                data.Industries.Add(new Industry((int)e.Attribute("Id")!, S(e, "Name"), S(e, "Code"), S(e, "Symbol"), S(e, "Line"),
                    [.. e.Elements("Car").Select(k => new IndustryCar(S(k, "Kind"), (int)(N(k, "Capacity") ?? 1), N(k, "Hours") ?? 24.0, S(k, "Produces") != "Empties",
                        S(k, "Out").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))]));
            foreach (var e in industries.Elements("Track"))
                data.IndustryTracks.Add(new IndustryTrack((int)e.Attribute("Id")!, (int?)e.Attribute("Industry") ?? 0, S(e, "Line"), P(e, "From"), P(e, "To"),
                    [.. e.Elements("Door").Select(d => P(d, "At"))]));

            foreach (var e in yards.Elements("YardTrack"))
                data.YardTracks.Add(new YardTrack((int)e.Attribute("Id")!, (int?)e.Attribute("Yard") ?? 0, S(e, "Name"), S(e, "Line"), P(e, "From"), P(e, "To"),
                    Enum.TryParse<YardRole>(S(e, "Role"), out var role) ? role : YardRole.Classification, N(e, "Clear")));
            foreach (var e in schedule.Elements("Train"))
                data.Schedule.Add(new ScheduledTrain((int)e.Attribute("Id")!, S(e, "Symbol"), N(e, "Hour") ?? 0.0,
                    Enum.TryParse<RunDays>(S(e, "Days"), out var days) ? days : RunDays.Daily, S(e, "Dates"), S(e, "PowerTrain"),
                    [.. e.Elements("Units").Select(u => new ScheduledUnits(S(u, "Model"), (int)(N(u, "Count") ?? 1)))], S(e, "CarsTrain"),
                    [.. e.Elements("Block").Select(b => new ScheduledBlock((int)(N(b, "Cars") ?? 1), S(b, "Kind"), S(b, "Loaded") == "true", S(b, "To")))],
                    [.. e.Elements("Stop").Select(s => new ScheduledStop((int?)s.Attribute("Place") ?? 0,
                        Enum.TryParse<StopWork>(S(s, "Work"), out var work) ? work : StopWork.CrewChange, (int)(N(s, "Minutes") ?? 0),
                        [.. s.Elements("Helper").Select(u => new ScheduledUnits(S(u, "Model"), (int)(N(u, "Count") ?? 1)))]))],
                    e.Element("Generated") is { } m ? new ScheduledMade(Enum.TryParse<ScheduledType>(S(m, "Type"), out var type) ? type : ScheduledType.MixedFreight,
                        S(m, "Cars").Split(' ', StringSplitOptions.RemoveEmptyEntries), S(m, "Loaded") != "false", S(m, "ForIndustries") != "false", S(m, "Tags"),
                        S(m, "RearDp") != "false", S(m, "MidDp") == "true", N(m, "Least") ?? 0.0, N(m, "Most") ?? 0.0,
                        S(m, "RoadsOff").Split(' ', StringSplitOptions.RemoveEmptyEntries)) : null));
            foreach (var e in symbols.Elements("Symbol"))
                data.SymbolList.Add(new ListedSymbol((int)e.Attribute("Id")!, S(e, "Symbol"), S(e, "Railroad"), S(e, "Type"), S(e, "Direction"), S(e, "Origin"),
                    S(e, "Destination"), (int?)e.Attribute("In") ?? 0, S(e, "InName"), (int?)e.Attribute("Out") ?? 0, S(e, "OutName"), S(e, "Runs"), S(e, "Source")));
            foreach (var e in symbols.Elements("Place"))
                if (S(e, "Name") is { Length: > 0 } place)
                    data.PlaceMap.Add(new PlaceMapping(place, (int?)e.Attribute("Location") ?? 0));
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
                .Concat(data.Detectors.Select(d => d.Id)).Concat(data.Industries.Select(i => i.Id)).Concat(data.IndustryTracks.Select(s => s.Id))
                .Concat(data.YardTracks.Select(t => t.Id)).Concat(data.Dark.Select(d => d.Id)).Concat(data.Schedule.Select(t => t.Id)).Concat(data.SymbolList.Select(s => s.Id)).DefaultIfEmpty(0).Max();
            data.NextId = Math.Max(data.NextId, most + 1);
        }
        catch (Exception e)
        {
            RailWerkz.Core.Logging.Log.Warn($"Line data: {routeFolder}: {e.Message}");
            return null;
        }

        return data;
    }

    public void Save(string routeFolder)
    {
        static string E(string s) => System.Security.SecurityElement.Escape(s);
        static string B(bool b) => b ? "true" : "false";
        static string P((double X, double Z) p) => string.Create(C, $"{p.X:0.000} {p.Z:0.000}");
        static string N(double? v) => v is { } x ? x.ToString("0.###", C) : "";
        var text = new StringBuilder();
        text.Append(C, $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Lines Version=\"1\" NextId=\"{NextId}\">\r\n");
        foreach (var r in Ranges.OrderBy(r => r.Id))
            text.Append(C, $"  <Range Id=\"{r.Id}\" Line=\"{E(r.Line)}\" From=\"{P(r.From)}\" To=\"{P(r.To)}\" Passenger=\"{N(r.Passenger)}\" Freight=\"{N(r.Freight)}\" Way=\"{r.Way}\" Note=\"{E(r.Note)}\" />\r\n");
        foreach (var a in Anchors.OrderBy(a => a.Id))
            text.Append(C, $"  <Anchor Id=\"{a.Id}\" Line=\"{E(a.Line)}\" X=\"{a.X:0.000}\" Z=\"{a.Z:0.000}\" Mile=\"{a.Mile:0.###}\" Ahead=\"{N(a.Ahead)}\" />\r\n");
        foreach (var l in Locations.OrderBy(l => l.Id))
            text.Append(C, $"  <Location Id=\"{l.Id}\" Kind=\"{l.Kind}\" Name=\"{E(l.Name)}\" Code=\"{E(l.Code)}\"{(l.Reaches.Length > 0 ? $" Reaches=\"{E(l.Reaches)}\"" : "")} Line=\"{E(l.Line)}\" At=\"{P(l.At)}\" />\r\n");
        foreach (var d in Dark.OrderBy(d => d.Id))
            text.Append(C, $"  <Dark Id=\"{d.Id}\" Line=\"{E(d.Line)}\" From=\"{P(d.From)}\" To=\"{P(d.To)}\" />\r\n");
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

        // (Industries and yards in their own files: written once there's any, and again as long as they're there.)
        text.Clear().Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Industries Version=\"1\">\r\n");
        foreach (var i in Industries.OrderBy(i => i.Id))
        {
            text.Append(C, $"  <Industry Id=\"{i.Id}\" Name=\"{E(i.Name)}\" Code=\"{E(i.Code)}\" Symbol=\"{E(i.Symbol)}\" Line=\"{E(i.Line)}\">\r\n");
            foreach (var k in i.Cars)
                text.Append(C, $"    <Car Kind=\"{E(k.Kind)}\" Capacity=\"{k.Capacity}\" Hours=\"{N(k.Hours)}\" Produces=\"{(k.Loads ? "Loads" : "Empties")}\" Out=\"{E(string.Join(',', k.Out))}\" />\r\n");
            text.Append("  </Industry>\r\n");
        }

        foreach (var t in IndustryTracks.OrderBy(t => t.Id))
        {
            text.Append(C, $"  <Track Id=\"{t.Id}\" Industry=\"{t.Industry}\" Line=\"{E(t.Line)}\" From=\"{P(t.From)}\" To=\"{P(t.To)}\">\r\n");
            foreach (var door in t.Doors)
                text.Append(C, $"    <Door At=\"{P(door)}\" />\r\n");
            text.Append("  </Track>\r\n");
        }

        text.Append("</Industries>\r\n");
        WriteIf(IndustriesFileOf(routeFolder), Industries.Count + IndustryTracks.Count > 0, text.ToString());
        text.Clear().Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Yards Version=\"1\">\r\n");
        foreach (var t in YardTracks.OrderBy(t => t.Id))
            text.Append(C, $"  <YardTrack Id=\"{t.Id}\" Yard=\"{t.Yard}\" Name=\"{E(t.Name)}\" Line=\"{E(t.Line)}\" From=\"{P(t.From)}\" To=\"{P(t.To)}\" Role=\"{t.Role}\" Clear=\"{N(t.Clear)}\" />\r\n");
        text.Append("</Yards>\r\n");
        WriteIf(YardsFileOf(routeFolder), YardTracks.Count > 0, text.ToString());
        text.Clear().Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Schedule Version=\"1\">\r\n");
        foreach (var t in Schedule.OrderBy(t => t.Hour).ThenBy(t => t.Id))
        {
            text.Append(C, $"  <Train Id=\"{t.Id}\" Symbol=\"{E(t.Symbol)}\" Hour=\"{t.Hour:0.######}\" Days=\"{t.Days}\" Dates=\"{E(t.Dates)}\" PowerTrain=\"{E(t.PowerTrain)}\" CarsTrain=\"{E(t.CarsTrain)}\">\r\n");
            foreach (var u in t.Units)
                text.Append(C, $"    <Units Model=\"{E(u.Model)}\" Count=\"{u.Count}\" />\r\n");
            foreach (var b in t.Blocks)
                text.Append(C, $"    <Block Cars=\"{b.Cars}\" Kind=\"{E(b.Kind)}\" Loaded=\"{(b.Loaded ? "true" : "false")}\" To=\"{E(b.To)}\" />\r\n");
            if (t.Made is { } m)
                text.Append(C, $"    <Generated Type=\"{m.Type}\" Cars=\"{E(string.Join(' ', m.Cars))}\" Loaded=\"{B(m.Loaded)}\" ForIndustries=\"{B(m.ForIndustries)}\" Tags=\"{E(m.Tags)}\" RearDp=\"{B(m.RearDp)}\" MidDp=\"{B(m.MidDp)}\"{(m.Least > 0.0 || m.Most > 0.0 ? string.Create(C, $" Least=\"{m.Least:0.0}\" Most=\"{m.Most:0.0}\"") : "")}{(m.Off.Length > 0 ? $" RoadsOff=\"{E(string.Join(' ', m.Off))}\"" : "")} />\r\n");
            foreach (var s in t.Stopping)
            {
                text.Append(C, $"    <Stop Place=\"{s.Place}\" Work=\"{s.Work}\" Minutes=\"{s.Minutes}\">\r\n");
                foreach (var u in s.Helpers)
                    text.Append(C, $"      <Helper Model=\"{E(u.Model)}\" Count=\"{u.Count}\" />\r\n");
                text.Append("    </Stop>\r\n");
            }

            text.Append("  </Train>\r\n");
        }

        text.Append("</Schedule>\r\n");
        WriteIf(ScheduleFileOf(routeFolder), Schedule.Count > 0, text.ToString());
        text.Clear().Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Symbols Version=\"1\">\r\n");
        foreach (var s in SymbolList.OrderBy(s => s.Symbol, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id))
            text.Append(C, $"  <Symbol Id=\"{s.Id}\" Symbol=\"{E(s.Symbol)}\" Railroad=\"{E(s.Railroad)}\" Type=\"{E(s.Type)}\" Direction=\"{E(s.Direction)}\" Origin=\"{E(s.Origin)}\" Destination=\"{E(s.Destination)}\" In=\"{s.In}\" InName=\"{E(s.InName)}\" Out=\"{s.Out}\" OutName=\"{E(s.OutName)}\"{(s.Runs.Length > 0 ? $" Runs=\"{E(s.Runs)}\"" : "")}{(s.Source.Length > 0 ? $" Source=\"{E(s.Source)}\"" : "")} />\r\n");
        foreach (var p in PlaceMap.OrderBy(p => p.Place, StringComparer.OrdinalIgnoreCase))
            text.Append(C, $"  <Place Name=\"{E(p.Place)}\" Location=\"{p.Location}\" />\r\n");
        text.Append("</Symbols>\r\n");
        WriteIf(SymbolsFileOf(routeFolder), SymbolList.Count > 0 || PlaceMap.Count > 0, text.ToString());
    }

    private static void WriteIf(string file, bool any, string text)
    {
        if (!any && !File.Exists(file))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Files.ReplaceText(file, text);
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
