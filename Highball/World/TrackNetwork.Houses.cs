namespace Highball.World;

/// Signal houses and relay cases (ObjectKind.SignalHouse, Plans/SignalHouses.md): a control point's walk-in house (house_8x12), put
/// down when the control point's made; an automatic signal location's relay case (house_case), one for the pair of signals at a joint,
/// put down when its stretch is signalled; any of them placed, moved or taken away by hand in the editor besides. Each stands of itself
/// beside its track, clear of every track, its door facing the track.
public sealed partial class TrackNetwork
{
    /// The models a signal house can be (in Content/Meshes/Signals), as the editor names them.
    public static readonly (string Model, string Name)[] HouseModels = [("house_case", "Case"), ("house_6x8", "6x8"), ("house_8x12", "8x12")];

    /// How near any track's middle a house's middle may stand (metres: its half-depth and a little over 12 ft clear), by its model.
    private static double HouseClearOf(string model) => model switch
    {
        "house_case" => 4.2,
        "house_6x8" => 5.0,
        _ => 6.0,
    };

    /// How far a propane tank's middle stands behind its house's (the side away from its door): the house's half-depth and its pad's
    /// reach past its walls, NFPA 58's 25 ft from a building for a 1000-gallon tank, and the tank pad's half-depth (Tools/Models/blender
    /// houses.py's propane_tank).
    private static double PropaneBehind(string model) => model switch
    {
        "house_case" => 0.31 + 0.1,
        "house_6x8" => 0.91 + 0.25,
        _ => 1.22 + 0.25,
    } + 7.62 + 0.85;

    /// A signal house's propane tank (its switch heaters' and standby generator's fuel), an object of its own (ObjectKind.SignalHouse,
    /// propane_tank) once it's put down.
    public const string PropaneTank = "propane_tank";

    /// Where a propane tank's put down for a signal house (the route's metres), and the way it lies (its length square to the way the
    /// door faces, as the house's own is).
    public static ((double X, double Z) At, double Heading) PropaneAt(RouteObject house)
    {
        var door = WayOf(house.Heading);
        var back = PropaneBehind(house.Model);
        return ((house.X - door.X * back, house.Z - door.Z * back), house.Heading);
    }

    /// How far out from its track a house is tried at most, a step at a time; how far back along its track from its joint a relay case
    /// stands (beside its signals' mast, not on it).
    private const double HouseFarthest = 30.0, HouseStep = 0.5, CaseBack = 4.0;

    /// How near another of the same model a house isn't put down of itself (that one's kept: one control point's, one joint's), and
    /// how near a joint taken away its relay case goes with it.
    private const double ControlHouseNear = 80.0, CaseNear = 12.0;

    /// The signal houses of a model within reach of a place.
    private IEnumerable<RouteObject> HousesNear((double X, double Z) at, double reach, string model) =>
        ObjectsAround(Tiles.Under(at)).Where(o => o.Kind == ObjectKind.SignalHouse && o.Model == model
                                                  && Math.Abs(o.X - at.X) <= reach && Math.Abs(o.Z - at.Z) <= reach
                                                  && (o.X - at.X) * (o.X - at.X) + (o.Z - at.Z) * (o.Z - at.Z) <= reach * reach);

    /// A signal house put down beside track, as part of the change being made: out square to the way the track runs at a place (on the
    /// side given first, else the other), the nearest that's clear of every track; its door towards the track; on the ground there
    /// (heightAt). None where one of its model's within near already, or nowhere's clear.
    private RouteObject? PlaceHouse(string model, (double X, double Z) at, (double X, double Z) way, Hand first, Func<double, double, double> heightAt,
        double near)
    {
        if (HousesNear(at, near, model).Any())
            return null;
        var clear = HouseClearOf(model);
        for (var d = clear; d <= HouseFarthest; d += HouseStep)
            foreach (var hand in (ReadOnlySpan<Hand>)[first, first == Hand.Right ? Hand.Left : Hand.Right])
            {
                var side = JunctionGeometry.SideOf(way, hand);
                var p = (X: at.X + side.X * d, Z: at.Z + side.Z * d);
                if (SegmentsNear(p, clear).Count > 0)
                    continue;
                var heading = Math.Atan2(-side.X, side.Z) * 180.0 / Math.PI;
                return PlaceObject(new RouteObject
                {
                    Kind = ObjectKind.SignalHouse, Model = model, X = p.X, Y = heightAt(p.X, p.Z), Z = p.Z, Heading = (heading + 360.0) % 360.0,
                });
            }

        return null;
    }

    /// A relay case for the signals at a joint, beside the first's mast on its side, CaseBack back along the track from it.
    private void PlaceCase(TrackNode joint, (double X, double Z) way, Hand side, Func<double, double, double> heightAt) =>
        PlaceHouse("house_case", (joint.X - way.X * CaseBack, joint.Z - way.Z * CaseBack), way, side, heightAt, CaseNear);

    /// The relay cases by a joint taken away with it.
    private void RemoveCasesBy(TrackNode joint)
    {
        foreach (var house in HousesNear((joint.X, joint.Z), CaseNear, "house_case").ToList())
            DeleteObject(house);
    }
}
