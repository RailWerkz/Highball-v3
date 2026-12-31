using System.Globalization;
using System.Xml.Linq;

namespace Highball.World;

/// A chain link fence: how it's laid (FenceLook); filed in the tile its first point's in.
public sealed class Fence : Laid<FenceLook>;

/// A fence a building brings with it, one of these, to be changed as any other (its model says where: PlacedModels.FencesOf): its points in the
/// building's own axes, its gates, and how high it is (feet).
public sealed record BuildingFence((double X, double Z)[] Points, FenceGate[] Gates, int Height);

/// What a chain link fence's metal is: galvanized steel, or painted.
public enum FenceColor { Galvanized, Black, Green }

/// How a chain link fence's laid: the points along it, in order (the route's metres, x east, z south), its mesh and its barbed wire on its left;
/// the gates in it, each in place of the stretch between two points; how high it is (feet: FenceSize.Heights), whether there's barbed wire along
/// its top, and its colour.
public sealed record FenceLook((double X, double Z)[] Points)
{
    public int Height { get; init; } = 6;
    public bool Barbed { get; init; }
    public FenceColor Color { get; init; }

    /// The building that brought it with it (its object's id; 0: none's): it goes where that goes (FenceNetwork.FollowBuildings).
    public int Building { get; init; }

    /// The same fence with its mesh on its other side: laid the other way.
    public FenceLook Flipped() => this with
    {
        Points = [.. Points.Reverse()],
        Gates = [.. Gates.Select(g => g with { Stretch = Points.Length - 2 - g.Stretch, Left = !g.Left })],
    };

    public FenceGate[] Gates { get; init; } = [];

    public FenceGate? GateAt(int stretch) => Array.Find(Gates, g => g.Stretch == stretch);
    public FenceGate? GateOf(int number) => Array.Find(Gates, g => g.Number == number);

    /// With a point put in on a stretch (not a gate's): the gates past it a stretch further on.
    public FenceLook With(int stretch, (double X, double Z) point) => this with
    {
        Points = [.. Points[..(stretch + 1)], point, .. Points[(stretch + 1)..]],
        Gates = [.. Gates.Where(g => g.Stretch != stretch).Select(g => g.Stretch > stretch ? g with { Stretch = g.Stretch + 1 } : g)],
    };

    /// Without a point, nor any gate it's a post of; one that closes on itself still does, while there are three left to go round.
    public FenceLook Without(int point)
    {
        var last = Points.Length - 1;
        if (last >= 3 && Points[0] == Points[^1] && (point == 0 || point == last))
        {
            var closed = last > 3;
            return this with
            {
                Points = closed ? [.. Points[1..^1], Points[1]] : Points[1..^1],
                Gates = [.. Gates.Where(g => g.Stretch != 0 && g.Stretch != last - 1).Select(g => g with { Stretch = g.Stretch - 1 })],
            };
        }

        return this with
        {
            Points = [.. Points.Where((_, k) => k != point)],
            Gates = [.. Gates.Where(g => g.Stretch != point && g.Stretch != point - 1).Select(g => g.Stretch > point ? g with { Stretch = g.Stretch - 1 } : g)],
        };
    }

    public double Length => Enumerable.Range(0, Math.Max(Points.Length - 1, 0)).Sum(k =>
        Math.Sqrt(Math.Pow(Points[k + 1].X - Points[k].X, 2) + Math.Pow(Points[k + 1].Z - Points[k].Z, 2)));
}

/// The route's chain link fences, saved a file a tile (in each region's Fences folder, beside its Walls folder):
///
///   <FenceDatabase Tile="Tile_+0500_+0217">
///     <Fence Id="12" Points="1834512.204 512334.870 1834530.110 512351.020 …" Height="8" Barbs="3" Color="Black" Gates="1:3:Track:Left:Shut" />
///   </FenceDatabase>
///
/// (its points east, north: the projection's metres); its height, barbed wire and colour written where they aren't 6 ft, none and galvanized;
/// each gate its number, the stretch it's on, what it's for, which side it opens to, and how it stands (none written where there are none);
/// the building that brought it, where one did (Building="31");
/// with the next id in Fences/NextIds.xml under the route (LaidNetwork).
public sealed class FenceNetwork(string routeFolder, Regions regions) : LaidNetwork<Fence, FenceLook>(routeFolder, regions, "Fences", "Fence")
{
    /// The fences of the buildings a change to the track put down, moved or took away, as part of the change being made: laid with one put
    /// down, taken where one's moved (as they've been changed since), and taken away with one that's gone.
    public void FollowBuildings(TrackChange change, Func<string, IReadOnlyList<BuildingFence>> fencesOf)
    {
        static (double X, double Z) Of(RouteObject b, double x, double z) =>
            TrackNetwork.WayOf(b.Heading) is var way ? (b.X + way.Z * x + way.X * z, b.Z - way.X * x + way.Z * z) : default;
        var kept = new HashSet<int>();
        foreach (var was in change.RemovedObjects.Where(o => o.Kind == ObjectKind.Structure).DistinctBy(o => o.Id))
        {
            var now = change.AddedObjects.Find(o => o.Id == was.Id && o.Model == was.Model);
            if (now is not null)
                kept.Add(was.Id);
            if (now is not null && (now.X, now.Z, now.Heading) == (was.X, was.Z, was.Heading))
                continue;
            var way = TrackNetwork.WayOf(was.Heading);
            foreach (var fence in Round(was.Tile).Where(f => f.Look.Building == was.Id))
                if (now is null)
                    Remove(fence);
                else
                    Set(fence, fence.Look with
                    {
                        Points = [.. fence.Look.Points.Select(p => (X: p.X - was.X, Z: p.Z - was.Z)).Select(d => Of(now, d.X * way.Z - d.Z * way.X, d.X * way.X + d.Z * way.Z))],
                    });
        }

        foreach (var placed in change.AddedObjects.Where(o => o.Kind == ObjectKind.Structure && !kept.Contains(o.Id)))
            foreach (var its in fencesOf(placed.Model))
                Add(new FenceLook([.. its.Points.Select(p => Of(placed, p.X, p.Z))]) { Gates = its.Gates, Height = its.Height, Building = placed.Id });
    }

    protected override (double X, double Z) PlaceOf(FenceLook look) => look.Points[0];

    /// Its points to the millimetre, as they're saved.
    protected override FenceLook Saved(FenceLook look) => look with { Points = [.. look.Points.Select(p => (Math.Round(p.X, 3), Math.Round(p.Z, 3)))] };

    protected override FenceLook? Read(XElement e)
    {
        var v = ((string)e.Attribute("Points")!).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        if (v.Length < 4)
            return null;
        var gates = new List<FenceGate>();
        foreach (var written in ((string?)e.Attribute("Gates") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (written.Split(':') is [var number, var stretch, var kind, var side, var stands] && int.TryParse(number, out var n) && int.TryParse(stretch, out var on) &&
                Enum.TryParse<GateKind>(kind, out var what) && on >= 0 && on < v.Length / 2 - 1 && !gates.Exists(g => g.Stretch == on || g.Number == n))
                gates.Add(new FenceGate(n, on, what, side == "Left", stands == "Open"));
        return new FenceLook([.. Enumerable.Range(0, v.Length / 2).Select(k => (v[k * 2], -v[k * 2 + 1]))])
        {
            Gates = [.. gates], Height = int.TryParse((string?)e.Attribute("Height"), out var height) && FenceSize.Heights.Contains(height) ? height : 6,
            Barbed = (string?)e.Attribute("Barbs") == "3", Color = Enum.TryParse<FenceColor>((string?)e.Attribute("Color"), out var color) ? color : FenceColor.Galvanized,
            Building = (int?)e.Attribute("Building") ?? 0,
        };
    }

    protected override string Written(FenceLook look) => $"Points=\"{Places(look.Points)}\"" +
        (look.Height == 6 ? "" : $" Height=\"{look.Height}\"") + (look.Barbed ? " Barbs=\"3\"" : "") + (look.Color == FenceColor.Galvanized ? "" : $" Color=\"{look.Color}\"") + (look.Building == 0 ? "" : $" Building=\"{look.Building}\"") +
        (look.Gates.Length == 0 ? "" : $" Gates=\"{string.Join(' ', look.Gates.Select(g => $"{g.Number}:{g.Stretch}:{g.Kind}:{(g.Left ? "Left" : "Right")}:{(g.Open ? "Open" : "Shut")}"))}\"");
}
