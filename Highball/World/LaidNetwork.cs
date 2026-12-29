using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using RailWerkz.Core.IO;
using RailWerkz.Core.Logging;

namespace Highball.World;

/// Something laid on the route by a list of places (a retaining wall, a bridge's outline): how it's laid, and the tile it's filed in.
public abstract class Laid<TLook> where TLook : class
{
    public int Id;
    public TLook Look = null!;
    public Tile Tile;
}

/// What one change did to them, to undo: those it laid, took away, and changed (before and after).
public sealed class LaidChange<T, TLook> where T : Laid<TLook> where TLook : class
{
    public readonly List<T> Added = [], Removed = [];
    public readonly Dictionary<T, ((TLook Look, Tile Tile) Before, (TLook Look, Tile Tile) After)> Changed = [];

    public bool Empty => Added.Count == 0 && Removed.Count == 0 && Changed.Count == 0;

    /// The tiles whose files it touches.
    public HashSet<Tile> Tiles() =>
        [.. Added.Concat(Removed).Select(w => w.Tile), .. Changed.Values.SelectMany(c => (Tile[])[c.Before.Tile, c.After.Tile])];

    /// Every look they had and have.
    public IEnumerable<TLook> Looks() => Added.Concat(Removed).Select(w => w.Look).Concat(Changed.Values.SelectMany(c => (TLook[])[c.Before.Look, c.After.Look]));
}

/// Things of one kind laid on the route (WallNetwork, OutlineNetwork), saved a file a tile (in a folder of their own in each region's,
/// beside its Roads folder), each an element of its kind's name with its number and what its look's written as; the next number in the
/// folder's NextIds.xml under the route. Streamed as the roads are (Stream): the tiles round the camera read in the background, those
/// well past them let go; a tile wanted at once read there and then (EnsureLoaded).
public abstract class LaidNetwork<T, TLook>(string routeFolder, Regions regions, string folder, string kind) where T : Laid<TLook>, new() where TLook : class
{
    /// Where one's filed by; how it's kept, to what it's saved to; and what it's read from and written as (its attributes but its number).
    protected abstract (double X, double Z) PlaceOf(TLook look);
    protected abstract TLook Saved(TLook look);
    protected abstract TLook? Read(XElement e);
    protected abstract string Written(TLook look);

    /// Places as they're written: east and north, to the millimetre.
    protected static string Places(IEnumerable<(double X, double Z)> points) =>
        string.Join(' ', points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.000} {-p.Z:0.000}")));

    private readonly Dictionary<int, T> _items = [];
    private readonly Dictionary<Tile, HashSet<T>> _tileItems = [];
    private readonly Dictionary<Tile, string> _files = [];
    private readonly HashSet<Tile> _loaded = [], _loading = [], _unreadable = [];
    private readonly ConcurrentQueue<(Tile Tile, List<(int Id, TLook Look)>? Read)> _read = new();
    private readonly ConcurrentDictionary<Tile, int> _writing = [];
    private (Tile Tile, int Reach, int Round)? _streamedAt;
    private int _nextId = 1;
    private LaidChange<T, TLook>? _change;
    private Task _io = Task.CompletedTask;

    /// Counts up whenever those held change.
    public int Version { get; private set; }

    public IReadOnlyDictionary<int, T> Items => _items;

    private string IdsFile => Path.Combine(routeFolder, folder, "NextIds.xml");

    private string FileOf(Tile tile) => Path.Combine(routeFolder, regions.FolderOf(regions.OfTile(tile)), folder, TileFiles.NameOf(tile) + ".xml");

    /// Every tile with a file found, and the next id read.
    public void Open()
    {
        foreach (var region in regions.Names)
        {
            var within = Path.Combine(routeFolder, regions.FolderOf(region), folder);
            if (!Directory.Exists(within))
                continue;
            foreach (var file in Directory.EnumerateFiles(within, "Tile_*.xml"))
                if (TileFiles.TileOfName(Path.GetFileNameWithoutExtension(file)) is { } tile)
                    _files[tile] = file;
        }

        if (File.Exists(IdsFile))
            _nextId = (int?)XDocument.Load(IdsFile).Root!.Attribute($"Next{kind}") ?? 1;
    }

    /// Once a frame: tiles read taken in; and, the place streamed round having moved into another tile (or the reach changed), those with
    /// files within reach of it read (atOnce: there and then, where what's few and small is wanted before anything's worked out) and those
    /// well past it let go. Round: tiles they're wanted near as well (the trains').
    public void Stream(Tile centre, int reach, bool atOnce = false, IReadOnlyCollection<Tile>? round = null)
    {
        while (_read.TryDequeue(out var done))
        {
            _loading.Remove(done.Tile);
            if (done.Read is null)
                _unreadable.Add(done.Tile);
            else if (_loaded.Add(done.Tile))
                TakeIn(done.Tile, done.Read);
        }

        round ??= [];
        var roundAt = round.Aggregate(round.Count, (hash, tile) => unchecked(hash + tile.GetHashCode()));
        if (_files.Count == 0 || _streamedAt == (centre, reach, roundAt))
            return;
        _streamedAt = (centre, reach, roundAt);
        bool Within(Tile t, int more) => Math.Max(Math.Abs(t.I - centre.I), Math.Abs(t.J - centre.J)) <= reach + more || round.Any(r => Math.Max(Math.Abs(t.I - r.I), Math.Abs(t.J - r.J)) <= 1 + more);
        foreach (var (tile, file) in _files)
        {
            if (!Within(tile, 0) || _loaded.Contains(tile) || _unreadable.Contains(tile))
                continue;
            if (atOnce)
            {
                EnsureLoaded(tile);
                continue;
            }

            if (!_loading.Add(tile))
                continue;
            _io = _io.ContinueWith(_ => _read.Enqueue((tile, TryRead(tile, file))), TaskScheduler.Default);
        }

        foreach (var tile in _loaded.Where(t => !Within(t, 2) && !_writing.ContainsKey(t)).ToList())
        {
            if (_tileItems.TryGetValue(tile, out var walls))
                foreach (var wall in walls.ToList())
                    Detach(wall);
            _tileItems.Remove(tile);
            _loaded.Remove(tile);
        }
    }

    /// A tile's read now, if it has a file and they aren't already. (A tile being written is held, so one that isn't is written.)
    public void EnsureLoaded(Tile tile)
    {
        if (_loaded.Contains(tile) || _unreadable.Contains(tile) || !_files.TryGetValue(tile, out var file))
            return;
        if (TryRead(tile, file) is { } read)
        {
            _loaded.Add(tile);
            TakeIn(tile, read);
        }
        else
            _unreadable.Add(tile);
    }

    private List<(int Id, TLook Look)>? TryRead(Tile tile, string file)
    {
        try
        {
            var read = new List<(int, TLook)>();
            foreach (var e in XDocument.Load(file).Root!.Elements(kind))
                if (Read(e) is { } look)
                    read.Add(((int)e.Attribute("Id")!, look));
            return read;
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or FormatException or ArgumentNullException or NullReferenceException)
        {
            Log.Warn($"{folder}: {TileFiles.NameOf(tile)}: {e.Message}");
            return null;
        }
    }

    private void TakeIn(Tile tile, List<(int Id, TLook Look)> read)
    {
        foreach (var (id, look) in read)
            if (!_items.ContainsKey(id))
                Attach(new T { Id = id, Look = look, Tile = tile });
    }

    /// Those filed in a tile and those round it (read first where they weren't).
    public List<T> Round(Tile tile)
    {
        var near = new List<T>();
        for (var dj = -1; dj <= 1; dj++)
            for (var di = -1; di <= 1; di++)
            {
                var round = new Tile(tile.I + di, tile.J + dj);
                EnsureLoaded(round);
                if (_tileItems.TryGetValue(round, out var walls))
                    near.AddRange(walls.OrderBy(w => w.Id));
            }

        return near;
    }

    // --- Changing them (between Begin and End: one change). ---

    public void Begin() => _change = new LaidChange<T, TLook>();

    /// The change made finished, its tiles saved; null where nothing changed.
    public LaidChange<T, TLook>? End()
    {
        var change = _change;
        _change = null;
        if (change is null || change.Empty)
            return null;
        Save(change.Tiles());
        return change;
    }

    public T Add(TLook look)
    {
        look = Saved(look);
        var wall = new T { Id = _nextId++, Look = look, Tile = Tiles.Under(PlaceOf(look)) };
        EnsureLoaded(wall.Tile);
        Attach(wall);
        _change?.Added.Add(wall);
        return wall;
    }

    public void Remove(T wall)
    {
        Detach(wall);
        if (_change is { } change && !change.Added.Remove(wall))
            change.Removed.Add(wall);
    }

    public void Set(T wall, TLook look)
    {
        look = Saved(look);
        var tile = Tiles.Under(PlaceOf(look));
        EnsureLoaded(tile);
        if (_change is { } change)
            change.Changed[wall] = (change.Changed.TryGetValue(wall, out var known) ? known.Before : (wall.Look, wall.Tile), (look, tile));
        Refile(wall, (look, tile));
    }

    public void Undo(LaidChange<T, TLook> change)
    {
        foreach (var tile in change.Tiles())
            EnsureLoaded(tile);
        foreach (var wall in change.Added)
            Detach(Held(wall));
        foreach (var wall in change.Removed)
            Attach(wall);
        foreach (var (wall, (before, _)) in change.Changed)
            Refile(Held(wall), before);
        Save(change.Tiles());
    }

    public void Redo(LaidChange<T, TLook> change)
    {
        foreach (var tile in change.Tiles())
            EnsureLoaded(tile);
        foreach (var wall in change.Removed)
            Detach(Held(wall));
        foreach (var wall in change.Added)
            Attach(wall);
        foreach (var (wall, (_, after)) in change.Changed)
            Refile(Held(wall), after);
        Save(change.Tiles());
    }

    /// One as it's held now (one let go and read again since a change was made is another of the same id).
    private T Held(T wall) => _items.GetValueOrDefault(wall.Id, wall);

    private void Refile(T wall, (TLook Look, Tile Tile) to)
    {
        Detach(wall);
        (wall.Look, wall.Tile) = to;
        Attach(wall);
    }

    private void Attach(T wall)
    {
        _items[wall.Id] = wall;
        if (!_tileItems.TryGetValue(wall.Tile, out var set))
            _tileItems[wall.Tile] = set = [];
        set.Add(wall);
        Version++;
    }

    private void Detach(T wall)
    {
        _items.Remove(wall.Id);
        if (_tileItems.TryGetValue(wall.Tile, out var set))
            set.Remove(wall);
        Version++;
    }

    /// The tiles given written again (in the background, one after another), and the next id.
    private void Save(IEnumerable<Tile> tiles)
    {
        var c = CultureInfo.InvariantCulture;
        foreach (var tile in tiles)
        {
            var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
            text.Append(c, $"<{kind}Database Tile=\"{TileFiles.NameOf(tile)}\">\r\n");
            foreach (var w in _tileItems.TryGetValue(tile, out var walls) ? walls.OrderBy(w => w.Id) : Enumerable.Empty<T>())
                text.Append(c, $"  <{kind} Id=\"{w.Id}\" {Written(w.Look)} />\r\n");
            text.Append($"</{kind}Database>\r\n");
            var file = FileOf(tile);
            // (One that couldn't be read kept aside before it's written over.)
            if (_unreadable.Remove(tile))
                Files.KeepAside(file);
            _files[tile] = file;
            _loaded.Add(tile);
            _writing.AddOrUpdate(tile, 1, (_, n) => n + 1);
            Write(file, text.ToString(), tile);
        }

        Write(IdsFile, string.Create(c, $"<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<NextIds Next{kind}=\"{_nextId}\" />\r\n"));
    }

    private void Write(string file, string content, Tile? tile = null) =>
        _io = _io.ContinueWith(_ =>
        {
            try
            {
                Files.ReplaceText(file, content);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"{folder}: {file}: {e.Message}");
            }
            finally
            {
                if (tile is { } t && _writing.AddOrUpdate(t, 0, (_, n) => n - 1) <= 0)
                    _writing.TryRemove(t, out var _);
            }
        }, TaskScheduler.Default);
}
