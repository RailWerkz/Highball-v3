using System.Globalization;

namespace RailWerkz.Core.Settings;

/// Lengths, heights and speeds written out in the units the player chose (Settings.Units): feet, miles and miles an hour, or metres,
/// kilometres and kilometres an hour. Everything's held in metres (and metres a second) and only turned into these to be shown.
public static class Units
{
    public const double MetresPerFoot = 0.3048;
    public const double MetresPerMile = 1609.344;

    public static bool Imperial => Settings.Current.Units == UnitSystem.Imperial;

    /// A length to the nearest foot, or to a tenth of a metre.
    public static string Length(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerFoot:0} ft") : string.Create(CultureInfo.InvariantCulture, $"{metres:0.0} m");

    /// A height to a tenth of a foot, or to a hundredth of a metre.
    public static string Height(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerFoot:0.0} ft") : string.Create(CultureInfo.InvariantCulture, $"{metres:0.00} m");

    /// A height to the nearest foot, or to a tenth of a metre (an altitude).
    public static string Altitude(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerFoot:0} ft") : string.Create(CultureInfo.InvariantCulture, $"{metres:0.0} m");

    /// A speed to the nearest mile or kilometre an hour.
    public static string Speed(double metresPerSecond) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metresPerSecond * 3600.0 / MetresPerMile:0} mph")
            : string.Create(CultureInfo.InvariantCulture, $"{metresPerSecond * 3.6:0} km/h");

    /// An area to the nearest square foot or square metre.
    public static string Area(double squareMetres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{squareMetres / (MetresPerFoot * MetresPerFoot):0} sq ft")
            : string.Create(CultureInfo.InvariantCulture, $"{squareMetres:0} m²");

    /// A radius to the nearest foot or metre.
    public static string Radius(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerFoot:0} ft") : string.Create(CultureInfo.InvariantCulture, $"{metres:0} m");
}
