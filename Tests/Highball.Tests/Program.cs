using Highball.Tests;

// The test named runs inside the game as it's played: the game started as Highball.exe starts it, the test stepped once a frame on its
// thread (Runner), till it's done or out of time; what it found in Tests/Results/<test>/.
var tests = new ITest[] { new LocoViews(), new CabGpu(), new SnowChase(), new DriveAway(), new DriveAway("plow-spray", 0.5f, 8, 30.0), new BareGround(), new CarView("well-car", "wellcar_nsc_53") };
if (args is [VehicleSpecs.Name])
    return VehicleSpecs.Check();
if (args.Length == 0 || tests.FirstOrDefault(t => t.Name == args[0]) is not { } test)
{
    Console.WriteLine($"Tests: {string.Join(", ", tests.Select(t => t.Name))}");
    return 2;
}

return Runner.Run(test);
