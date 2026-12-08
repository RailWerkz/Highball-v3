using Highball.Sim;

namespace Highball.Tests;

/// Every vehicle's file read as the game reads it (VehicleLibrary): none left out, and each one's per-vehicle physics (its centre of
/// gravity, knuckles, trucks, head end power, and a locomotive's air, cooling, electrics and engine) as its file and its truck's file
/// give them, listed in result.txt. Only files read: the game isn't started.
public static class VehicleSpecs
{
    public const string Name = "vehicle-specs";

    public static int Check()
    {
        var run = new Run(Name);
        Check(run);
        run.Write();
        return run.Passed ? 0 : 1;
    }

    private static void Check(Run run)
    {
        var files = Directory.EnumerateFiles(VehicleLibrary.Folder, "Vehicle.xml", SearchOption.AllDirectories).Count();
        var all = VehicleLibrary.All;
        if (!run.Check(all.Count == files, $"All {files} vehicle files read ({all.Count})"))
            return;

        foreach (var v in all)
        {
            run.Note($"{v.Id}: cg {v.Ride.CgEmpty:0.00}/{v.Ride.CgLoaded:0.00} m, knuckle {v.Gear.Strength / 1000:0} kN, gear travel {v.Gear.Travel:0.0000} m, "
                + $"springs {v.Truck.Springs / 1000:0} kN/m, wheel {v.Truck.WheelMass:0} kg {v.Truck.WheelSurface:0.00} m², hep {v.Electrical.Hep / 1000:0} kW");
            run.Check(Math.Abs(v.Gear.Strength - 2.89e6) < 1.0, $"{v.Id}: knuckle 2890 kN");
            run.Check(v.Gear with { Strength = DraftGear.Usual.Strength } == DraftGear.Usual, $"{v.Id}: standard draft gear");
        }

        Expect(run, "autorack_89_trilevel", v => v.Ride.CgEmpty == 1.98 && v.Ride.CgLoaded == 2.41 && v.Truck.Springs == 8.0e6 && v.Truck.WheelMass == 210.0, "cg 1.98/2.41 on 70-ton truck");
        Expect(run, "covered_hopper_csx_4750", v => v.Truck.Springs == 1.0e7 && v.Truck.WheelMass == 250.0, "its own 286k springs over the 100-ton truck's");
        Expect(run, "viewliner2_diner", v => v.Electrical.Hep == 100000.0, "hep 100 kW");
        Expect(run, "es44ah", v => v.StartingEffort == 881000.0 && v.Adhesion == 0.38 && v.Engine.FuelRate == 0.23 && v.Electrical.Boot == 90.0
            && v.Cooling.FanDraw == 42000.0 && v.Compressor.Cfm == 236.0 && v.Motors.DynamicSetup == 10.0 && v.Truck.WheelMass == 320.0, "ES44AH figures");
        Expect(run, "ac4400cw", v => v.Engine.Fans == 3 && v.Cooling.OilIdle == 20.0 && v.Electrical.Boot == 60.0 && v.Engine.TurboPower == 0.45
            && Math.Abs(v.SandFlow - 0.25 * VehicleDef.CubicFootMinute) < 1e-9, "AC4400CW figures");
    }

    private static void Expect(Run run, string id, Func<VehicleDef, bool> ok, string what) =>
        run.Check(VehicleLibrary.Find(id) is { } v && ok(v), $"{id}: {what}");
}
