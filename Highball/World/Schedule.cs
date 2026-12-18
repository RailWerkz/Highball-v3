namespace Highball.World;

/// The days a scheduled train runs: every day, Monday to Friday, or on the dates listed.
public enum RunDays { Daily, Weekdays, Dates }

/// So many locomotives of a model (its vehicle's id) in a scheduled train's power.
public sealed record ScheduledUnits(string Model, int Count);

/// A block of a scheduled train's cars: so many cars of a kind (a vehicle's KindName) or carrying a commodity (Sim.Commodities, in the
/// kind of car that usually carries it), loaded or empty, for a destination (a location's code; none, the train's own).
public sealed record ScheduledBlock(int Cars, string Kind, bool Loaded, string To);

/// A generated train's type: mixed freight, a unit train of one commodity, intermodal, or light power (engines only); each its own
/// usual length and power (Sim.MakeUp.Made).
public enum ScheduledType : byte
{
    MixedFreight, UnitCoal, UnitGrain, UnitOil, UnitAggregates, UnitAutorack, UnitSteel, UnitReefer, Intermodal, LightPower,
}

/// A scheduled train's cars generated as it comes on, in place of blocks: its type; the cars it may be made of (vehicles' ids; none,
/// every one its type takes); whether they're loaded; whether each is tagged for the industry spot that wants it, else one of the
/// tags (spaces between; none, the train's destination); and whether it may have DP at its rear, and in its middle (put on as its
/// length and its pull on its line's steepest grade call for); and how long it's made, least and most (metres; 0, its type's).
/// Its engines: its Units' models, so many as it needs.
public sealed record ScheduledMade(ScheduledType Type, string[] Cars, bool Loaded, bool ForIndustries, string Tags, bool RearDp, bool MidDp,
    double Least = 0.0, double Most = 0.0, string[]? RoadsOff = null)
{
    /// The railroads its engines may be painted for (MakeUp.Roads) it's left off (none: any).
    public string[] Off => RoadsOff ?? [];

    /// A type's name as it's shown.
    public static string NameOf(ScheduledType type) => type switch
    {
        ScheduledType.MixedFreight => "Mixed Freight",
        ScheduledType.UnitCoal => "Unit Coal",
        ScheduledType.UnitGrain => "Unit Grain",
        ScheduledType.UnitOil => "Unit Oil",
        ScheduledType.UnitAggregates => "Unit Aggregates",
        ScheduledType.UnitAutorack => "Unit Autorack",
        ScheduledType.UnitSteel => "Unit Coil-Steel",
        ScheduledType.UnitReefer => "Unit Reefer",
        ScheduledType.Intermodal => "Intermodal",
        _ => "Light Power",
    };
}

/// What's done at a scheduled stop: the crew changed (it stands so long), helpers put on behind it, or its helpers (the engines at its
/// rear) cut off; its block for the place set out (the cars at its rear bound there: cut off where it stands), cars picked up (those
/// standing just ahead of it there, coupled onto), or held there (the dispatcher's hold put on it: it stands till it's released).
public enum StopWork : byte { CrewChange, AddHelpers, CutHelpers, SetOut, PickUp, Hold }

/// A stop on a scheduled train's way: at a place (a location's id), the work done there, how long it stands (minutes), and the helpers
/// put on (AddHelpers).
public sealed record ScheduledStop(int Place, StopWork Work, int Minutes, ScheduledUnits[] Helpers);

/// A train on the schedule: its symbol, the time it's due (hours on the route's clock), the days it runs (Dates: the dates, yyyy-MM-dd
/// with spaces between), its power (a saved train's locomotives, else Units: made up, their models, so many as it needs) and its cars
/// (a saved train's cars, else made up (Made), else Blocks); where
/// it's from and going, where its symbol doesn't say (locations' ids; 0, as its symbol reads); and where it appears, where that isn't
/// its origin (a location's id; 0, its origin); and its stops on the way, in order.
public sealed record ScheduledTrain(int Id, string Symbol, double Hour, RunDays Days, string Dates, string PowerTrain, ScheduledUnits[] Units,
    string CarsTrain, ScheduledBlock[] Blocks, int From = 0, int To = 0, int Appear = 0, ScheduledStop[]? Stops = null, ScheduledMade? Made = null)
{
    /// Its stops on the way (none: it runs straight through).
    public ScheduledStop[] Stopping => Stops ?? [];

    /// Whether it's outbound: no engines or cars of its own, never put on the route; a train players have made up is sent out as it.
    public bool Outbound => Units.Length == 0 && PowerTrain.Length == 0 && Blocks.Length == 0 && CarsTrain.Length == 0 && Made is null;

    /// Whether it runs on a day.
    public bool RunsOn(DateTime day) => Days switch
    {
        RunDays.Weekdays => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        RunDays.Dates => Dates.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(d => DateTime.TryParse(d, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date) && date.Date == day.Date),
        _ => true,
    };
}
