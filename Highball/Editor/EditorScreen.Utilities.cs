using Brutal.ImGuiApi;
using Highball.World;
using static RailWerkz.UI.Style;

namespace Highball.Editor;

/// The utility guides in the Objects tool's Lights / Utility: OpenStreetMap's poles, towers and lamps (UtilityTile) picked under the
/// pointer, what OpenStreetMap says each is shown, and a click putting down the model picked in the window there, turned along its line,
/// wired to the poles either side of it on its line that stand already.
public sealed partial class EditorScreen
{
    /// Each route tile's utility lines read, near where the pointer's been (none where it has none); read again once fetched.
    private readonly Dictionary<Tile, UtilityTile?> _utilityTiles = [];

    /// How near the pointer has to be to a guide's marker on screen to place at it, pixels.
    private const float UtilityPickPixels = 24f;

    /// How near a pole placed has to be to a marker to be the one there, metres.
    private const double UtilityStandsReach = 1.5;

    /// How near track a pole placed at a marker has to be to keep to it (its Offset), metres.
    private const double UtilityByTrack = 20.0;

    /// A tile's utility lines, read once.
    private UtilityTile? UtilitiesOf(Tile tile)
    {
        if (_utilityTiles.TryGetValue(tile, out var known))
            return known;
        var path = Path.Combine(TileFiles.FolderOf(tile), UtilityTile.FileName);
        UtilityTile? read = null;
        try
        {
            if (File.Exists(path))
                read = UtilityTile.Read(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            RailWerkz.Core.Logging.Log.Warn($"Utilities {TileFiles.NameOf(tile)}: {e.Message}");
        }

        return _utilityTiles[tile] = read;
    }

    /// The marker nearest a place (route metres), within reach: its line (none for a loose pole or lamp), its index on the line, the pole.
    private (UtilityLine? Line, int Index, UtilityPole Pole, string Model)? UtilityNear((double X, double Z) p, double reach)
    {
        (UtilityLine? Line, int Index, UtilityPole Pole, string Model)? best = null;
        var bestDistance = reach * reach;
        void Consider(UtilityLine? line, int index, UtilityPole pole, Tile tile)
        {
            var d = (pole.X - p.X) * (pole.X - p.X) + (pole.Z - p.Z) * (pole.Z - p.Z);
            if (d >= bestDistance || Tiles.Under(pole.X, pole.Z) != tile || UtilityTile.ModelFor(line, pole) is not { } model)
                return;
            (bestDistance, best) = (d, (line, index, pole, model));
        }

        var (low, high) = (Tiles.Under(p.X - reach, p.Z + reach), Tiles.Under(p.X + reach, p.Z - reach));
        for (var j = low.J; j <= high.J; j++)
            for (var i = low.I; i <= high.I; i++)
            {
                var tile = new Tile(i, j);
                if (UtilitiesOf(tile) is not { } utilities)
                    continue;
                // (A pole two lines share taken as the higher voltage line's: the first nearest kept.)
                foreach (var line in utilities.Lines.OrderBy(UtilityTile.ClassOf))
                    for (var k = 0; k < line.Poles.Length; k++)
                        Consider(line, k, line.Poles[k], tile);
                foreach (var pole in utilities.Loose)
                    Consider(null, -1, pole, tile);
            }

        return best;
    }

    /// Placing in Lights / Utility with a marker under the pointer: where it'd go shown, and what OpenStreetMap says it is; a click puts the
    /// model picked down there (or picks the one of its kind there already). Whether one was.
    private bool UtilityInput((double X, double Z) p, (double X, double Y, double Z) ground, TerrainSource source, bool clicked)
    {
        var reach = S(UtilityPickPixels) * Along(ground) * 2.0 * Math.Tan(_camera.FieldOfView * 0.5f) / (_viewport.Max - _viewport.Min).Y;
        if (UtilityNear(p, reach) is not { } near)
            return false;
        var (line, index, pole, _) = near;
        var at = (pole.X, pole.Z);
        _freeLinesideGhost = at;
        ImGui.SetTooltip(line?.Name is { } name ? $"{UtilityTile.Describe(line, pole)}\n{name}" : UtilityTile.Describe(line, pole));
        if (!clicked || _linesideModel is not { } model)
            return true;

        var kind = IsLight(model) ? ObjectKind.Light : ObjectKind.Pole;
        if (PlacedAt(at, kind) is { } there)
        {
            _selectedObject = there;
            return true;
        }

        // (Turned along its line: square across the two spans' bisector.)
        var heading = 0.0;
        if (line is not null)
        {
            var (a, b) = (line.Poles[Math.Max(index - 1, 0)], line.Poles[Math.Min(index + 1, line.Poles.Length - 1)]);
            var (into, outof) = (Unit((pole.X - a.X, pole.Z - a.Z)), Unit((b.X - pole.X, b.Z - pole.Z)));
            var way = Unit((into.X + outof.X, into.Z + outof.Z));
            heading = TrackNetwork.FacingBy(kind, model, 0.0, way.X == 0.0 && way.Z == 0.0 ? into : way, true);
        }

        var offset = _world.Track.SegmentsNear(at, UtilityByTrack).Select(s => s.Part.DistanceTo(at)).DefaultIfEmpty(double.MaxValue).Min();
        BeginChange();
        var placed = _world.Track.PlaceObject(new RouteObject
        {
            Kind = kind, Model = model, X = pole.X, Y = HeightAt(source)(pole.X, pole.Z), Z = pole.Z, Heading = heading,
            Offset = offset < UtilityByTrack ? Math.Max(offset, 0.01) : 0.0,
        });

        // (Wired to the poles either side of it on its line that stand already.)
        if (line is not null && kind == ObjectKind.Pole)
            foreach (var step in (ReadOnlySpan<int>)[-1, 1])
                for (var k = index + step; k >= 0 && k < line.Poles.Length; k += step)
                {
                    if (line.Poles[k].Kind == UtilityPoleKind.Bend)
                        continue;
                    if (PlacedAt((line.Poles[k].X, line.Poles[k].Z), ObjectKind.Pole) is { } neighbour && _world.Track.CanWire(neighbour, placed))
                        _world.Track.Wire(neighbour, placed);
                    break;
                }

        EndChange();
        _selectedObject = placed;
        return true;
    }

    /// A light or pole of a kind standing at a marker, as it is now.
    private RouteObject? PlacedAt((double X, double Z) at, ObjectKind kind) =>
        _world.Track.ObjectsAround(Tiles.Under(at)).Where(o => o.Kind == kind)
            .Select(o => (Object: o, Distance: (o.X - at.X) * (o.X - at.X) + (o.Z - at.Z) * (o.Z - at.Z)))
            .Where(o => o.Distance < UtilityStandsReach * UtilityStandsReach).OrderBy(o => o.Distance).Select(o => o.Object).FirstOrDefault();
}
