using Brutal.ImGuiApi;
using Highball.Sim;
using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The Lines window's Symbols page, three views:
/// - Route list: the route's own symbol list (World.LineData.SymbolList: Operations/Symbols.xml), what each train is and where it comes
///   on and goes off the route (Sim.Symbols.Ends). A symbol table pasted in (Symbols.FromTable) is read into it: a train already on it
///   (the same symbol, origin and destination) written over, the rest added.
/// - Database: the railroads' real symbols (Sim.SymbolDatabase), filtered (railroad, from and to by state and place, kind, loaded or
///   empty, how often, series, words; only those whose both ends are on or beyond the route), sorted by any column, and taken onto the
///   route's list, picked or all shown.
/// - Places: the database's places, each mapped to where on the route its trains come on or go off (World.LineData.PlaceMap), or found
///   there by its name or an off-world place's Reaches; a whole state given to an off-world place at once.
/// Each change is a step to undo.
public sealed partial class EditorScreen
{
    private enum SymbolsView { Route, Database, Places }

    private SymbolsView _symbolsView;
    private readonly ImInputString _symbolsPasted = new(1 << 20, ""u8);
    private readonly ImInputString _routeSymbolsFind = new(64, ""u8);

    /// The database's filters: the railroads (none: every one), the states and places trains are from and to (none: any), whether a
    /// state's at either end, whether both ends must be on or beyond the route; the kinds (none: every one), loaded or empty (0 either,
    /// 1 loaded, 2 empty), how often (none: any), whether abolished trains are shown, the series (a railroad's: CSX G; none, any), and
    /// words looked for in the symbol, places and notes.
    private sealed class DatabaseFilter
    {
        public readonly HashSet<string> Railroads = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> FromStates = new(StringComparer.OrdinalIgnoreCase), ToStates = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> FromPlaces = new(StringComparer.OrdinalIgnoreCase), ToPlaces = new(StringComparer.OrdinalIgnoreCase);
        public bool Either, Fits, Abolished;
        public readonly HashSet<DatabaseKind> Kinds = [];
        public int Load;
        public readonly HashSet<TrainRuns> Runs = [];
        public string Series = "";
        public readonly ImInputString Find = new(64, ""u8);

        /// Counted up at each change (the trains shown found again).
        public int Changed;
    }

    private readonly DatabaseFilter _db = new();

    /// The trains the filters leave, sorted, and what they were found with (the filters' change, the line data's, the words, the sort).
    private (int Changed, int Lines, string Find, string Sort, List<DatabaseTrain> Shown) _dbShown = (-1, -1, "", "", []);

    /// The sort: each column clicked (shift-click, a second), and which way.
    private List<(int Column, bool Up)> _dbSort = [(0, true)];

    /// The trains picked (their Index), and the row a shift-click picks from (its place in those shown).
    private readonly HashSet<int> _dbPicked = [];
    private int _dbAnchor = -1;

    /// Where on the route each database place is (Symbols.PlaceOn), for the line data as it was (its version).
    private readonly Dictionary<DatabasePlace, (LineLocation? At, string How)> _onRoute = [];
    private int _onRouteLines = -1;

    // Places view: its states (none: any), which shown (0 all, 1 not found, 2 on the route, 3 beyond it), words, sort, the off-world place
    // states are given to.
    private readonly HashSet<string> _placeStates = new(StringComparer.OrdinalIgnoreCase);
    private int _placeShow;
    private readonly ImInputString _placeFind = new(64, ""u8);
    private List<(int Column, bool Up)> _placeSort = [(2, false)];
    private int _placeEdge;
    private (string Key, Dictionary<DatabasePlace, (int From, int To)> Counts, List<DatabasePlace> Places) _placesShown = ("", [], []);

    /// The words looked for in a list of places in a filter's drop-down.
    private readonly ImInputString _pickFind = new(64, ""u8);

    private void SymbolsPage()
    {
        var read = SymbolDatabase.Get();
        foreach (var (view, words) in new[] { (SymbolsView.Route, $"Route list ({Lines.SymbolList.Count})"), (SymbolsView.Database, read is null ? "Database (reading...)" : $"Database ({read.Trains.Length:N0})"), (SymbolsView.Places, "Places") })
        {
            if (view != SymbolsView.Route)
                ImGui.SameLine(0f, S(4f));
            if (Segment($"{words}##symbolsview{view}", _symbolsView == view, new float2(0f, 0f), Accent))
                _symbolsView = view;
        }

        if (_onRouteLines != _linesVersion)
        {
            _onRouteLines = _linesVersion;
            _onRoute.Clear();
        }
        switch (_symbolsView)
        {
            case SymbolsView.Route: RouteSymbols(); break;
            case SymbolsView.Database when read is not null: DatabaseView(read); break;
            case SymbolsView.Places when read is not null: PlacesView(read); break;
        }
    }

    /// Where on the route a database place is, and how that was found (Symbols.PlaceOn); kept until the line data changes.
    private (LineLocation? At, string How) OnRoute(DatabasePlace place)
    {
        if (!_onRoute.TryGetValue(place, out var on))
            _onRoute[place] = on = Symbols.PlaceOn(Lines, place.Written);
        return on;
    }

    /// Whether a train's both ends are on or beyond the route (not both beyond it at the same place: it'd never cross it).
    private bool Fits(DatabaseTrain t) =>
        OnRoute(t.From).At is { } from && OnRoute(t.To).At is { } to && !(from.Id == to.Id && from.Kind == LocationKind.Beyond);

    // --- The route's list. ---

    private void RouteSymbols()
    {
        ImGui.InputTextMultiline("##symbolspaste", _symbolsPasted, new float2(Math.Min(ImGui.GetContentRegionAvail().X, S(700f)), S(70f)),
            ImGuiInputTextFlags.AllowTabInput, null, IntPtr.Zero);
        ImGui.SameLine(0f, S(8f));
        ImGui.BeginGroup();
        if (ImGui.Button("Read pasted##symbolsread"))
        {
            var pasted = Symbols.FromTable(_symbolsPasted.ToString());
            if (pasted.Count > 0)
            {
                ChangeLines(d =>
                {
                    foreach (var s in pasted)
                    {
                        var at = d.SymbolList.FindIndex(x => Symbols.Clean(x.Symbol) == Symbols.Clean(s.Symbol)
                            && string.Equals(x.Origin, s.Origin, StringComparison.OrdinalIgnoreCase) && string.Equals(x.Destination, s.Destination, StringComparison.OrdinalIgnoreCase));
                        if (at >= 0)
                            d.SymbolList[at] = s with { Id = d.SymbolList[at].Id, In = d.SymbolList[at].In, Out = d.SymbolList[at].Out };
                        else
                            d.SymbolList.Add(s with { Id = d.NextId++ });
                    }
                });
                _symbolsPasted.Clear();
            }

            Say(pasted.Count == 0 ? "No trains read from what's pasted" : $"{pasted.Count} train{(pasted.Count == 1 ? "" : "s")} read", pasted.Count == 0 ? RailWerkz.Core.Logging.Log.Level.Warn : RailWerkz.Core.Logging.Log.Level.Info);
        }

        if (ImGui.Button("New symbol##symbolsnew"))
            ChangeLines(d => d.SymbolList.Add(new ListedSymbol(d.NextId++, "", "", "", "", "", "", 0, "", 0, "")));
        ImGui.EndGroup();

        ImGui.SetNextItemWidth(S(220f));
        ImGui.InputText("Find##routesymbolsfind", _routeSymbolsFind, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var find = _routeSymbolsFind.ToString().Trim();
        var symbols = Lines.SymbolList.Where(s => find.Length == 0 || new[] { s.Symbol, s.Railroad, s.Type, s.Origin, s.Destination }.Any(x => x.Contains(find, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(s => s.Symbol.Length == 0 ? 0 : 1).ThenBy(s => s.Symbol, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Id).ToList();
        var places = Lines.Locations.OrderBy(l => l.Line).ThenBy(l => l.Name).ToList();
        float[] widths = [S(110f), S(60f), S(150f), S(40f), S(200f), S(200f), S(90f), S(200f), S(200f), ImGui.CalcTextSize("Delete").X + ImGui.GetStyle().FramePadding.X * 2f];
        if (!BeginFixedTable("##symbols", widths, ImGuiTableFlags.None))
            return;
        string[] heads = ["Symbol", "Railroad", "Type", "Dir", "Origin", "Destination", "Runs", "In point", "Out point", ""];
        for (var k = 0; k < heads.Length; k++)
            ImGui.TableSetupColumn(heads[k], ImGuiTableColumnFlags.WidthFixed, widths[k]);
        ImGui.TableHeadersRow();
        ListedSymbol? gone = null;
        var clipper = new ImGuiListClipper();
        clipper.Begin(symbols.Count, -1f);
        while (clipper.Step())
            for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
            {
                var s = symbols[row];
                ImGui.TableNextRow();
                void Text(int column, string name, string current, Func<ListedSymbol, string, ListedSymbol> with, int most = 64)
                {
                    ImGui.TableSetColumnIndex(column);
                    if (TextBox($"symbol{name}{s.Id}", current, -1f, most) is { } typed && typed != current)
                        ChangeLines(d => Replace(d.SymbolList, s, with(s, typed)));
                }

                Text(0, "symbol", s.Symbol, (x, v) => x with { Symbol = v.ToUpperInvariant() });
                Text(1, "railroad", s.Railroad, (x, v) => x with { Railroad = v });
                Text(2, "type", s.Type, (x, v) => x with { Type = v });
                Text(3, "direction", s.Direction, (x, v) => x with { Direction = v.ToUpperInvariant() }, 8);
                Text(4, "origin", s.Origin, (x, v) => x with { Origin = v }, 128);
                Text(5, "destination", s.Destination, (x, v) => x with { Destination = v }, 128);
                Text(6, "runs", s.Runs, (x, v) => x with { Runs = v });
                var ends = Symbols.Ends(s.Symbol, Lines);
                Point(7, "in", s.In, s.InName, ends.In, (x, id) => x with { In = id });
                Point(8, "out", s.Out, s.OutName, ends.Out, (x, id) => x with { Out = id });
                ImGui.TableSetColumnIndex(9);
                if (ImGui.Button($"Delete##symboldel{s.Id}"))
                    gone = s;

                // (Where it comes on or goes off: the location picked, else found by the name it was pasted with, or its origin or
                // destination; the name shown either way.)
                void Point(int column, string name, int id, string written, LineLocation? found, Func<ListedSymbol, int, ListedSymbol> with)
                {
                    ImGui.TableSetColumnIndex(column);
                    ImGui.SetNextItemWidth(-1f);
                    var shown = id != 0 && places.Find(l => l.Id == id) is { } set ? set.Name
                        : written.Length == 0 ? (found is null ? "" : $"{found.Name} (as it reads)")
                        : found is null ? $"{written} (not on the route)" : written == found.Name ? written : $"{written} ({found.Name})";
                    if (!ImGui.BeginCombo($"##symbol{name}{s.Id}", shown))
                        return;
                    if (ImGui.Selectable($"{(written.Length > 0 ? $"By its name: {written}" : "As it reads")}##symbol{name}none{s.Id}", id == 0) && id != 0)
                        ChangeLines(d => Replace(d.SymbolList, s, with(s, 0)));
                    foreach (var l in places)
                        if (ImGui.Selectable($"{l.Name}{(l.Code.Length > 0 ? $" ({l.Code})" : "")}##symbol{name}{l.Id}", l.Id == id) && l.Id != id)
                            ChangeLines(d => Replace(d.SymbolList, s, with(s, l.Id)));
                    ImGui.EndCombo();
                }
            }

        clipper.End();
        ImGui.EndTable();
        if (gone is not null)
            ChangeLines(d => d.SymbolList.RemoveAll(x => x.Id == gone.Id));
    }

    /// A table as wide as its columns (fixed widths), as tall as what's left, its headings held at the top as it scrolls. Whether it's
    /// begun (EndTable after).
    private bool BeginFixedTable(string id, float[] widths, ImGuiTableFlags more, float below = 0f)
    {
        var cell = ImGui.GetStyle().CellPadding.X * 2f;
        var width = widths.Sum() + (cell + 1f) * widths.Length + ImGui.GetStyle().ScrollbarSize + 2f;
        if (!ImGui.BeginTable(id, widths.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | more,
                new float2(width, Math.Max(S(80f), ImGui.GetContentRegionAvail().Y - below))))
            return false;
        ImGui.TableSetupScrollFreeze(0, 1);
        return true;
    }

    /// The sort a sortable table's headings were clicked to, where they've just been (each column and which way); else as it was.
    private static List<(int Column, bool Up)> SortOf(List<(int Column, bool Up)> was)
    {
        var specs = ImGui.TableGetSortSpecs();
        if (specs.IsNull() || !specs.SpecsDirty)
            return was;
        var now = new List<(int, bool)>();
        for (var k = 0; k < specs.SpecsCount; k++)
        {
            var spec = specs.Specs[k];
            now.Add((spec.ColumnIndex, spec.SortDirection != ImGuiSortDirection.Descending));
        }

        specs.SpecsDirty = false;
        return now.Count > 0 ? now : was;
    }

    // --- The database. ---

    private void DatabaseView(SymbolDatabase.Read read)
    {
        var f = _db;
        var gap = S(4f);
        // (Railroads; abolished shown or not; words.)
        foreach (var railroad in read.Railroads)
        {
            if (Segment($"{railroad}##dbrr{railroad}", f.Railroads.Contains(railroad), new float2(0f, 0f), Accent))
                Toggle(f.Railroads, railroad);
            ImGui.SameLine(0f, gap);
        }

        ImGui.SameLine(0f, S(14f));
        if (Segment("Abolished##dbabolished", f.Abolished, new float2(0f, 0f), Accent))
            (f.Abolished, f.Changed) = (!f.Abolished, f.Changed + 1);
        ImGui.SameLine(0f, S(14f));
        ImGui.SetNextItemWidth(S(220f));
        ImGui.InputText("Find##dbfind", f.Find, ImGuiInputTextFlags.None, null, IntPtr.Zero);

        // (Where from and to: states, then places in them; either end; on or beyond the route.)
        var inRailroads = read.Trains.Where(t => f.Railroads.Count == 0 || f.Railroads.Contains(t.Railroad)).ToList();
        StatesPick("From##dbfromstates", f.FromStates, inRailroads.Select(t => t.From.State));
        ImGui.SameLine(0f, gap);
        PlacesPick("##dbfromplaces", "places", f.FromPlaces, inRailroads.Select(t => t.From).Where(p => f.FromStates.Count == 0 || f.FromStates.Contains(p.State)));
        ImGui.SameLine(0f, S(14f));
        StatesPick("To##dbtostates", f.ToStates, inRailroads.Select(t => t.To.State));
        ImGui.SameLine(0f, gap);
        PlacesPick("##dbtoplaces", "places", f.ToPlaces, inRailroads.Select(t => t.To).Where(p => f.ToStates.Count == 0 || f.ToStates.Contains(p.State)));
        ImGui.SameLine(0f, S(14f));
        if (Segment("Either end##dbeither", f.Either, new float2(0f, 0f), Accent))
            (f.Either, f.Changed) = (!f.Either, f.Changed + 1);
        ImGui.SameLine(0f, gap);
        if (Segment("Fits my route##dbfits", f.Fits, new float2(0f, 0f), Accent))
            (f.Fits, f.Changed) = (!f.Fits, f.Changed + 1);

        // (What it is; loaded or empty.)
        foreach (var kind in Enum.GetValues<DatabaseKind>())
        {
            if (Segment($"{KindWords(kind)}##dbkind{kind}", f.Kinds.Contains(kind), new float2(0f, 0f), Accent))
                Toggle(f.Kinds, kind);
            ImGui.SameLine(0f, gap);
        }

        ImGui.SameLine(0f, S(10f));
        foreach (var (load, words) in new[] { (1, "Loaded"), (2, "Empty") })
        {
            if (Segment($"{words}##dbload{load}", f.Load == load, new float2(0f, 0f), Accent))
                (f.Load, f.Changed) = (f.Load == load ? 0 : load, f.Changed + 1);
            ImGui.SameLine(0f, gap);
        }

        ImGui.NewLine();
        // (How often; series.)
        foreach (var (runs, words) in new[] { (TrainRuns.Daily, "Daily"), (TrainRuns.Weekdays, "Weekdays"), (TrainRuns.Days, "Some days"), (TrainRuns.AsNeeded, "As needed") })
        {
            if (Segment($"{words}##dbruns{runs}", f.Runs.Contains(runs), new float2(0f, 0f), Accent))
                Toggle(f.Runs, runs);
            ImGui.SameLine(0f, gap);
        }

        ImGui.SameLine(0f, S(10f));
        ImGui.SetNextItemWidth(S(300f));
        if (ImGui.BeginCombo("Series##dbseries", f.Series.Length == 0 ? "Every series" : f.Series, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("Every series##dbseriesall", f.Series.Length == 0))
                (f.Series, f.Changed) = ("", f.Changed + 1);
            foreach (var g in inRailroads.GroupBy(t => (t.Railroad, t.Series)).OrderBy(g => g.Key.Railroad).ThenBy(g => g.Key.Series))
            {
                var key = $"{g.Key.Railroad} {g.Key.Series}";
                if (ImGui.Selectable($"{key}  {g.First().SeriesName}  ({g.Count():N0})##dbseries{key}", f.Series == key))
                    (f.Series, f.Changed) = (key, f.Changed + 1);
            }

            ImGui.EndCombo();
        }

        // (The trains left, sorted, found again only when a filter, the route, the words or the sort's changed.)
        var find = f.Find.ToString().Trim();
        var sortKey = string.Join(",", _dbSort.Select(s => $"{s.Column}{(s.Up ? "+" : "-")}"));
        if (_dbShown.Changed != f.Changed || _dbShown.Lines != (f.Fits ? _linesVersion : -2) || _dbShown.Find != find || _dbShown.Sort != sortKey)
            _dbShown = (f.Changed, f.Fits ? _linesVersion : -2, find, sortKey, Sorted(read.Trains.Where(t => Passes(t, find)), _dbSort));
        var shown = _dbShown.Shown;
        ImGui.SameLine(0f, S(14f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, $"{shown.Count:N0} of {read.Trains.Length:N0}");

        var onList = Lines.SymbolList.Select(s => s.Source).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var strip = ImGui.GetFrameHeightWithSpacing() * 3f;
        float[] widths = [S(90f), S(50f), S(70f), S(130f), S(260f), S(260f), S(110f), S(300f)];
        if (BeginFixedTable("##dbtrains", widths, ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti, strip))
        {
            string[] heads = ["Symbol", "RR", "Series", "Kind", "From", "To", "Runs", "Notes"];
            for (var k = 0; k < heads.Length; k++)
                ImGui.TableSetupColumn(heads[k], ImGuiTableColumnFlags.WidthFixed | (k == 0 ? ImGuiTableColumnFlags.DefaultSort : ImGuiTableColumnFlags.None), widths[k]);
            _dbSort = SortOf(_dbSort);
            ImGui.TableHeadersRow();
            var io = ImGui.GetIO();
            var clipper = new ImGuiListClipper();
            clipper.Begin(shown.Count, -1f);
            while (clipper.Step())
                for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                {
                    var t = shown[row];
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    var listed = onList.Contains($"{t.Railroad}:{t.Symbol}");
                    if (ImGui.Selectable($"{t.Symbol}{(listed ? " *" : "")}##dbtrain{t.Index}", _dbPicked.Contains(t.Index), ImGuiSelectableFlags.SpanAllColumns))
                        Pick(shown, row, io.KeyShift, io.KeyCtrl);
                    if (ImGui.IsItemHovered() && listed)
                        ImGui.SetTooltip("On the route's list");
                    Cell(1, t.RunBy);
                    Cell(2, t.Series);
                    Cell(3, t.KindText);
                    Cell(4, t.From.Written);
                    Cell(5, t.To.Written);
                    Cell(6, t.RunsText);
                    Cell(7, t.Notes);
                }

            clipper.End();
            ImGui.EndTable();
        }

        // (The picked train: its notes, and where it'd come on and go off the route; adding picked or all shown.)
        var last = _dbPicked.Count == 1 ? read.Trains[_dbPicked.First()] : null;
        if (last is not null)
        {
            var (into, inHow) = OnRoute(last.From);
            var (outOf, outHow) = OnRoute(last.To);
            ImGui.TextColored(Text.Float4, $"{last.RunBy} {last.Symbol}  {last.SeriesName}  {last.Frequency}");
            ImGui.TextColored(TextDim.Float4, $"{(last.Notes.Length > 0 ? last.Notes + "   " : "")}In: {(into is null ? $"{last.From.Written} isn't on or beyond the route" : $"{into.Name} ({inHow})")}   Out: {(outOf is null ? $"{last.To.Written} isn't on or beyond the route" : $"{outOf.Name} ({outHow})")}");
        }
        else
            ImGui.TextColored(TextDim.Float4, _dbPicked.Count > 1 ? $"{_dbPicked.Count:N0} picked" : "");

        var picked = shown.Where(t => _dbPicked.Contains(t.Index)).ToList();
        ImGui.BeginDisabled(picked.Count == 0);
        if (ImGui.Button($"Add picked ({picked.Count:N0})##dbaddpicked"))
            AddToRoute(picked);
        ImGui.EndDisabled();
        ImGui.SameLine(0f, S(8f));
        ImGui.BeginDisabled(shown.Count == 0);
        if (ImGui.Button($"Add all shown ({shown.Count:N0})##dbaddall"))
            AddToRoute(shown);
        ImGui.EndDisabled();
    }

    private static void Cell(int column, string text)
    {
        ImGui.TableSetColumnIndex(column);
        ImGui.TextColored(Text.Float4, text);
        if (text.Length > 0 && ImGui.IsItemHovered() && ImGui.CalcTextSize(text).X > ImGui.GetItemRectSize().X - 1f)
            ImGui.SetTooltip(text);
    }

    private void Toggle<T>(HashSet<T> set, T item)
    {
        if (!set.Remove(item))
            set.Add(item);
        _db.Changed++;
    }

    private static string KindWords(DatabaseKind kind) => kind switch
    {
        DatabaseKind.LightPower => "Power",
        DatabaseKind.Yard => "Yard job",
        _ => kind.ToString(),
    };

    /// Whether a train passes the filters (and has the words in its symbol, places or notes).
    private bool Passes(DatabaseTrain t, string find)
    {
        var f = _db;
        if (f.Railroads.Count > 0 && !f.Railroads.Contains(t.Railroad) || !f.Abolished && t.Runs == TrainRuns.Abolished
            || f.Kinds.Count > 0 && !f.Kinds.Contains(t.Kind) || f.Load == 1 && t.Loaded == false || f.Load == 2 && t.Loaded != false
            || f.Runs.Count > 0 && !f.Runs.Contains(t.Runs) || f.Series.Length > 0 && f.Series != $"{t.Railroad} {t.Series}")
            return false;
        bool At(DatabasePlace p, HashSet<string> states, HashSet<string> places) =>
            (states.Count == 0 || states.Contains(p.State)) && (places.Count == 0 || places.Contains(p.Written));
        var ends = f.Either
            ? At(t.From, f.FromStates, f.FromPlaces) && At(t.To, f.ToStates, f.ToPlaces) || At(t.To, f.FromStates, f.FromPlaces) && At(t.From, f.ToStates, f.ToPlaces)
            : At(t.From, f.FromStates, f.FromPlaces) && At(t.To, f.ToStates, f.ToPlaces);
        if (!ends || f.Fits && !Fits(t))
            return false;
        return find.Length == 0 || t.Symbol.Contains(find, StringComparison.OrdinalIgnoreCase) || t.From.Written.Contains(find, StringComparison.OrdinalIgnoreCase)
            || t.To.Written.Contains(find, StringComparison.OrdinalIgnoreCase) || t.Notes.Contains(find, StringComparison.OrdinalIgnoreCase)
            || t.RunBy.Contains(find, StringComparison.OrdinalIgnoreCase);
    }

    /// Trains sorted by the columns clicked: symbol, railroad, series, kind, from, to (by state, city, then as written), runs, notes.
    private static List<DatabaseTrain> Sorted(IEnumerable<DatabaseTrain> trains, List<(int Column, bool Up)> sort)
    {
        var list = trains.ToList();
        static string Where(DatabasePlace p) => $"{p.State}\u0001{p.City}\u0001{p.Written}";
        static string Key(DatabaseTrain t, int column) => column switch
        {
            1 => t.RunBy,
            2 => $"{t.Railroad} {t.Series}",
            3 => t.KindText,
            4 => Where(t.From),
            5 => Where(t.To),
            6 => $"{(int)t.Runs}{t.Days}",
            7 => t.Notes,
            _ => t.Symbol,
        };
        list.Sort((a, b) =>
        {
            foreach (var (column, up) in sort)
                if (string.Compare(Key(a, column), Key(b, column), StringComparison.OrdinalIgnoreCase) is var c and not 0)
                    return up ? c : -c;
            return a.Index.CompareTo(b.Index);
        });
        return list;
    }

    /// A row clicked: picked alone; with shift, every row from the last clicked to it; with ctrl, picked or not, the rest kept.
    private void Pick(List<DatabaseTrain> shown, int row, bool shift, bool ctrl)
    {
        if (shift && _dbAnchor >= 0 && _dbAnchor < shown.Count)
        {
            if (!ctrl)
                _dbPicked.Clear();
            for (var k = Math.Min(_dbAnchor, row); k <= Math.Max(_dbAnchor, row); k++)
                _dbPicked.Add(shown[k].Index);
            return;
        }

        if (ctrl)
        {
            if (!_dbPicked.Remove(shown[row].Index))
                _dbPicked.Add(shown[row].Index);
        }
        else
        {
            _dbPicked.Clear();
            _dbPicked.Add(shown[row].Index);
        }

        _dbAnchor = row;
    }

    /// Database trains taken onto the route's list (those on it already passed over), as one step.
    private void AddToRoute(List<DatabaseTrain> trains)
    {
        var have = Lines.SymbolList.Select(s => s.Source).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var adding = trains.Where(t => !have.Contains($"{t.Railroad}:{t.Symbol}")).ToList();
        if (adding.Count > 0)
            ChangeLines(d =>
            {
                foreach (var t in adding)
                    d.SymbolList.Add(new ListedSymbol(d.NextId++, t.Symbol, t.RunBy, t.KindText, "", t.From.Written, t.To.Written, 0, "", 0, "",
                        t.RunsText, $"{t.Railroad}:{t.Symbol}"));
            });
        Say(adding.Count == 0 ? "Those are on the route's list already" : $"{adding.Count:N0} train{(adding.Count == 1 ? "" : "s")} added to the route's list");
    }

    /// A drop-down of states and provinces (each with how many of the trains are there), any number picked; its label says which.
    private void StatesPick(string id, HashSet<string> picked, IEnumerable<string> states)
    {
        var label = id[..id.IndexOf('#')];
        ImGui.SetNextItemWidth(S(150f));
        if (!ImGui.BeginCombo(id, picked.Count == 0 ? $"{label}: any state" : $"{label}: {string.Join(", ", picked.Order())}", ImGuiComboFlags.HeightLarge))
            return;
        if (picked.Count > 0 && ImGui.Selectable($"Any state##{id}any", false, ImGuiSelectableFlags.NoAutoClosePopups))
            (_, _db.Changed) = (Emptied(picked), _db.Changed + 1);
        foreach (var g in states.Where(s => s.Length > 0).GroupBy(s => s).OrderBy(g => g.Key))
            if (ImGui.Selectable($"{g.Key}  ({g.Count():N0})##{id}{g.Key}", picked.Contains(g.Key), ImGuiSelectableFlags.NoAutoClosePopups))
                Toggle(picked, g.Key);
        ImGui.EndCombo();
    }

    private static int Emptied(HashSet<string> set)
    {
        set.Clear();
        return 0;
    }

    /// A drop-down of places (each with how many of the trains are there), found by words typed, any number picked.
    private void PlacesPick(string id, string what, HashSet<string> picked, IEnumerable<DatabasePlace> places)
    {
        ImGui.SetNextItemWidth(S(220f));
        if (!ImGui.BeginCombo(id, picked.Count == 0 ? $"Any {what.TrimEnd('s')}" : picked.Count == 1 ? picked.First() : $"{picked.Count} {what}", ImGuiComboFlags.HeightLarge))
            return;
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText($"##{id}find", _pickFind, ImGuiInputTextFlags.None, null, IntPtr.Zero);
        var find = _pickFind.ToString().Trim();
        if (picked.Count > 0 && ImGui.Selectable($"Any {what.TrimEnd('s')}##{id}any", false, ImGuiSelectableFlags.NoAutoClosePopups))
            (_, _db.Changed) = (Emptied(picked), _db.Changed + 1);
        var list = places.GroupBy(p => p.Written).Where(g => g.Key.Length > 0 && (find.Length == 0 || g.Key.Contains(find, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(g => picked.Contains(g.Key)).ThenBy(g => g.First().State).ThenBy(g => g.Key).Select(g => (g.Key, Count: g.Count())).ToList();
        var clipper = new ImGuiListClipper();
        clipper.Begin(list.Count, -1f);
        while (clipper.Step())
            for (var k = clipper.DisplayStart; k < clipper.DisplayEnd; k++)
                if (ImGui.Selectable($"{list[k].Key}  ({list[k].Count:N0})##{id}{k}", picked.Contains(list[k].Key), ImGuiSelectableFlags.NoAutoClosePopups))
                    Toggle(picked, list[k].Key);
        clipper.End();
        ImGui.EndCombo();
    }

    // --- Places. ---

    private void PlacesView(SymbolDatabase.Read read)
    {
        var f = _db;
        foreach (var railroad in read.Railroads)
        {
            if (Segment($"{railroad}##placerr{railroad}", f.Railroads.Contains(railroad), new float2(0f, 0f), Accent))
                Toggle(f.Railroads, railroad);
            ImGui.SameLine(0f, S(4f));
        }

        ImGui.SameLine(0f, S(14f));
        StatesPick("States##placestates", _placeStates, read.Places.Select(p => p.State));
        ImGui.SameLine(0f, S(14f));
        foreach (var (show, words) in new[] { (0, "All"), (1, "Not found"), (2, "On the route"), (3, "Beyond it") })
        {
            if (Segment($"{words}##placeshow{show}", _placeShow == show, new float2(0f, 0f), Accent))
                _placeShow = show;
            ImGui.SameLine(0f, S(4f));
        }

        ImGui.SameLine(0f, S(10f));
        ImGui.SetNextItemWidth(S(200f));
        ImGui.InputText("Find##placefind", _placeFind, ImGuiInputTextFlags.None, null, IntPtr.Zero);

        // (The states picked given, whole, to an off-world place: written in its Reaches, *, IL.)
        var edges = Lines.Locations.Where(l => l.Kind == LocationKind.Beyond).OrderBy(l => l.Name).ToList();
        if (_placeStates.Count > 0 && edges.Count > 0)
        {
            _placeEdge = Math.Clamp(_placeEdge, 0, edges.Count - 1);
            ImGui.SetNextItemWidth(S(200f));
            if (ImGui.BeginCombo("##placeedge", edges[_placeEdge].Name))
            {
                for (var k = 0; k < edges.Count; k++)
                    if (ImGui.Selectable($"{edges[k].Name}##placeedge{k}", k == _placeEdge))
                        _placeEdge = k;
                ImGui.EndCombo();
            }

            ImGui.SameLine(0f, S(8f));
            var edge = edges[_placeEdge];
            var states = _placeStates.Order().ToList();
            if (ImGui.Button($"Give every place in {string.Join(", ", states)} to {edge.Name}##placegive"))
                ChangeLines(d =>
                {
                    if (d.Locations.Find(l => l.Id == edge.Id) is not { } now)
                        return;
                    var reached = now.Reached.ToList();
                    reached.AddRange(states.Select(s => $"*, {s}").Where(s => !reached.Contains(s, StringComparer.OrdinalIgnoreCase)));
                    Replace(d.Locations, now, now with { Reaches = string.Join("; ", reached) });
                });
        }

        // (The places shown, found again only when a filter, the route, the words or the sort's changed.)
        var find = _placeFind.ToString().Trim();
        var key = $"{f.Changed}|{_linesVersion}|{_placeShow}|{find}|{string.Join(",", _placeSort.Select(x => $"{x.Column}{x.Up}"))}";
        if (_placesShown.Key != key)
        {
            var (shownCounts, shownPlaces) = PlacesShown(read, find);
            _placesShown = (key, shownCounts, shownPlaces);
        }
        var (counts, places) = (_placesShown.Counts, _placesShown.Places);
        ImGui.SameLine(0f, S(14f));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(TextDim.Float4, $"{places.Count:N0} places");

        var locations = Lines.Locations.OrderBy(l => l.Kind == LocationKind.Beyond ? 0 : 1).ThenBy(l => l.Name).ToList();
        float[] widths = [S(340f), S(50f), S(60f), S(60f), S(320f)];
        if (!BeginFixedTable("##places", widths, ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti))
            return;
        string[] heads = ["Place", "State", "From", "To", "On the route"];
        for (var k = 0; k < heads.Length; k++)
            ImGui.TableSetupColumn(heads[k], ImGuiTableColumnFlags.WidthFixed | (k == 4 ? ImGuiTableColumnFlags.NoSort : k == 2 ? ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending : ImGuiTableColumnFlags.None), widths[k]);
        _placeSort = SortOf(_placeSort);
        ImGui.TableHeadersRow();
        var clipper = new ImGuiListClipper();
        clipper.Begin(places.Count, -1f);
        while (clipper.Step())
            for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
            {
                var p = places[row];
                var n = counts[p];
                ImGui.TableNextRow();
                Cell(0, p.Written);
                Cell(1, p.State);
                Cell(2, n.From > 0 ? n.From.ToString("N0") : "");
                Cell(3, n.To > 0 ? n.To.ToString("N0") : "");
                ImGui.TableSetColumnIndex(4);
                var (at, how) = OnRoute(p);
                var mapping = Lines.PlaceMap.Find(m => string.Equals(m.Place, p.Written, StringComparison.OrdinalIgnoreCase));
                ImGui.SetNextItemWidth(-1f);
                if (!ImGui.BeginCombo($"##placeat{row}", at is null ? (mapping is null ? "" : "Nowhere") : $"{(at.Kind == LocationKind.Beyond ? "Off world: " : "")}{at.Name}  ({how})", ImGuiComboFlags.HeightLarge))
                    continue;
                if (ImGui.Selectable($"As found (by its name, or an off-world place's Reaches)##placeauto{row}", mapping is null) && mapping is not null)
                    ChangeLines(d => d.PlaceMap.RemoveAll(m => string.Equals(m.Place, p.Written, StringComparison.OrdinalIgnoreCase)));
                if (ImGui.Selectable($"Nowhere##placenone{row}", mapping is { Location: 0 }))
                    Map(p.Written, 0);
                foreach (var l in locations)
                    if (ImGui.Selectable($"{(l.Kind == LocationKind.Beyond ? "Off world: " : "")}{l.Name}{(l.Code.Length > 0 ? $" ({l.Code})" : "")}##placeloc{row}_{l.Id}", mapping?.Location == l.Id))
                        Map(p.Written, l.Id);
                ImGui.EndCombo();
            }

        clipper.End();
        ImGui.EndTable();
    }

    /// The places shown and how many of the chosen railroads' trains (not abolished) start and end at each: in the states picked, with
    /// the words, found or not as asked, sorted.
    private (Dictionary<DatabasePlace, (int From, int To)> Counts, List<DatabasePlace> Places) PlacesShown(SymbolDatabase.Read read, string find)
    {
        var f = _db;
        var counts = new Dictionary<DatabasePlace, (int From, int To)>();
        foreach (var t in read.Trains)
            if ((f.Railroads.Count == 0 || f.Railroads.Contains(t.Railroad)) && t.Runs != TrainRuns.Abolished)
            {
                var a = counts.GetValueOrDefault(t.From);
                counts[t.From] = (a.From + 1, a.To);
                var b = counts.GetValueOrDefault(t.To);
                counts[t.To] = (b.From, b.To + 1);
            }

        var places = counts.Keys.Where(p => p.Written.Length > 0 && (_placeStates.Count == 0 || _placeStates.Contains(p.State))
                && (find.Length == 0 || p.Written.Contains(find, StringComparison.OrdinalIgnoreCase)))
            .Where(p => _placeShow switch
            {
                1 => OnRoute(p).At is null,
                2 => OnRoute(p).At is { Kind: not LocationKind.Beyond },
                3 => OnRoute(p).At is { Kind: LocationKind.Beyond },
                _ => true,
            }).ToList();
        static string Key(DatabasePlace p, int column, (int From, int To) n) => column switch
        {
            1 => p.State,
            2 => n.From.ToString("D6"),
            3 => n.To.ToString("D6"),
            _ => $"{p.State}\u0001{p.City}\u0001{p.Written}",
        };
        places.Sort((a, b) =>
        {
            foreach (var (column, up) in _placeSort)
                if (column <= 3 && string.Compare(Key(a, column, counts[a]), Key(b, column, counts[b]), StringComparison.OrdinalIgnoreCase) is var c and not 0)
                    return up ? c : -c;
            return string.Compare(a.Written, b.Written, StringComparison.OrdinalIgnoreCase);
        });
        return (counts, places);
    }

    /// A database place mapped to a route location (0: nowhere), as a step.
    private void Map(string place, int location) =>
        ChangeLines(d =>
        {
            d.PlaceMap.RemoveAll(m => string.Equals(m.Place, place, StringComparison.OrdinalIgnoreCase));
            d.PlaceMap.Add(new PlaceMapping(place, location));
        });
}
