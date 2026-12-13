using Highball.Tests;

// The test named runs inside the game as it's played: the game started as Highball.exe starts it, the test stepped once a frame on its
// thread (Runner), till it's done or out of time; what it found in Tests/Results/<test>/.
var tests = new ITest[] { new LocoViews(), new CabGpu(), new SnowChase(), new DriveAway(), new DriveAway("plow-spray", 0.5f, 8, 30.0), new WaterSpray(), new WeatherCheck(), new CabPlow(), new BareGround(), new CarView("well-car", "wellcar_nsc_53"), new SignalCab(), new PtcCab(), new PtcCab("ptc-cab-curve", 1025035.0, -444457.0), new PoleWires(), new TurnoutPair(), new TurnoutCant(), new TurnoutCant(41), new WyeLook(), new RouteSignals(), new Stage3(), new Board(), new BoardPagesTest(), new SimplifyTest(), new AuditTest(), new MilepostsTest(), new EditingTest(), new MapTest(), new PopOutTest(), new PopOutDriving(), new SystemWindowsTest(), new Hoses(), new FreightCars(), new BoardTop() };
if (args is [Gantry.Name])
    return Gantry.Check();
if (args is [LevelSwitches.Name])
    return LevelSwitches.Check();
if (args is [BridgeSpans.Name])
    return BridgeSpans.Check();
if (args is [BridgeTruss.Name])
    return BridgeTruss.Check();
if (args is [BridgesTunnels.Name])
    return BridgesTunnels.Check();
if (args is [Precision.Name])
    return Precision.Check();
if (args is [Dispatching.Name])
    return Dispatching.Check();
if (args is [TmdsTest.Name])
    return TmdsTest.Check();
if (args is [SystemData.Name])
    return SystemData.Check();
if (args is [HoseEnds.Name])
    return HoseEnds.Check();
if (args is [VehicleSpecs.Name])
    return VehicleSpecs.Check();
if (args is [BoardData.Name])
    return BoardData.Check();
if (args is [PtcStart.Name])
    return PtcStart.Check();
if (args is [PtcBrakes.Name])
    return PtcBrakes.Check();
if (args is [PtcMap.Name])
    return PtcMap.Check();
if (args is [OneWayRoads.Name])
    return OneWayRoads.Check();
if (args is [TunnelRoute.Name])
    return TunnelRoute.Check();
if (args is [PtcMapRoute.Name])
    return PtcMapRoute.Check();
if (args is [PtcSignals.Name])
    return PtcSignals.Check();
if (args is [BoardLights.Name])
    return BoardLights.Check();
if (args is [PtcOrders.Name])
    return PtcOrders.Check();
if (args is [DwarfLunar.Name])
    return DwarfLunar.Check();
if (args is [InterlockingScenes.Name])
    return InterlockingScenes.Check();
if (args.Length == 0 || tests.FirstOrDefault(t => t.Name == args[0]) is not { } test)
{
    Console.WriteLine($"Tests: {string.Join(", ", tests.Select(t => t.Name))}");
    return 2;
}

return Runner.Run(test);
