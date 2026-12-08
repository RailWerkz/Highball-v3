using System.Globalization;
using System.Xml.Linq;

namespace Highball.Sim;

/// How a vehicle meets the air (its file's Air; else its group's): the area it shows the way it runs and side on (m², empty and loaded:
/// an empty well car shows little, a double stack a wall), the drag of a face meeting clean air (at the head of the train, or where it
/// stands taller than what's ahead of it) and of one running in another's slipstream, and of its side to a crosswind. Davis's air term
/// comes out of these (half the air's density times drag times area times the air's speed squared), with the wind's along the track
/// taken off the train's own; open cars running empty catch the air in their bodies (Scoops).
public sealed record VehicleAir(double FrontEmpty, double FrontLoaded, double SideEmpty, double SideLoaded, double Drag, double Slipstream, double SideDrag, bool Scoops)
{
    /// The air's density at sea level, 15 °C (kg/m³).
    public const double Density = 1.225;

    public static VehicleAir Default(string group, VehicleKind kind) => kind == VehicleKind.Locomotive
        ? new VehicleAir(10.5, 10.5, 62.0, 62.0, 0.8, 0.16, 1.1, false)
        : group switch
        {
            "Passenger" => new VehicleAir(10.0, 10.0, 88.0, 88.0, 0.7, 0.12, 1.0, false),
            "Autoracks" => new VehicleAir(14.0, 14.0, 140.0, 140.0, 0.8, 0.16, 1.2, false),
            "WellCars" => new VehicleAir(4.0, 14.0, 25.0, 100.0, 0.8, 0.16, 1.2, true),
            "BoxCars" => new VehicleAir(11.0, 11.0, 55.0, 55.0, 0.8, 0.15, 1.2, false),
            "Reefers" => new VehicleAir(11.5, 11.5, 58.0, 58.0, 0.8, 0.15, 1.2, false),
            "CoveredHoppers" => new VehicleAir(10.5, 10.5, 60.0, 60.0, 0.8, 0.15, 1.1, false),
            "OpenHoppers" => new VehicleAir(9.5, 9.5, 50.0, 50.0, 0.8, 0.15, 1.1, true),
            "Gondolas" => new VehicleAir(8.0, 8.0, 34.0, 34.0, 0.8, 0.15, 1.1, true),
            "Flatcars" => new VehicleAir(3.5, 8.0, 25.0, 60.0, 0.8, 0.15, 1.1, false),
            "TankCars" => new VehicleAir(9.0, 9.0, 52.0, 52.0, 0.6, 0.13, 0.9, false),
            _ => new VehicleAir(10.0, 10.0, 50.0, 50.0, 0.8, 0.15, 1.1, false),
        };

    /// Its file's Air over its group's.
    public static VehicleAir Read(XElement? e, string group, VehicleKind kind)
    {
        var d = Default(group, kind);
        if (e is null)
            return d;
        var (frontEmpty, frontLoaded) = e.Pair("FrontalArea", (d.FrontEmpty, d.FrontLoaded));
        var (sideEmpty, sideLoaded) = e.Pair("SideArea", (d.SideEmpty, d.SideLoaded));
        return new VehicleAir(Math.Clamp(frontEmpty, 0.5, 30.0), Math.Clamp(frontLoaded, 0.5, 30.0), Math.Clamp(sideEmpty, 1.0, 300.0), Math.Clamp(sideLoaded, 1.0, 300.0),
            Math.Clamp(e.Number("Drag", d.Drag), 0.1, 2.0), Math.Clamp(e.Number("Slipstream", d.Slipstream), 0.02, 1.0), Math.Clamp(e.Number("SideDrag", d.SideDrag), 0.1, 2.5),
            (string?)e.Attribute("Scoops") is { } scoops ? scoops == "true" : d.Scoops);
    }

    /// The area it shows the way it runs, and side on, as loaded as it is (0 empty to 1 loaded; m²).
    public double FrontAt(double lading) => FrontEmpty + (FrontLoaded - FrontEmpty) * Math.Clamp(lading, 0.0, 1.0);
    public double SideAt(double lading) => SideEmpty + (SideLoaded - SideEmpty) * Math.Clamp(lading, 0.0, 1.0);
}

/// Numbers read off a Vehicle.xml element's attributes (VehicleAir.Read, VehicleRide.Read).
internal static class VehicleXml
{
    /// An attribute's number (none, the fallback).
    public static double Number(this XElement e, string name, double fallback) =>
        (string?)e.Attribute(name) is { } text ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

    /// An attribute's two numbers, empty and loaded ("2.0 2.5"; one number, both that; none, the fallback).
    public static (double, double) Pair(this XElement e, string name, (double, double) fallback) =>
        ((string?)e.Attribute(name))?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts
            ? (double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[^1], CultureInfo.InvariantCulture))
            : fallback;
}
