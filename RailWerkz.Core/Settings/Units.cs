using System.Globalization;

namespace RailWerkz.Core.Settings;

/// Lengths, heights, distances, speeds and masses written out in the units the player chose (Settings.Units): feet, miles and miles an hour, or metres,
/// kilometres and kilometres an hour. Everything's held in metres (and metres a second) and only turned into these to be shown.
public static class Units
{
    public const double MetresPerFoot = 0.3048;
    public const double MetresPerMile = 1609.344;

    /// Miles an hour in a metre a second (a speed in metres a second times this is in miles an hour).
    public const double MphPerMetrePerSecond = 3600.0 / MetresPerMile;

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

    /// A distance to a hundredth of a mile, or of a kilometre.
    public static string Distance(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerMile:0.00} mi") : string.Create(CultureInfo.InvariantCulture, $"{metres / 1000.0:0.00} km");

    /// A mass to the nearest short ton, or tonne.
    public static string Mass(double kilograms) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{kilograms / 907.18474:0} tons") : string.Create(CultureInfo.InvariantCulture, $"{kilograms / 1000.0:0} t");

    /// A temperature to the nearest degree Fahrenheit or Celsius.
    public static string Temperature(double celsius) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{celsius * 1.8 + 32.0:0} °F") : string.Create(CultureInfo.InvariantCulture, $"{celsius:0} °C");

    /// A radius to the nearest foot or metre.
    public static string Radius(double metres) =>
        Imperial ? string.Create(CultureInfo.InvariantCulture, $"{metres / MetresPerFoot:0} ft") : string.Create(CultureInfo.InvariantCulture, $"{metres:0} m");
}
