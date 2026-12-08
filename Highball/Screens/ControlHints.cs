namespace Highball.Screens;

/// What each cab control is, said short for its hint (the Control hints setting): by its name (Controls.Lever.Name, as the cab's
/// model has it); one not listed, its name's words spaced out.
public static class ControlHints
{
    private static readonly Dictionary<string, string> Named = new()
    {
        ["Throttle"] = "Throttle",
        ["Reverser"] = "Reverser",
        ["Dynamic"] = "Dynamic Brake",
        ["Automatic"] = "Auto Brake",
        ["Independent"] = "Independent Brake",
        ["Horn"] = "Horn",
        ["Bell"] = "Bell",
        ["Sand"] = "Sander",
        ["LeadSand"] = "Lead Truck Sand",
        ["CabSignalAck"] = "Alerter / Cab Signal Acknowledge",
        ["Front"] = "Front Headlight",
        ["Rear"] = "Rear Headlight",
        ["GageLight"] = "Gauge Light",
        ["StepLight"] = "Front Step Light",
        ["WindowHeater"] = "Window Heater",
        ["AttendantCall"] = "Attendant Call",
        ["EmergencyLightsOff"] = "Emergency Lights Off",
        ["Ditch"] = "Ditch Lights",
        ["EngineRun"] = "Engine Run Breaker",
        ["GenField"] = "Generator Field Breaker",
        ["Control"] = "Control Breaker",
        ["DynamicBrake"] = "Dynamic Brake Breaker",
        ["WindowHeaterBreaker"] = "Window Heater Breaker",
        ["RoadCrossingLights"] = "Road Crossing Lights Breaker",
        ["Radio"] = "Radio Breaker",
        ["CabFan"] = "Cab Fan Breaker",
        ["ConvenienceOutlet"] = "Convenience Outlet Breaker",
        ["DpHotRadio"] = "DP Hot Radio Breaker",
        ["ShortHoodHeadlights"] = "Short Hood Headlights Breaker",
        ["LongHoodHeadlights"] = "Long Hood Headlights Breaker",
        ["RunningLights"] = "Running Lights Breaker",
        ["FuelPump"] = "Fuel Pump Breaker",
        ["Ecu"] = "ECU Breaker",
        ["LocalControl"] = "Local Control Breaker",
        ["EmergencyLighting"] = "Emergency Lighting",
        ["BatterySaverReset"] = "Battery Saver Reset",
        ["EngineControl"] = "Engine Control: Jog / Start / Isolate / Run",
        ["MuHeadlights"] = "MU Headlight Setup",
        ["EngineStart"] = "Engine Start",
        ["EmergencyFuelTrip"] = "Emergency Fuel Trip",
        ["CrosswalkLights"] = "Crosswalk Lights",
        ["ControlCompt"] = "Control Compartment Lights",
        ["FrontNumberLights"] = "Front Number Lights",
    };

    /// A control's hint.
    public static string Of(string name)
    {
        if (Named.TryGetValue(name, out var said))
            return said;
        // (A screen's keys: <screen>_<key>.)
        var under = name.IndexOf('_');
        if (under > 0)
        {
            var (screen, key) = (name[..under], name[(under + 1)..]);
            if (screen.StartsWith("Ifd", StringComparison.Ordinal))
                return key switch
                {
                    "F1" => "F1 Distance Counter: Start / Reset",
                    "1" => "1 Distance Counter: Up / Down",
                    _ => "IFD " + key.ToUpperInvariant(),
                };
            if (screen.StartsWith("Ptc", StringComparison.Ordinal))
                return key == "Dim" ? "PTC Dimmer" : "PTC " + key;
        }

        return string.Concat(name.Select((c, k) => k > 0 && char.IsUpper(c) && !char.IsUpper(name[k - 1]) ? " " + c : c.ToString()));
    }
}
